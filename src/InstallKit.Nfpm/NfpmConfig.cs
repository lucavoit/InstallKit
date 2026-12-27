using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace InstallKit.Nfpm
{
    /// <summary>
    /// Writes the nFPM config of a package. nFPM reads YAML, and JSON is valid YAML with simpler quoting rules, so this writes JSON.
    /// Every file is listed with its permissions: files published on Windows do not carry any.
    /// </summary>
    static class NfpmConfig
    {
        /// <summary>nFPM expands $NAME in texts and has no escape for '$', so a '$' is written as this variable, which holds one.</summary>
        internal const string DollarVariable = "INSTALLKIT_DOLLAR";

        const int Executable = 493; // 0755
        const int Regular = 420;    // 0644

        internal static string Create(LinuxPackageDefinition package, LinuxFormat format, InstallerContext context, string workDirectory)
        {
            var name = package.ResolvedPackageName;
            var root = "/usr/lib/" + (package.MainPackage ?? package).ResolvedPackageName;
            var files = PayloadFiles(package, context);

            var contents = new List<string>();
            foreach (var directory in files.SelectMany(f => Parents(root + "/" + f.Key)).Where(d => d.StartsWith(root, StringComparison.Ordinal)).Distinct().OrderBy(d => d, StringComparer.Ordinal))
                contents.Add($"{{\"dst\": {Text(directory)}, \"type\": \"dir\", \"file_info\": {{\"mode\": {Executable}}}}}");
            foreach (var file in files)
                contents.Add(FileEntry(file.Value, root + "/" + file.Key, file.Key == package.InstalledMainExecutable || package.Commands.Any(c => c.Executable == file.Key) || IsProgram(file.Value) ? Executable : Regular));

            foreach (var command in package.Commands)
                contents.Add(CommandEntry(command.Name, root, command.Executable));
            if (package.InstalledMainExecutable != null)
            {
                contents.Add(CommandEntry(name, root, package.InstalledMainExecutable));
                if (package.MenuShortcut || package.FileAssociations.Count > 0 || package.UrlProtocols.Count > 0)
                    contents.Add(FileEntry(Write(workDirectory, name + ".desktop", DesktopEntry(package)), $"/usr/share/applications/{name}.desktop", Regular));
                if (package.FileAssociations.Count > 0)
                    contents.Add(FileEntry(Write(workDirectory, name + ".xml", MimeTypes(package)), $"/usr/share/mime/packages/{name}.xml", Regular));
            }

            if (!string.IsNullOrWhiteSpace(package.IconFile))
            {
                var svg = string.Equals(Path.GetExtension(package.IconFile), ".svg", StringComparison.OrdinalIgnoreCase);
                contents.Add(FileEntry(Path.GetFullPath(package.IconFile!), svg ? $"/usr/share/icons/hicolor/scalable/apps/{name}.svg" : $"/usr/share/pixmaps/{name}.png", Regular));
            }

            var config = new StringBuilder("{\n");
            config.Append($"  \"name\": {Text(name)},\n");
            config.Append("  \"arch\": \"amd64\",\n  \"platform\": \"linux\",\n");
            config.Append($"  \"version\": {Text(PackageVersion(context, '~'))},\n  \"version_schema\": \"none\",\n  \"release\": \"1\",\n");
            config.Append($"  \"maintainer\": {ExpandedText(package.Maintainer!)},\n");
            config.Append($"  \"description\": {ExpandedText(string.IsNullOrWhiteSpace(package.Description) ? package.Name : package.Description!)},\n");
            config.Append("  \"disable_globbing\": true,\n");
            config.Append($"  \"section\": \"misc\",\n  \"depends\": [{string.Join(", ", Dependencies(package, format, files, context).Select(ExpandedText))}],\n");
            config.Append($"  \"suggests\": [{string.Join(", ", package.SuggestedPackages.Select(Text))}],\n");
            config.Append($"  \"contents\": [\n    {string.Join(",\n    ", contents)}\n  ]\n}}\n");
            return config.ToString();
        }

        internal static string FileName(LinuxPackageDefinition package, LinuxFormat format, InstallerContext context) => format == LinuxFormat.Deb
            ? $"{package.ResolvedPackageName}_{PackageVersion(context, '-')}_amd64.deb"
            : $"{package.ResolvedPackageName}-{PackageVersion(context, '-')}-1.x86_64.rpm";

        /// <summary><c>1.2.3-rc.1+sha</c> becomes <c>1.2.3~rc.1</c>, which both formats sort before <c>1.2.3</c>.</summary>
        static string PackageVersion(InstallerContext context, char separator)
        {
            var version = context.Version;
            var text = version.Revision > 0 ? version.ToString(4) : version.ToString(3);
            var suffix = Regex.Replace((context.VersionSuffix ?? string.Empty).Split('+')[0].TrimStart('-'), "[^A-Za-z0-9.]", ".");
            return suffix.Length == 0 ? text : text + separator + suffix;
        }

        /// <summary>Source paths by path below the install folder. A later payload replaces files of an earlier one.</summary>
        static SortedDictionary<string, string> PayloadFiles(LinuxPackageDefinition package, InstallerContext context)
        {
            var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var file in package.Payloads.SelectMany(p => InstallerValidator.LinuxFiles(p, context)))
                files[file.Key] = file.Value;
            return files;
        }

        static IEnumerable<string> Parents(string path)
        {
            for (var cut = path.LastIndexOf('/'); cut > 0; cut = path.LastIndexOf('/', cut - 1))
                yield return path.Substring(0, cut);
        }

        /// <summary>A Linux program or a script with a #! line. Shared libraries (.so) need no execute permission.</summary>
        static bool IsProgram(string file)
        {
            if (Regex.IsMatch(Path.GetFileName(file), @"\.so(\.[0-9.]+)?$"))
                return false;
            return IsElf(file) || (Head(file) is var head && head[0] == '#' && head[1] == '!');
        }

        static bool IsElf(string file) => Head(file) is var head && head[0] == 0x7F && head[1] == 'E' && head[2] == 'L' && head[3] == 'F';

        static byte[] Head(string file)
        {
            var head = new byte[4];
            using (var stream = File.OpenRead(file))
                stream.Read(head, 0, 4);
            return head;
        }

        /// <summary>What a .NET app needs from the system: the libraries of the runtime, those of Avalonia when it is used, and your own.</summary>
        internal static IReadOnlyList<string> Dependencies(LinuxPackageDefinition package, LinuxFormat format, IReadOnlyDictionary<string, string> files, InstallerContext context)
        {
            var deb = format == LinuxFormat.Deb;
            var needed = new List<string>();

            // A feature only works with the app version it was built with. nFPM adds the release number to the version.
            if (package.MainPackage != null)
            {
                var version = PackageVersion(context, '~') + "-1";
                needed.Add(package.MainPackage.ResolvedPackageName + (deb ? $" (= {version})" : $" = {version}"));
                if (!files.Values.Any(IsElf))
                    return needed; // documents, samples: nothing that runs
            }

            var runtimeConfigs = files.Where(f => f.Key.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase)).Select(f => File.ReadAllText(f.Value)).ToList();

            needed.AddRange(deb
                ? new[] { "ca-certificates", "libc6", "libgcc-s1", "libstdc++6", "libssl3t64 | libssl3 | libssl1.1", "tzdata" }
                : new[] { "ca-certificates", "glibc", "libgcc", "libstdc++", "openssl-libs", "tzdata" });

            if (!runtimeConfigs.Any(c => Regex.IsMatch(c, @"""System\.Globalization\.Invariant""\s*:\s*true")))
                needed.Add(deb ? string.Join(" | ", new[] { 78, 77, 76, 74, 72, 70, 67 }.Select(v => "libicu" + v)) : "libicu");

            // Published without the runtime (SelfContained=false): the distribution's .NET packages provide it.
            if (!files.Keys.Any(f => f.EndsWith("libcoreclr.so", StringComparison.Ordinal)))
            {
                foreach (Match match in runtimeConfigs.SelectMany(c => Regex.Matches(c, @"""name""\s*:\s*""Microsoft\.(NETCore|AspNetCore)\.App""\s*,\s*""version""\s*:\s*""(\d+\.\d+)").Cast<Match>()))
                    needed.Add((match.Groups[1].Value == "NETCore" ? "dotnet-runtime-" : "aspnetcore-runtime-") + match.Groups[2].Value);
            }

            if (files.Keys.Any(f => f.EndsWith("libSkiaSharp.so", StringComparison.Ordinal)))
                needed.AddRange(deb ? new[] { "libx11-6", "libice6", "libsm6", "libfontconfig1" } : new[] { "libX11", "libICE", "libSM", "fontconfig" });

            needed.AddRange(package.Dependencies.Where(d => d.Format == format).Select(d => d.Name));
            return needed.Distinct().ToList();
        }

        internal static string DesktopEntry(LinuxPackageDefinition package)
        {
            var name = package.ResolvedPackageName;
            var argument = package.UrlProtocols.Count > 0 ? " %u" : package.FileAssociations.Count > 0 ? " %f" : string.Empty;
            var types = package.FileAssociations.Select(a => MimeType(package, a)).Concat(package.UrlProtocols.Select(p => "x-scheme-handler/" + p.Scheme.ToLowerInvariant())).ToList();

            var entry = new StringBuilder("[Desktop Entry]\nType=Application\n");
            entry.Append($"Name={DesktopText(package.Name)}\n");
            if (!string.IsNullOrWhiteSpace(package.Description))
                entry.Append($"Comment={DesktopText(package.Description!)}\n");
            entry.Append($"Exec={name}{argument}\n");
            if (!string.IsNullOrWhiteSpace(package.IconFile))
                entry.Append($"Icon={name}\n");
            entry.Append("Terminal=false\n");
            // The window class an Avalonia app has by default, so the taskbar shows the icon of this entry.
            entry.Append($"StartupWMClass={DesktopText(package.InstalledMainExecutable!.Split('/').Last())}\n");
            if (!string.IsNullOrWhiteSpace(package.Category))
                entry.Append($"Categories={package.Category!.Trim().TrimEnd(';')};\n");
            if (types.Count > 0)
                entry.Append($"MimeType={string.Join(";", types)};\n");
            if (!package.MenuShortcut)
                entry.Append("NoDisplay=true\n");
            return entry.ToString();
        }

        static string MimeTypes(LinuxPackageDefinition package)
        {
            var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<mime-info xmlns=\"http://www.freedesktop.org/standards/shared-mime-info\">\n");
            foreach (var association in package.FileAssociations)
                xml.Append($"  <mime-type type=\"{MimeType(package, association)}\">\n    <comment>{SecurityElement.Escape(association.Description)}</comment>\n    <glob pattern=\"*{association.Extension}\"/>\n  </mime-type>\n");
            return xml.Append("</mime-info>\n").ToString();
        }

        static string MimeType(LinuxPackageDefinition package, FileAssociation association) =>
            $"application/x-{package.ResolvedPackageName}-{association.Extension.TrimStart('.').ToLowerInvariant()}";

        static string DesktopText(string value) => value.Replace("\\", "\\\\").Replace("\r", string.Empty).Replace("\n", " ");

        static string Write(string directory, string name, string text)
        {
            var path = Path.Combine(directory, name);
            File.WriteAllText(path, text, new UTF8Encoding(false));
            return path;
        }

        static string CommandEntry(string name, string root, string executable) =>
            $"{{\"src\": {Text($"..{root.Substring("/usr".Length)}/{executable}")}, \"dst\": {Text("/usr/bin/" + name)}, \"type\": \"symlink\"}}";

        static string FileEntry(string source, string destination, int mode) =>
            $"{{\"src\": {Text(source.Replace(Path.DirectorySeparatorChar, '/'))}, \"dst\": {Text(destination)}, \"file_info\": {{\"mode\": {mode}}}}}";

        static string ExpandedText(string value) => Text(value.Replace("$", "${" + DollarVariable + "}"));

        static string Text(string value)
        {
            var text = new StringBuilder("\"");
            foreach (var c in value)
            {
                if (c == '"' || c == '\\')
                    text.Append('\\').Append(c);
                else if (c < ' ' || c == '\u007f' || c == '\u0085' || c == '\u2028' || c == '\u2029')
                    text.Append("\\u").Append(((int)c).ToString("x4"));
                else
                    text.Append(c);
            }
            return text.Append('"').ToString();
        }
    }
}

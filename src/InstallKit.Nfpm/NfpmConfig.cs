using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using static InstallKit.LinuxPackageFiles;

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
            var files = Payload(package, context);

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
                    contents.Add(FileEntry(Write(workDirectory, name + ".desktop", DesktopEntry(package, name, string.IsNullOrWhiteSpace(package.IconFile) ? null : name)), $"/usr/share/applications/{name}.desktop", Regular));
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
            config.Append($"  \"version\": {Text(Version(context, '~'))},\n  \"version_schema\": \"none\",\n  \"release\": \"1\",\n");
            config.Append($"  \"maintainer\": {ExpandedText(package.Maintainer!)},\n");
            config.Append($"  \"description\": {ExpandedText(string.IsNullOrWhiteSpace(package.Description) ? package.Name : package.Description!)},\n");
            config.Append("  \"disable_globbing\": true,\n");
            config.Append($"  \"section\": \"misc\",\n  \"depends\": [{string.Join(", ", Dependencies(package, format, files, context).Select(ExpandedText))}],\n");
            config.Append($"  \"suggests\": [{string.Join(", ", package.SuggestedPackages.Select(Text))}],\n");
            config.Append($"  \"contents\": [\n    {string.Join(",\n    ", contents)}\n  ]\n}}\n");
            return config.ToString();
        }

        internal static string FileName(LinuxPackageDefinition package, LinuxFormat format, InstallerContext context) => format == LinuxFormat.Deb
            ? $"{package.ResolvedPackageName}_{Version(context, '-')}_amd64.deb"
            : $"{package.ResolvedPackageName}-{Version(context, '-')}-1.x86_64.rpm";

        static IEnumerable<string> Parents(string path)
        {
            for (var cut = path.LastIndexOf('/'); cut > 0; cut = path.LastIndexOf('/', cut - 1))
                yield return path.Substring(0, cut);
        }

        /// <summary>What a .NET app needs from the system: the libraries of the runtime, those of Avalonia when it is used, and your own.</summary>
        internal static IReadOnlyList<string> Dependencies(LinuxPackageDefinition package, LinuxFormat format, IReadOnlyDictionary<string, string> files, InstallerContext context)
        {
            var deb = format == LinuxFormat.Deb;
            var needed = new List<string>();

            // A feature only works with the app version it was built with. nFPM adds the release number to the version.
            if (package.MainPackage != null)
            {
                var version = Version(context, '~') + "-1";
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

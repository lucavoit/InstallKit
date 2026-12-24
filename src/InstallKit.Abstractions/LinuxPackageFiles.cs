using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace InstallKit
{
    /// <summary>What the Linux engines have in common: the files of a package, its version, menu entry and file types.</summary>
    static class LinuxPackageFiles
    {
        /// <summary><c>1.2.3-rc.1+sha</c> becomes <c>1.2.3~rc.1</c>, which both formats sort before <c>1.2.3</c>.</summary>
        internal static string Version(InstallerContext context, char separator)
        {
            var version = context.Version;
            var text = version.Revision > 0 ? version.ToString(4) : version.ToString(3);
            var suffix = Regex.Replace((context.VersionSuffix ?? string.Empty).Split('+')[0].TrimStart('-'), "[^A-Za-z0-9.]", ".");
            return suffix.Length == 0 ? text : text + separator + suffix;
        }

        /// <summary>Source paths by path below the install folder. A later payload replaces files of an earlier one.</summary>
        internal static SortedDictionary<string, string> Payload(LinuxPackageDefinition package, InstallerContext context)
        {
            var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var file in package.Payloads.SelectMany(p => InstallerValidator.LinuxFiles(p, context)))
                files[file.Key] = file.Value;
            return files;
        }

        /// <summary>The deepest folder that has every file of the package, without slashes at the ends. Empty when that is the install folder.</summary>
        internal static string CommonFolder(LinuxPackageDefinition package, InstallerContext context)
        {
            string[]? common = null;
            foreach (var file in Payload(package, context).Keys)
            {
                var folders = file.Split('/');
                common = common == null
                    ? folders.Take(folders.Length - 1).ToArray()
                    : common.Take(folders.Length - 1).TakeWhile((folder, i) => folder == folders[i]).ToArray();
            }
            return string.Join("/", common ?? new string[0]);
        }

        /// <summary>A Linux program or a script with a #! line. Shared libraries (.so) need no execute permission.</summary>
        internal static bool IsProgram(string file)
        {
            if (Regex.IsMatch(Path.GetFileName(file), @"\.so(\.[0-9.]+)?$"))
                return false;
            return IsElf(file) || (Head(file) is var head && head[0] == '#' && head[1] == '!');
        }

        internal static bool IsElf(string file) => Head(file) is var head && head[0] == 0x7F && head[1] == 'E' && head[2] == 'L' && head[3] == 'F';

        static byte[] Head(string file)
        {
            var head = new byte[4];
            using (var stream = File.OpenRead(file))
                stream.Read(head, 0, 4);
            return head;
        }

        /// <summary>The application menu entry, with file associations and URL schemes.</summary>
        internal static string DesktopEntry(LinuxPackageDefinition package, string command, string? icon)
        {
            var argument = package.UrlProtocols.Count > 0 ? " %u" : package.FileAssociations.Count > 0 ? " %f" : string.Empty;
            var types = package.FileAssociations.Select(a => MimeType(package, a)).Concat(package.UrlProtocols.Select(p => "x-scheme-handler/" + p.Scheme.ToLowerInvariant())).ToList();

            var entry = new StringBuilder("[Desktop Entry]\nType=Application\n");
            entry.Append($"Name={DesktopText(package.Name)}\n");
            if (!string.IsNullOrWhiteSpace(package.Description))
                entry.Append($"Comment={DesktopText(package.Description!)}\n");
            entry.Append($"Exec={command}{argument}\n");
            if (icon != null)
                entry.Append($"Icon={icon}\n");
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

        /// <summary>The definition of the file types of the associations.</summary>
        internal static string MimeTypes(LinuxPackageDefinition package)
        {
            var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<mime-info xmlns=\"http://www.freedesktop.org/standards/shared-mime-info\">\n");
            foreach (var association in package.FileAssociations)
                xml.Append($"  <mime-type type=\"{MimeType(package, association)}\">\n    <comment>{SecurityElement.Escape(association.Description)}</comment>\n    <glob pattern=\"*{association.Extension}\"/>\n  </mime-type>\n");
            return xml.Append("</mime-info>\n").ToString();
        }

        static string MimeType(LinuxPackageDefinition package, FileAssociation association) =>
            $"application/x-{package.ResolvedPackageName}-{association.Extension.TrimStart('.').ToLowerInvariant()}";

        static string DesktopText(string value) => value.Replace("\\", "\\\\").Replace("\r", string.Empty).Replace("\n", " ");
    }
}

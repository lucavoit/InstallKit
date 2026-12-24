using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace InstallKit.PupNet
{
    /// <summary>Writes the input of PupNet: its config, the menu entry, and a script that puts the published files in place.</summary>
    static class PupNetConfig
    {
        internal const string ConfigFile = "app.pupnet.conf";
        internal const string ScriptFile = "copy-files.sh";

        /// <summary>
        /// Folder of the app's files below <c>bin</c>, where PupNet looks for the main executable. Beside it are only links to
        /// programs, so no file of the app can have the name of a command. Command names never start with '_'.
        /// </summary>
        const string AppFolder = "_app";

        /// <summary>What a desktop app needs to show its windows. Everything else is the user's choice.</summary>
        static readonly string[] DisplayPermissions = { "--socket=x11", "--share=ipc", "--device=dri" };

        internal static string FileName(LinuxPackageDefinition package, LinuxFormat format, InstallerContext context) =>
            $"{package.ResolvedPackageName}-{LinuxPackageFiles.Version(context, '-')}-x86_64.{(format == LinuxFormat.AppImage ? "AppImage" : "flatpak")}";

        /// <summary>An AppImage is not installed under its ID, so it does not need one of its own.</summary>
        internal static string AppId(LinuxPackageDefinition package) => string.IsNullOrWhiteSpace(package.AppId)
            ? "local.installkit." + Regex.Replace(package.ResolvedPackageName, "[^a-z0-9]", "-")
            : package.AppId!;

        /// <summary>Writes every file to the directory, where the config expects them.</summary>
        internal static void Write(LinuxPackageDefinition package, InstallerContext context, string directory, string? runtimeFile)
        {
            var id = AppId(package);
            var entry = LinuxPackageFiles.DesktopEntry(package, "${INSTALL_EXEC}", id);
            if (string.IsNullOrWhiteSpace(package.Category))
                entry += "Categories=Utility;\n"; // appimagetool refuses an entry without one
            Write(directory, "app.desktop", entry);
            if (package.FileAssociations.Count > 0)
                Write(directory, "mime.xml", LinuxPackageFiles.MimeTypes(package));

            string? icon = null;
            if (!string.IsNullOrWhiteSpace(package.IconFile))
            {
                // PupNet reads the size of a .png from its name.
                var svg = string.Equals(Path.GetExtension(package.IconFile), ".svg", StringComparison.OrdinalIgnoreCase);
                icon = svg ? "icon.svg" : $"icon.{PngIcon.Size(package.IconFile!).Width}.png";
                File.Copy(package.IconFile!, Path.Combine(directory, icon), true);
            }

            Write(directory, ScriptFile, Script(package, context, id));
            Write(directory, ConfigFile, Config(package, context, id, icon, runtimeFile));
        }

        static string Config(LinuxPackageDefinition package, InstallerContext context, string id, string? icon, string? runtimeFile)
        {
            var maintainer = Regex.Match(package.Maintainer ?? string.Empty, @"^\s*(.*?)\s*<(.*)>\s*$");
            var publisher = maintainer.Success ? maintainer.Groups[1].Value : package.Maintainer;

            var config = new StringBuilder();
            void Set(string name, string? value) => config.Append($"{name} = {OneLine(value)}\n");
            Set("AppBaseName", ProgramName(package));
            Set("AppFriendlyName", package.Name);
            Set("AppId", id);
            Set("AppVersionRelease", LinuxPackageFiles.Version(context, '-'));
            Set("AppShortSummary", string.IsNullOrWhiteSpace(package.Description) ? package.Name : package.Description);
            Set("AppLicenseId", "LicenseRef-Proprietary"); // mandatory, but only used in metadata that is not written
            Set("PublisherName", string.IsNullOrWhiteSpace(publisher) ? package.Name : publisher);
            Set("PublisherEmail", maintainer.Success ? maintainer.Groups[2].Value : null);
            Set("DesktopNoDisplay", package.MenuShortcut ? "false" : "true");
            Set("DesktopTerminal", "false");
            Set("DesktopFile", "app.desktop");
            Set("IconFiles", icon);
            Set("DotnetProjectPath", "NONE"); // the SDK has published the app
            Set("DotnetPostPublish", ScriptFile);
            Set("PackageName", package.ResolvedPackageName);
            Set("OutputDirectory", "out");
            Set("AppImageRuntimePath", runtimeFile);
            Set("FlatpakPlatformRuntime", "org.freedesktop.Platform");
            Set("FlatpakPlatformSdk", "org.freedesktop.Sdk");
            Set("FlatpakPlatformVersion", package.FlatpakRuntimeVersion);
            config.Append($"FlatpakFinishArgs = \"\"\"\n{string.Join("\n", DisplayPermissions.Concat(package.FlatpakPermissions).Distinct())}\n\"\"\"\n");
            Set("SetupMinWindowsVersion", "10"); // mandatory on every platform
            return config.ToString();
        }

        /// <summary>PupNet runs this once it has made its build folders. It sets every permission, as published files may not have the right ones.</summary>
        static string Script(LinuxPackageDefinition package, InstallerContext context, string id)
        {
            var files = LinuxPackageFiles.Payload(package, context);
            var links = new Dictionary<string, string>(StringComparer.Ordinal) { [ProgramName(package)] = package.InstalledMainExecutable! };
            foreach (var command in package.Commands)
                links[command.Name] = command.Executable;
            var programs = new HashSet<string>(links.Values, StringComparer.Ordinal);

            var script = new StringBuilder("#!/bin/sh\nset -eu\ncd \"$(dirname \"$0\")\"\nbin=$BUILD_APP_BIN\napp=$bin/" + AppFolder + "\numask 022\n");
            var folders = files.Keys.Where(f => f.Contains('/')).Select(f => f.Substring(0, f.LastIndexOf('/'))).Distinct();
            script.Append("mkdir -p \"$app\"\n");
            foreach (var folder in folders)
                script.Append($"mkdir -p \"$app\"/{Quote(folder)}\n");
            foreach (var file in files)
                script.Append($"install -m {(programs.Contains(file.Key) || LinuxPackageFiles.IsProgram(file.Value) ? "755" : "644")} {Quote(Path.GetFullPath(file.Value))} \"$app\"/{Quote(file.Key)}\n");
            foreach (var link in links)
                script.Append($"ln -s {Quote(AppFolder + "/" + link.Value)} \"$bin\"/{Quote(link.Key)}\n");
            if (package.FileAssociations.Count > 0)
                script.Append($"mkdir -p \"$BUILD_SHARE/mime/packages\"\ninstall -m 644 mime.xml \"$BUILD_SHARE/mime/packages/{id}.xml\"\n");
            return script.ToString();
        }

        static string ProgramName(LinuxPackageDefinition package) => package.InstalledMainExecutable!.Split('/').Last();

        static string OneLine(string? value) => Regex.Replace(value ?? string.Empty, @"\s+", " ").Trim();

        static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

        static void Write(string directory, string name, string text) => File.WriteAllText(Path.Combine(directory, name), text, new UTF8Encoding(false));
    }
}

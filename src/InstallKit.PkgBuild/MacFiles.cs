using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;

namespace InstallKit.PkgBuild
{
    /// <summary>Writes the files that describe the app and its installer.</summary>
    static class MacFiles
    {
        /// <summary>The JIT compiler of .NET needs this under the hardened runtime, which notarization requires.</summary>
        internal const string DefaultEntitlements = PlistHeader + "<dict>\n  <key>com.apple.security.cs.allow-jit</key>\n  <true/>\n</dict>\n</plist>\n";

        const string PlistHeader = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n<plist version=\"1.0\">\n";

        internal static string Version(InstallerContext context) => context.Version.Revision > 0 ? context.Version.ToString(4) : context.Version.ToString(3);

        internal static string FileName(MacPackageDefinition package, MacArchitecture architecture, InstallerContext context) =>
            $"{package.ResolvedPackageName}-{LinuxPackageFiles.Version(context, '-')}-{(architecture == MacArchitecture.Arm64 ? "arm64" : "x64")}.pkg";

        /// <summary>The ID under which macOS remembers that a feature is installed.</summary>
        internal static string FeatureId(MacPackageDefinition package, OptionalFeature feature) => $"{package.AppId}.feature.{feature.Id.Replace('_', '-')}";

        /// <summary>Source paths by path below the folder they go to. A later payload replaces files of an earlier one.</summary>
        internal static SortedDictionary<string, string> Payload(IEnumerable<PayloadSource> payloads, MacArchitecture architecture, InstallerContext context)
        {
            var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var file in payloads.SelectMany(p => InstallerValidator.Files(p, context, MacPackageDefinition.RuntimeIdentifier(architecture))))
                files[file.Key] = file.Value;
            return files;
        }

        internal static string InfoPlist(MacPackageDefinition package, InstallerContext context)
        {
            var values = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["CFBundleDevelopmentRegion"] = "en",
                ["CFBundleDisplayName"] = package.Name,
                ["CFBundleExecutable"] = package.MainExecutable!,
                ["CFBundleIdentifier"] = package.AppId!,
                ["CFBundleInfoDictionaryVersion"] = "6.0",
                ["CFBundleName"] = package.Name,
                ["CFBundlePackageType"] = "APPL",
                ["CFBundleShortVersionString"] = Version(context),
                ["CFBundleVersion"] = Version(context),
                ["LSMinimumSystemVersion"] = package.MinimumSystemVersion,
                ["NSPrincipalClass"] = "NSApplication",
            };
            if (!string.IsNullOrWhiteSpace(package.IconFile))
                values["CFBundleIconFile"] = "AppIcon";
            foreach (var value in package.InfoPlistValues)
                values[value.Key] = value.Value;

            var plist = new StringBuilder(PlistHeader + "<dict>\n");
            foreach (var value in values)
                plist.Append($"  <key>{Xml(value.Key)}</key>\n  <string>{Xml(value.Value)}</string>\n");
            plist.Append("  <key>NSHighResolutionCapable</key>\n  <true/>\n");

            if (package.FileAssociations.Count > 0)
            {
                plist.Append("  <key>CFBundleDocumentTypes</key>\n  <array>\n");
                foreach (var association in package.FileAssociations)
                    plist.Append("    <dict>\n" +
                        $"      <key>CFBundleTypeName</key>\n      <string>{Xml(association.Description)}</string>\n" +
                        "      <key>CFBundleTypeRole</key>\n      <string>Editor</string>\n" +
                        "      <key>LSHandlerRank</key>\n      <string>Owner</string>\n" +
                        $"      <key>CFBundleTypeExtensions</key>\n      <array>\n        <string>{Xml(association.Extension.TrimStart('.'))}</string>\n      </array>\n    </dict>\n");
                plist.Append("  </array>\n");
            }

            if (package.UrlProtocols.Count > 0)
            {
                plist.Append("  <key>CFBundleURLTypes</key>\n  <array>\n");
                foreach (var protocol in package.UrlProtocols)
                    plist.Append("    <dict>\n" +
                        $"      <key>CFBundleURLName</key>\n      <string>{Xml(protocol.Description)}</string>\n" +
                        $"      <key>CFBundleURLSchemes</key>\n      <array>\n        <string>{Xml(protocol.Scheme)}</string>\n      </array>\n    </dict>\n");
                plist.Append("  </array>\n");
            }

            return plist.Append("</dict>\n</plist>\n").ToString();
        }

        /// <summary>
        /// How the installer treats the app. By default it would search the disk for a moved copy, such as one in a build folder, and update
        /// that one instead of installing to /Applications.
        /// </summary>
        internal static string ComponentPlist(MacPackageDefinition package) => PlistHeader + "<array>\n  <dict>\n" +
            $"    <key>RootRelativeBundlePath</key>\n    <string>{Xml(package.Name)}.app</string>\n" +
            "    <key>BundleHasStrictIdentifier</key>\n    <true/>\n    <key>BundleIsRelocatable</key>\n    <false/>\n" +
            "    <key>BundleIsVersionChecked</key>\n    <true/>\n    <key>BundleOverwriteAction</key>\n    <string>upgrade</string>\n" +
            "  </dict>\n</array>\n</plist>\n";

        /// <summary>The pages and checkboxes of the installer.</summary>
        internal static string Distribution(MacPackageDefinition package, MacArchitecture architecture, InstallerContext context)
        {
            var features = package.SeparateFeatures;
            var version = Version(context);
            var outline = new StringBuilder("    <line choice=\"app\"/>\n");
            var choices = new StringBuilder($"  <choice id=\"app\" title=\"{Xml(package.Name)}\" enabled=\"false\">\n    <pkg-ref id=\"{package.AppId}\"/>\n  </choice>\n");
            var references = new StringBuilder($"  <pkg-ref id=\"{package.AppId}\" version=\"{version}\">app.pkg</pkg-ref>\n");
            foreach (var feature in features)
            {
                var id = FeatureId(package, feature);
                outline.Append($"    <line choice=\"{id}\"/>\n");
                // Ticked when it was installed before, so an upgrade updates it too.
                choices.Append($"  <choice id=\"{id}\" title=\"{Xml(feature.Name)}\" description=\"{Xml(feature.Description ?? string.Empty)}\" start_selected=\"system.files.fileExistsAtPath('/var/db/receipts/{id}.plist')\">\n    <pkg-ref id=\"{id}\"/>\n  </choice>\n");
                references.Append($"  <pkg-ref id=\"{id}\" version=\"{version}\">{ComponentFile(feature)}</pkg-ref>\n");
            }

            return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<installer-gui-script minSpecVersion=\"2\">\n" +
                $"  <title>{Xml(package.Name)}</title>\n" +
                $"  <options customize=\"{(features.Count > 0 ? "always" : "never")}\" require-scripts=\"false\" hostArchitectures=\"{(architecture == MacArchitecture.Arm64 ? "arm64" : "x86_64")}\"/>\n" +
                "  <domains enable_anywhere=\"false\" enable_currentUserHome=\"false\" enable_localSystem=\"true\"/>\n" +
                $"  <volume-check>\n    <allowed-os-versions>\n      <os-version min=\"{package.MinimumSystemVersion}\"/>\n    </allowed-os-versions>\n  </volume-check>\n" +
                $"  <choices-outline>\n{outline}  </choices-outline>\n{choices}{references}</installer-gui-script>\n";
        }

        internal static string ComponentFile(OptionalFeature feature) => $"feature-{feature.Id}.pkg";

        /// <summary>Wraps a .png in an .icns, which holds it unchanged under a type that says its size.</summary>
        internal static byte[] Icns(string pngFile)
        {
            var type = PngIcon.Size(pngFile).Width switch { 128 => "ic07", 256 => "ic08", 512 => "ic09", _ => "ic10" };
            var png = File.ReadAllBytes(pngFile);
            IEnumerable<byte> Block(string name, int length) => Encoding.ASCII.GetBytes(name).Concat(new[] { (byte)(length >> 24), (byte)(length >> 16), (byte)(length >> 8), (byte)length });
            return Block("icns", png.Length + 16).Concat(Block(type, png.Length + 8)).Concat(png).ToArray();
        }

        internal static bool IsMachO(string file)
        {
            var head = new byte[8];
            using (var stream = File.OpenRead(file))
                if (stream.Read(head, 0, 8) < 8)
                    return false;
            var magic = (uint)(head[0] << 24 | head[1] << 16 | head[2] << 8 | head[3]);
            // A universal binary starts like a Java class, but has the number of architectures where a class has its version (45 or more).
            return magic == 0xCFFAEDFE || magic == 0xCEFAEDFE || (magic == 0xCAFEBABE && head[4] == 0 && head[5] == 0 && head[6] == 0 && head[7] < 40);
        }

        /// <summary>A program, or a script with a #! line. Libraries need no execute permission.</summary>
        internal static bool IsProgram(string file)
        {
            if (file.EndsWith(".dylib", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".so", StringComparison.OrdinalIgnoreCase))
                return false;
            using (var stream = File.OpenRead(file))
                if (stream.ReadByte() == '#' && stream.ReadByte() == '!')
                    return true;
            return IsMachO(file);
        }

        static string Xml(string value) => SecurityElement.Escape(value)!;
    }
}

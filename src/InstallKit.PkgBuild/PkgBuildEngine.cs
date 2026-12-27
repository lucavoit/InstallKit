using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace InstallKit.PkgBuild
{
    /// <summary>
    /// Builds macOS installers with the tools of Apple, on macOS. Certificates and the notary login stay in the keychain of whoever builds:
    /// InstallKit only gets their names.
    /// </summary>
    public sealed class PkgBuildEngine : IMacEngine
    {
        /// <summary>Environment variable with the name of the certificate that signs the app, <c>Developer ID Application: ...</c>.</summary>
        public const string AppIdentityVariable = "INSTALLKIT_MAC_APP_IDENTITY";

        /// <summary>Environment variable with the name of the certificate that signs the .pkg, <c>Developer ID Installer: ...</c>.</summary>
        public const string InstallerIdentityVariable = "INSTALLKIT_MAC_INSTALLER_IDENTITY";

        /// <summary>Environment variable with the profile that <c>notarytool store-credentials</c> saved.</summary>
        public const string NotaryProfileVariable = "INSTALLKIT_MAC_NOTARY_PROFILE";

        /// <summary>Signs without a certificate. Programs for Apple Silicon don't start without any signature.</summary>
        const string AdHoc = "-";

        public string Name => "PkgBuild";

        public string BuildPackage(MacPackageDefinition package, MacArchitecture architecture, InstallerContext context)
        {
            var (appIdentity, installerIdentity, notaryProfile) = SigningSettings();
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                throw Error("IK008", "macOS installers can only be built on macOS.");
            if (appIdentity == null)
                Console.WriteLine($"InstallKit: '{package.Name}' for {architecture} is not signed with a Developer ID, so macOS blocks the installer when someone downloads it. See docs/macos.md.");

            var work = Path.GetFullPath(Path.Combine(context.IntermediateDirectory, "pkgbuild", package.ResolvedPackageName, architecture.ToString().ToLowerInvariant()));
            if (Directory.Exists(work))
                Directory.Delete(work, true);
            Directory.CreateDirectory(work);
            string Write(string name, string text)
            {
                var path = Path.Combine(work, name);
                File.WriteAllText(path, text, new UTF8Encoding(false));
                return path;
            }

            var entitlements = string.IsNullOrWhiteSpace(package.EntitlementsFile) ? Write("app.entitlements", MacFiles.DefaultEntitlements) : Path.GetFullPath(package.EntitlementsFile!);
            var version = MacFiles.Version(context);
            var components = Directory.CreateDirectory(Path.Combine(work, "components")).FullName;

            var root = Path.Combine(work, "app");
            var bundle = Path.Combine(root, package.Name + ".app");
            var programs = Path.Combine(bundle, "Contents", "MacOS");
            var resources = Directory.CreateDirectory(Path.Combine(bundle, "Contents", "Resources")).FullName;
            Copy(MacFiles.Payload(package.AppPayloads, architecture, context), programs);
            Write(Path.Combine("app", package.Name + ".app", "Contents", "Info.plist"), MacFiles.InfoPlist(package, context));
            if (!string.IsNullOrWhiteSpace(package.IconFile))
                File.WriteAllBytes(Path.Combine(resources, "AppIcon.icns"),
                    string.Equals(Path.GetExtension(package.IconFile), ".icns", StringComparison.OrdinalIgnoreCase) ? File.ReadAllBytes(package.IconFile!) : MacFiles.Icns(package.IconFile!));
            var executable = Path.Combine(programs, package.MainExecutable!);
            SetPermissions(root, new[] { executable });

            // macOS counts everything beside the main executable as code, so each file needs its own signature before the app gets one.
            Sign(AllFiles(programs).Where(f => f != executable), appIdentity, entitlements);
            CodeSign(new[] { bundle }, appIdentity, true, entitlements);
            ToolProcess.Run("codesign", new[] { "--verify", "--deep", "--strict", bundle });
            ToolProcess.Run("pkgbuild", new[]
            {
                "--root", root, "--component-plist", Write("component.plist", MacFiles.ComponentPlist(package)), "--identifier", package.AppId!, "--version", version,
                "--install-location", "/Applications", Path.Combine(components, "app.pkg"),
            });

            foreach (var feature in package.SeparateFeatures)
            {
                var featureRoot = Path.Combine(work, "feature-" + feature.Id);
                Copy(MacFiles.Payload(package.PayloadsOf(feature), architecture, context), featureRoot);
                SetPermissions(featureRoot, new string[0]);
                Sign(AllFiles(featureRoot).Where(MacFiles.IsMachO), appIdentity, entitlements);
                ToolProcess.Run("pkgbuild", new[]
                {
                    "--root", featureRoot, "--identifier", MacFiles.FeatureId(package, feature), "--version", version,
                    "--install-location", package.FeatureDirectory, Path.Combine(components, MacFiles.ComponentFile(feature)),
                });
            }

            var output = Path.Combine(context.OutputDirectory, MacFiles.FileName(package, architecture, context));
            File.Delete(output);
            var arguments = new List<string> { "--distribution", Write("distribution.xml", MacFiles.Distribution(package, architecture, context)), "--package-path", components };
            if (installerIdentity != null)
                arguments.AddRange(new[] { "--sign", installerIdentity, "--timestamp" });
            arguments.Add(output);
            ToolProcess.Run("productbuild", arguments);

            if (notaryProfile != null)
                Notarize(output, notaryProfile);
            return output;
        }

        /// <summary>The names of the certificates and the notary profile, each <c>null</c> when not set.</summary>
        internal static (string? App, string? Installer, string? Notary) SigningSettings()
        {
            string? Get(string variable) => Environment.GetEnvironmentVariable(variable) is var value && string.IsNullOrWhiteSpace(value) ? null : value!.Trim();
            var (app, installer, notary) = (Get(AppIdentityVariable), Get(InstallerIdentityVariable), Get(NotaryProfileVariable));
            if ((app == null) != (installer == null))
                throw Error("IK435", $"Only one of InstallKitMacAppIdentity and InstallKitMacInstallerIdentity is set. macOS needs both: a 'Developer ID Application' certificate for the app and a 'Developer ID Installer' certificate for the .pkg.");
            if (notary != null && app == null)
                throw Error("IK435", "InstallKitMacNotaryProfile is set, but Apple only notarizes signed installers. Set InstallKitMacAppIdentity and InstallKitMacInstallerIdentity too.");
            return (app, installer, notary);
        }

        static void Copy(IReadOnlyDictionary<string, string> files, string directory)
        {
            foreach (var file in files)
            {
                var target = Path.Combine(directory, file.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file.Value, target, true);
            }
        }

        /// <summary>Published files may be readable for one user only, and lose their execute permission in build artifacts.</summary>
        static void SetPermissions(string root, IEnumerable<string> programs)
        {
            ToolProcess.Run("find", new[] { root, "-type", "f", "-exec", "chmod", "644", "{}", "+" });
            ToolProcess.Run("find", new[] { root, "-type", "d", "-exec", "chmod", "755", "{}", "+" });
            foreach (var batch in Batches(programs.Concat(AllFiles(root).Where(MacFiles.IsProgram)).Distinct()))
                ToolProcess.Run("chmod", new[] { "755" }.Concat(batch));
        }

        static void Sign(IEnumerable<string> files, string? identity, string entitlements)
        {
            foreach (var group in files.GroupBy(MacFiles.IsMachO))
                foreach (var batch in Batches(group))
                {
                    // codesign checks the signature it replaces and fails when its time stamp is odd, as that of libclrgc.dylib in .NET 10 is.
                    if (group.Key)
                        ToolProcess.Start("codesign", new[] { "--remove-signature" }.Concat(batch));
                    CodeSign(batch, identity, group.Key, entitlements);
                }
        }

        static void CodeSign(IEnumerable<string> paths, string? identity, bool code, string entitlements)
        {
            var arguments = new List<string> { "--force", "--sign", identity ?? AdHoc };
            arguments.Add(identity == null ? "--timestamp=none" : "--timestamp");
            // Without a certificate the hardened runtime would refuse to load the libraries of the app.
            if (identity != null && code)
                arguments.AddRange(new[] { "--options", "runtime", "--entitlements", entitlements });
            var (exitCode, output) = ToolProcess.Start("codesign", arguments.Concat(paths));
            if (exitCode == 0)
                return;
            // One such line per file would hide the reason.
            var lines = output.Split('\n').Where(l => !l.TrimEnd().EndsWith(": replacing existing signature", StringComparison.Ordinal));
            throw Error("IK437", $"codesign could not sign the app: {string.Join("\n", lines).Trim()}");
        }

        static void Notarize(string package, string profile)
        {
            Console.WriteLine($"InstallKit: waiting for Apple to notarize {Path.GetFileName(package)}, which usually takes a few minutes.");
            var (_, output) = ToolProcess.Start("xcrun", new[] { "notarytool", "submit", package, "--keychain-profile", profile, "--wait", "--output-format", "json" });
            if (NotaryValue(output, "status") != "Accepted")
            {
                var id = NotaryValue(output, "id");
                var log = id == null ? string.Empty : "\n" + ToolProcess.Start("xcrun", new[] { "notarytool", "log", id, "--keychain-profile", profile }).Output;
                throw Error("IK436", $"Apple did not notarize '{Path.GetFileName(package)}': {output}{log}");
            }
            ToolProcess.Run("xcrun", new[] { "stapler", "staple", package });
        }

        /// <summary>A text in the JSON that notarytool prints, which may have other lines around it.</summary>
        internal static string? NotaryValue(string output, string name) =>
            Regex.Match(output, $"\"{name}\"\\s*:\\s*\"([^\"]*)\"") is var match && match.Success ? match.Groups[1].Value : null;

        static IEnumerable<string> AllFiles(string directory) => Directory.GetFiles(directory, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal);

        /// <summary>Keeps command lines below the limit of the system.</summary>
        static IEnumerable<IReadOnlyList<string>> Batches(IEnumerable<string> paths) =>
            paths.Select((path, index) => (path, index)).GroupBy(p => p.index / 200, p => p.path).Select(g => (IReadOnlyList<string>)g.ToList());

        static InstallerValidationException Error(string code, string message) => new InstallerValidationException(new[] { new ValidationError(code, message) });
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace InstallKit
{
    public sealed class ValidationError
    {
        public ValidationError(string code, string message)
        {
            Code = code;
            Message = message;
        }

        public string Code { get; }

        public string Message { get; }

        /// <summary>MSBuild canonical format, so errors show up in Visual Studio, the CLI and Azure DevOps.</summary>
        public override string ToString() => $"InstallKit : error {Code}: {Message}";
    }

    public sealed class InstallerValidationException : Exception
    {
        public InstallerValidationException(IReadOnlyList<ValidationError> errors)
            : base(string.Join(Environment.NewLine, errors.Select(e => e.ToString())))
            => Errors = errors;

        public IReadOnlyList<ValidationError> Errors { get; }
    }

    /// <summary>Checks a plan before any WiX tooling runs, with messages that say how to fix the problem.</summary>
    public static class InstallerValidator
    {
        public static IReadOnlyList<ValidationError> Validate(InstallerPlan plan)
        {
            var errors = new List<ValidationError>();
            var context = plan.Context;

            if (plan.Msis.Count == 0 && plan.Bundles.Count == 0 && plan.LinuxPackages.Count == 0 && plan.MacPackages.Count == 0)
                errors.Add(new ValidationError("IK100", "The installer plan is empty. Add at least one plan.Msi(...) or plan.Bundle(...)."));

            var upgradeCodes = new Dictionary<Guid, string>();

            foreach (var msi in plan.Msis)
            {
                var label = $"MSI '{msi.Name}'";
                CheckUpgradeCode(errors, upgradeCodes, label, msi.UpgradeCode);

                if (msi.Payloads.Count == 0)
                    errors.Add(new ValidationError("IK110", $"{label} has no files. Add msi.AddPayload(\"MyApp\") or msi.AddDirectory(...)."));

                foreach (var payload in msi.Payloads)
                {
                    var directory = ResolvePayload(payload, context);
                    if (payload.PayloadName != null && directory == null)
                    {
                        var known = context.Payloads.Count == 0 ? "none" : string.Join(", ", context.Payloads.Keys);
                        errors.Add(new ValidationError("IK111",
                            $"{label} uses payload '{payload.PayloadName}', but the project has no <InstallerPayload> with that name (known: {known})."));
                    }
                    else if (directory != null && !Directory.Exists(directory))
                    {
                        errors.Add(new ValidationError("IK112", $"{label}: payload directory '{directory}' does not exist."));
                    }
                }

                CheckInstalledFile(errors, msi, context, label, msi.MainExecutable, "main executable");
                foreach (var service in msi.Services)
                    CheckInstalledFile(errors, msi, context, label, service.Executable, $"service '{service.Name}'", allowFeature: true);

                if (msi.Shortcuts.Desktop && string.IsNullOrWhiteSpace(msi.MainExecutable))
                    errors.Add(new ValidationError("IK120", $"{label} asks for a desktop shortcut but has no MainExecutable."));

                CheckOptionalFile(errors, label, msi.LicenseFile, "license file", ".rtf");
                CheckOptionalFile(errors, label, msi.IconFile, "icon", ".ico");
                CheckBranding(errors, label, msi.Branding);

                foreach (var handler in msi.EventHandlers)
                {
                    var problem = handler.GetInstallTimeProblem();
                    if (problem != null)
                        errors.Add(new ValidationError("IK150", $"{label}: the {handler.Stage} handler '{handler.Handler.Method.Name}' cannot run at install time: {problem}."));
                }

                CheckFeatures(errors, msi.Features, msi.Payloads, label);
                CheckRegistry(errors, msi, label);
                CheckEnvironment(errors, label, msi);
                CheckAssociations(errors, msi, context, label);
                CheckFirewall(errors, msi, context, label);
                CheckXmlValues(errors, msi, context, label);
                CheckCloseApplications(errors, msi, label);
                CheckLaunchConditions(errors, msi, label);
                CheckDataFolders(errors, msi, label);
                CheckFolderPermissions(errors, msi, label);
                CheckPrompts(errors, msi, label);

                if (msi.AppliedSideBySideLine != null && !string.IsNullOrWhiteSpace(msi.InstallDirectory) &&
                    msi.InstallDirectory!.IndexOf(msi.AppliedSideBySideLine, StringComparison.Ordinal) < 0)
                    errors.Add(new ValidationError("IK270",
                        $"{label} installs side by side but its install directory '{msi.InstallDirectory}' does not contain the version line '{msi.AppliedSideBySideLine}', so versions would share one folder. " +
                        $"Include it, for example {msi.InstallDirectory}\\{msi.AppliedSideBySideLine}, or leave InstallDirectory unset."));

                foreach (var command in msi.Commands)
                {
                    if (string.IsNullOrWhiteSpace(command.Path))
                        errors.Add(new ValidationError("IK151", $"{label}: a {command.Timing} command has no path."));
                }
            }

            foreach (var package in plan.LinuxPackages)
                CheckLinuxPackage(errors, package, context);

            foreach (var package in plan.MacPackages)
                CheckMacPackage(errors, package, context);

            foreach (var bundle in plan.Bundles)
            {
                var label = $"bundle '{bundle.Name}'";
                CheckUpgradeCode(errors, upgradeCodes, label, bundle.UpgradeCode);

                if (bundle.Chain.Items.Count == 0)
                    errors.Add(new ValidationError("IK130", $"{label} has an empty chain. Add bundle.Chain.Msi(...) or another package."));

                foreach (var item in bundle.Chain.Items)
                {
                    switch (item)
                    {
                        case MsiChainItem m when m.Definition != null && !plan.Msis.Contains(m.Definition):
                            errors.Add(new ValidationError("IK131", $"{label} chains MSI '{m.Definition.Name}', which is not part of this plan."));
                            break;
                        case MsiChainItem m when m.Path != null && !File.Exists(m.Path):
                            errors.Add(new ValidationError("IK132", $"{label} chains '{m.Path}', which does not exist."));
                            break;
                        case ExeChainItem e when e.Download != null:
                            CheckDownload(errors, label, e.Download);
                            if (string.IsNullOrWhiteSpace(e.DetectCondition))
                                errors.Add(new ValidationError("IK134", $"{label}: '{e.Download.ResolvedFileName}' has no DetectCondition, so it would run on every install."));
                            break;
                        case ExeChainItem e when !File.Exists(e.Path):
                            errors.Add(new ValidationError("IK133", $"{label} chains '{e.Path}', which does not exist."));
                            break;
                        case ExeChainItem e when string.IsNullOrWhiteSpace(e.DetectCondition):
                            errors.Add(new ValidationError("IK134",
                                $"{label}: '{Path.GetFileName(e.Path)}' has no DetectCondition, so it would run on every install. " +
                                "Set one, for example a registry or file search result."));
                            break;
                    }
                }

                foreach (var chained in bundle.Chain.Items.OfType<MsiChainItem>().Select(m => m.Definition).Where(d => d != null && d.SideBySide != SideBySideMode.None))
                {
                    if (bundle.SideBySide == SideBySideMode.None)
                        errors.Add(new ValidationError("IK271",
                            $"{label} chains MSI '{chained!.Name}', which installs side by side, but the bundle does not. A newer bundle would then replace the older one together with its MSIs. Set the bundle's SideBySide to the same mode."));
                }

                var variables = new HashSet<string>(StringComparer.Ordinal);
                foreach (var search in bundle.Chain.Searches)
                {
                    if (!variables.Add(search.Variable))
                        errors.Add(new ValidationError("IK264", $"{label} looks up the variable '{search.Variable}' twice. A prerequisite helper can be used once per runtime, version and architecture."));
                    if (search is DotNetBundleSearch dotNet && (dotNet.MajorVersion < 3 || dotNet.MajorVersion > 99))
                        errors.Add(new ValidationError("IK265", $"{label}: .NET {dotNet.MajorVersion} is not a valid major version. Use the major version of the runtime, for example 8."));
                }

                if (bundle.License != null && !IsUrl(bundle.License))
                    CheckOptionalFile(errors, label, bundle.License, "license file", ".rtf");
                CheckOptionalFile(errors, label, bundle.IconFile, "icon", ".ico");
                CheckBranding(errors, label, bundle.Branding);
            }

            return errors;
        }

        /// <summary>Resolves a payload to a directory. Returns <c>null</c> for an unknown payload name.</summary>
        public static string? ResolvePayload(PayloadSource payload, InstallerContext context) =>
            payload.PayloadName != null
                ? context.TryGetPayloadDirectory(payload.PayloadName)
                : Path.GetFullPath(payload.Directory!);

        /// <summary>Resolves a payload to the directory published for a runtime identifier such as <c>linux-x64</c>.</summary>
        public static string? ResolvePayload(PayloadSource payload, InstallerContext context, string runtimeIdentifier) =>
            payload.PayloadName != null
                ? context.TryGetPayloadDirectory(payload.PayloadName + "@" + runtimeIdentifier)
                : ResolvePayload(payload, context);

        /// <summary>
        /// Finds the source file of a path relative to the install directory, by looking in the payloads
        /// whose target folder matches. Returns the payload and full source path, or <c>null</c>.
        /// </summary>
        public static (PayloadSource Payload, string SourcePath)? FindInstalledFile(MsiDefinition msi, InstallerContext context, string installedPath)
        {
            var normalized = installedPath.Replace('/', '\\').TrimStart('\\');
            // Installed paths use backslashes whatever the build machine is: Path.GetDirectoryName would not split them on Linux.
            var lastSeparator = normalized.LastIndexOf('\\');
            var folder = lastSeparator <= 0 ? null : normalized.Substring(0, lastSeparator);
            var fileName = lastSeparator < 0 ? normalized : normalized.Substring(lastSeparator + 1);

            foreach (var payload in msi.Payloads)
            {
                if (!string.Equals(payload.TargetSubdirectory?.Replace('/', '\\'), folder, StringComparison.OrdinalIgnoreCase))
                    continue;

                var directory = ResolvePayload(payload, context);
                if (directory == null)
                    continue;

                var source = Path.Combine(directory, fileName);
                if (File.Exists(source))
                    return (payload, source);
            }

            return null;
        }

        static void CheckLinuxPackage(List<ValidationError> errors, LinuxPackageDefinition package, InstallerContext context)
        {
            var label = $"Linux package '{package.Name}'";

            if (!System.Text.RegularExpressions.Regex.IsMatch(package.ResolvedPackageName, "^[a-z0-9][a-z0-9+.-]+$"))
                errors.Add(new ValidationError("IK405", $"{label}: '{package.ResolvedPackageName}' is not a usable package name. Set one with .WithPackageName(\"my-app\"): lower case letters, digits, '+', '-' and '.', at least two characters."));

            if (string.IsNullOrWhiteSpace(package.Maintainer))
                errors.Add(new ValidationError("IK402", $"{label} has no contact, which Linux packages require. Add an email address, for example .WithPublisher(\"Contoso\", \"support@contoso.com\")."));

            if (package.Payloads.Count == 0)
                errors.Add(new ValidationError("IK110", $"{label} has no files. Add .Content(c => c.Payload(\"MyApp\"))."));

            var directories = new List<(string Target, string Source)>();
            foreach (var payload in package.Payloads)
            {
                var directory = ResolvePayload(payload, context, "linux-x64");
                if (directory == null)
                    errors.Add(new ValidationError("IK111", $"{label} uses payload '{payload.PayloadName}', but the project has no <InstallerPayload> with that name that was published for Linux."));
                else if (!Directory.Exists(directory))
                    errors.Add(new ValidationError("IK112", $"{label}: payload directory '{directory}' does not exist."));
                else
                    directories.Add(((payload.TargetSubdirectory ?? string.Empty).Replace('\\', '/').Trim('/'), directory));
            }

            var executable = package.InstalledMainExecutable;
            if (executable != null && directories.Count == package.Payloads.Count && directories.Count > 0 && !directories.Any(d =>
                    (d.Target.Length == 0 || executable.StartsWith(d.Target + "/", StringComparison.Ordinal)) &&
                    File.Exists(Path.Combine(d.Source, d.Target.Length == 0 ? executable : executable.Substring(d.Target.Length + 1)))))
                errors.Add(new ValidationError("IK404", $"{label}: the main executable '{executable}' is not in any payload. Linux file names are case sensitive and have no .exe."));

            CheckFeatures(errors, package.Features, package.Payloads, label);
            CheckFeaturePackages(errors, package, context, label);
            CheckCommands(errors, package, context, label);

            if (executable == null && (package.FileAssociations.Count > 0 || package.UrlProtocols.Count > 0))
                errors.Add(new ValidationError("IK406", $"{label} has file associations or URL protocols but no main executable to open them."));

            foreach (var association in package.FileAssociations.Where(a => !FileAssociation.IsValidExtension(a.Extension)))
                errors.Add(new ValidationError("IK190", $"{label}: '{association.Extension}' is not a valid file extension. Write it with its dot, for example \".foo\"."));
            foreach (var protocol in package.UrlProtocols.Where(p => !UrlProtocol.IsValidScheme(p.Scheme)))
                errors.Add(new ValidationError("IK191", $"{label}: '{protocol.Scheme}' is not a valid URL scheme. Use letters, digits, '+', '-' and '.', starting with a letter, and no '://'."));

            if (!string.IsNullOrWhiteSpace(package.IconFile))
            {
                if (!File.Exists(package.IconFile))
                    errors.Add(new ValidationError("IK403", $"{label}: the icon '{package.IconFile}' does not exist."));
                else if (!new[] { ".png", ".svg" }.Contains(Path.GetExtension(package.IconFile), StringComparer.OrdinalIgnoreCase))
                    errors.Add(new ValidationError("IK403", $"{label}: the icon '{package.IconFile}' must be a .png or .svg file."));
            }

            if (package.Formats.Any(LinuxPackageDefinition.IsSelfContained))
                CheckSelfContained(errors, package, context, label);
        }

        /// <summary>What an AppImage and a Flatpak need besides the rest.</summary>
        static void CheckSelfContained(List<ValidationError> errors, LinuxPackageDefinition package, InstallerContext context, string label)
        {
            // The rules of Flatpak: at least three parts, and a dash only in the last one. PupNet also refuses '_'.
            const string part = "[A-Za-z][A-Za-z0-9]*";
            var flatpak = package.Formats.Contains(LinuxFormat.Flatpak);
            if (flatpak && string.IsNullOrWhiteSpace(package.AppId))
                errors.Add(new ValidationError("IK410", $"{label} has no app ID, which a Flatpak needs. Add .WithAppId(\"com.contoso.MyApp\") and never change it afterwards."));
            else if (!string.IsNullOrWhiteSpace(package.AppId) && (package.AppId!.Length > 255 || !System.Text.RegularExpressions.Regex.IsMatch(package.AppId, $@"^({part}\.){{2,}}[A-Za-z][A-Za-z0-9-]*\z")))
                errors.Add(new ValidationError("IK410", $"{label}: '{package.AppId}' is not a usable app ID. Use at least three parts of letters and digits, separated by dots, for example com.contoso.MyApp."));

            var executable = package.InstalledMainExecutable;
            if (executable == null)
                errors.Add(new ValidationError("IK411", $"{label} has no main executable, which an AppImage and a Flatpak need. Add .WithMainExecutable(\"MyApp\")."));
            else
            {
                var files = LinuxPackageFiles.Payload(package, context);
                var folder = executable.Substring(0, executable.LastIndexOf('/') + 1);
                if (files.TryGetValue(executable + ".runtimeconfig.json", out var config) && !files.ContainsKey(folder + "libcoreclr.so")
                    && System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(config), @"""frameworks?""\s*:"))
                    errors.Add(new ValidationError("IK412", $"{label} needs an installed .NET runtime, which an AppImage and a Flatpak can't ask for. Remove SelfContained=false from the PublishProperties of the payload."));
            }

            if (flatpak)
            {
                foreach (var permission in package.FlatpakPermissions.Where(p => !System.Text.RegularExpressions.Regex.IsMatch(p, @"^--[^\s;""]+\z")))
                    errors.Add(new ValidationError("IK413", $"{label}: '{permission}' is not a Flatpak permission. Write one per call, for example .WithFlatpakPermission(\"--share=network\")."));
                if (!System.Text.RegularExpressions.Regex.IsMatch(package.FlatpakRuntimeVersion ?? string.Empty, @"^[0-9A-Za-z.]+\z"))
                    errors.Add(new ValidationError("IK413", $"{label}: '{package.FlatpakRuntimeVersion}' is not a version of the Freedesktop runtime. Use one such as 26.08."));
                CheckFlatpakExtensions(errors, package, context, label);
            }

            if (File.Exists(package.IconFile) && string.Equals(Path.GetExtension(package.IconFile), ".png", StringComparison.OrdinalIgnoreCase))
            {
                var (width, height) = PngIcon.Size(package.IconFile!);
                if (width != height || !new[] { 16, 24, 32, 48, 64, 96, 128, 256, 512 }.Contains(width))
                    errors.Add(new ValidationError("IK403", $"{label}: the icon '{package.IconFile}' is {width}x{height}. An AppImage and a Flatpak need a square .png of 16, 24, 32, 48, 64, 96, 128, 256 or 512 pixels, or an .svg."));
            }
        }

        /// <summary>A feature that is off by default becomes a Flatpak extension, which is mounted over one folder of the app.</summary>
        static void CheckFlatpakExtensions(List<ValidationError> errors, LinuxPackageDefinition package, InstallerContext context, string label)
        {
            var packages = package.Split(context);
            if (packages.Count == 1)
                return;

            if (package.AppId?.Contains("-") == true)
                errors.Add(new ValidationError("IK410", $"{label}: the app ID '{package.AppId}' has a dash, which Flatpak doesn't allow for an app with optional features. Leave it out."));

            foreach (var feature in packages.Skip(1))
            {
                var folder = LinuxPackageFiles.CommonFolder(feature, context);
                if (folder.Length == 0 || packages.Any(p => p != feature && LinuxPackageFiles.Payload(p, context).Keys.Any(f => f.StartsWith(folder + "/", StringComparison.Ordinal))))
                    errors.Add(new ValidationError("IK414", $"{label}: the files of '{feature.Name}' are not in one folder of their own, which a Flatpak needs for a feature that is not installed by default. Give the feature a folder, for example .Payload(\"Worker\", \"worker\")."));
            }
        }

        static void CheckCommands(List<ValidationError> errors, LinuxPackageDefinition package, InstallerContext context, string label)
        {
            if (package.Commands.Count == 0)
                return;

            var files = new HashSet<string>(package.Payloads.SelectMany(p => LinuxFiles(p, context)).Select(f => f.Key), StringComparer.Ordinal);
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (package.InstalledMainExecutable != null)
                names.Add(package.ResolvedPackageName);

            foreach (var command in package.Commands)
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(command.Name, @"^[A-Za-z0-9][A-Za-z0-9._+-]*\z"))
                    errors.Add(new ValidationError("IK408", $"{label}: '{command.Name}' is not a usable command name. Use letters, digits, '.', '_', '+' and '-', starting with a letter or digit."));
                else if (!names.Add(command.Name))
                    errors.Add(new ValidationError("IK408", $"{label}: the command '{command.Name}' is defined more than once. The main executable already has the command '{package.ResolvedPackageName}'."));
                if (!files.Contains(command.Executable))
                    errors.Add(new ValidationError("IK409", $"{label}: the program '{command.Executable}' of the command '{command.Name}' is not in any payload. Write its path below the install folder. Linux file names are case sensitive and have no .exe."));
            }
        }

        /// <summary>Features that become packages: usable names, not the main executable, and no file that another package has too.</summary>
        static void CheckFeaturePackages(List<ValidationError> errors, LinuxPackageDefinition package, InstallerContext context, string label)
        {
            var packages = package.Split(context);
            if (packages.Count == 1)
                return;

            var names = new HashSet<string>(StringComparer.Ordinal);
            var owners = new Dictionary<string, LinuxPackageDefinition>(StringComparer.Ordinal);
            foreach (var part in packages)
            {
                if (part.ResolvedPackageName.EndsWith("-", StringComparison.Ordinal) || !names.Add(part.ResolvedPackageName))
                    errors.Add(new ValidationError("IK405", $"{label}: '{part.Name}' would become the package '{part.ResolvedPackageName}', which is empty after the dash or already used. Give the feature another name with letters a-z or digits."));

                var files = new HashSet<string>(part.Payloads.SelectMany(p => LinuxFiles(p, context)).Select(f => f.Key), StringComparer.Ordinal);
                foreach (var file in files.Where(owners.ContainsKey).Take(1))
                    errors.Add(new ValidationError("IK407", $"{label}: '{file}' is in both '{owners[file].ResolvedPackageName}' and '{part.ResolvedPackageName}', and Linux refuses to install two packages with the same file. Put the feature's files in a folder of their own, for example .Payload(\"Worker\", \"worker\")."));
                foreach (var file in files.Where(f => !owners.ContainsKey(f)))
                    owners[file] = part;
            }

            var executable = package.InstalledMainExecutable;
            if (executable != null && owners.TryGetValue(executable, out var owner) && owner != packages[0])
                errors.Add(new ValidationError("IK244", $"{label}: the main executable '{executable}' is in an optional feature, but the menu entry needs it. Move it to .Content(...)."));
        }

        static void CheckMacPackage(List<ValidationError> errors, MacPackageDefinition package, InstallerContext context)
        {
            var label = $"macOS installer '{package.Name}'";

            if (string.IsNullOrWhiteSpace(package.AppId))
                errors.Add(new ValidationError("IK430", $"{label} has no app ID, which macOS needs. Add .WithAppId(\"com.contoso.MyApp\") and never change it afterwards."));
            else if (!System.Text.RegularExpressions.Regex.IsMatch(package.AppId!, @"^[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+\z"))
                errors.Add(new ValidationError("IK430", $"{label}: '{package.AppId}' is not a usable app ID. Use letters, digits and '-' in at least two parts separated by dots, for example com.contoso.MyApp."));

            if (string.IsNullOrWhiteSpace(package.Name) || package.Name.StartsWith(".", StringComparison.Ordinal) || package.Name.IndexOfAny(new[] { '/', ':', '\n', '\r' }) >= 0)
                errors.Add(new ValidationError("IK431", $"{label}: the name is also the file name of the app, so it must not be empty, start with '.' or contain '/' or ':'."));
            if (!System.Text.RegularExpressions.Regex.IsMatch(package.ResolvedPackageName, @"^[A-Za-z0-9][A-Za-z0-9._-]*\z"))
                errors.Add(new ValidationError("IK431", $"{label}: '{package.ResolvedPackageName}' is not a usable file name. Set one with .Mac(m => m.WithPackageName(\"my-app\"))."));

            if (package.AppPayloads.Count == 0)
                errors.Add(new ValidationError("IK110", $"{label} has no files. Add .Content(c => c.Payload(\"MyApp\"))."));

            var executable = package.MainExecutable;
            if (string.IsNullOrWhiteSpace(executable))
                errors.Add(new ValidationError("IK432", $"{label} has no main executable, which a macOS app needs. Add .WithMainExecutable(\"MyApp\")."));
            else if (executable!.IndexOfAny(new[] { '/', '\\' }) >= 0)
                errors.Add(new ValidationError("IK432", $"{label}: the main executable '{executable}' is in a folder. macOS needs it at the top level of the files."));

            foreach (var architecture in MacPackageDefinition.Architectures(context))
            {
                var runtime = MacPackageDefinition.RuntimeIdentifier(architecture);
                var missing = false;
                foreach (var payload in package.Payloads)
                {
                    var directory = ResolvePayload(payload, context, runtime);
                    if (directory == null)
                        errors.Add(new ValidationError("IK111", $"{label} uses payload '{payload.PayloadName}', but the project has no <InstallerPayload> with that name that was published for {runtime}."));
                    else if (!Directory.Exists(directory))
                        errors.Add(new ValidationError("IK112", $"{label}: payload directory '{directory}' does not exist."));
                    missing |= directory == null || !Directory.Exists(directory);
                }

                bool Has(IEnumerable<PayloadSource> payloads) => payloads.SelectMany(p => Files(p, context, runtime)).Any(f => f.Key == executable);
                if (missing || string.IsNullOrWhiteSpace(executable) || Has(package.AppPayloads))
                    continue;
                errors.Add(package.Payloads.Count > package.AppPayloads.Count && Has(package.Payloads)
                    ? new ValidationError("IK244", $"{label}: the main executable '{executable}' is in an optional feature that is not installed by default, but the app needs it. Move it to .Content(...).")
                    : new ValidationError("IK404", $"{label}: the main executable '{executable}' is not in the files for {runtime}. Write it with the same capitals and without .exe."));
            }

            CheckFeatures(errors, package.Features, package.Payloads, label);

            foreach (var association in package.FileAssociations.Where(a => !FileAssociation.IsValidExtension(a.Extension)))
                errors.Add(new ValidationError("IK190", $"{label}: '{association.Extension}' is not a valid file extension. Write it with its dot, for example \".foo\"."));
            foreach (var protocol in package.UrlProtocols.Where(p => !UrlProtocol.IsValidScheme(p.Scheme)))
                errors.Add(new ValidationError("IK191", $"{label}: '{protocol.Scheme}' is not a valid URL scheme. Use letters, digits, '+', '-' and '.', starting with a letter, and no '://'."));

            if (!System.Text.RegularExpressions.Regex.IsMatch(package.MinimumSystemVersion ?? string.Empty, @"^\d+(\.\d+){1,2}\z"))
                errors.Add(new ValidationError("IK433", $"{label}: '{package.MinimumSystemVersion}' is not a macOS version. Use one such as 12.0."));
            if (!string.IsNullOrWhiteSpace(package.EntitlementsFile) && !File.Exists(package.EntitlementsFile))
                errors.Add(new ValidationError("IK434", $"{label}: the entitlements file '{package.EntitlementsFile}' does not exist."));

            if (!string.IsNullOrWhiteSpace(package.IconFile))
                CheckMacIcon(errors, package.IconFile!, label);
        }

        static void CheckMacIcon(List<ValidationError> errors, string icon, string label)
        {
            const string hint = "Use an .icns file, or a square .png of 128, 256, 512 or 1024 pixels. Set one for macOS alone with .Mac(m => m.WithIconFile(\"icon.icns\")).";
            if (!File.Exists(icon))
                errors.Add(new ValidationError("IK403", $"{label}: the icon '{icon}' does not exist."));
            else if (string.Equals(Path.GetExtension(icon), ".png", StringComparison.OrdinalIgnoreCase))
            {
                var (width, height) = PngIcon.Size(icon);
                if (width != height || !new[] { 128, 256, 512, 1024 }.Contains(width))
                    errors.Add(new ValidationError("IK403", $"{label}: the icon '{icon}' is {width}x{height}. {hint}"));
            }
            else if (!string.Equals(Path.GetExtension(icon), ".icns", StringComparison.OrdinalIgnoreCase))
                errors.Add(new ValidationError("IK403", $"{label}: macOS can't use the icon '{icon}'. {hint}"));
        }

        /// <summary>The files a payload installs on Linux: path below the install folder and source path. Empty when the payload is missing.</summary>
        public static IEnumerable<KeyValuePair<string, string>> LinuxFiles(PayloadSource payload, InstallerContext context) => Files(payload, context, "linux-x64");

        /// <summary>The files a payload published for a runtime identifier installs: path below the install folder and source path.</summary>
        internal static IEnumerable<KeyValuePair<string, string>> Files(PayloadSource payload, InstallerContext context, string runtimeIdentifier)
        {
            var directory = ResolvePayload(payload, context, runtimeIdentifier);
            if (directory == null || !Directory.Exists(directory))
                yield break;

            var source = Path.GetFullPath(directory).TrimEnd('/', '\\');
            var target = (payload.TargetSubdirectory ?? string.Empty).Replace('\\', '/').Trim('/');
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var relative = file.Substring(source.Length + 1).Replace(Path.DirectorySeparatorChar, '/');
                yield return new KeyValuePair<string, string>(target.Length == 0 ? relative : target + "/" + relative, file);
            }
        }

        static void CheckFeatures(List<ValidationError> errors, IList<OptionalFeature> features, IList<PayloadSource> payloads, string label)
        {
            var declared = new Dictionary<string, OptionalFeature>(StringComparer.OrdinalIgnoreCase);
            foreach (var feature in features)
            {
                if (string.IsNullOrWhiteSpace(feature.Name) || string.Equals(feature.Id, "Complete", StringComparison.OrdinalIgnoreCase))
                    errors.Add(new ValidationError("IK240", $"{label}: '{feature.Name}' is not a usable feature name. It must not be empty or 'Complete', which InstallKit uses for the files that are always installed."));
                else if (declared.ContainsKey(feature.Id))
                    errors.Add(new ValidationError("IK241", $"{label} declares the feature '{feature.Name}' more than once (names that differ only in spaces or punctuation are the same feature)."));
                else
                    declared[feature.Id] = feature;
            }

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var payload in payloads.Where(p => p.Feature != null))
            {
                var id = new OptionalFeature(payload.Feature!).Id;
                if (!declared.ContainsKey(id))
                    errors.Add(new ValidationError("IK242", $"{label}: files are assigned to the feature '{payload.Feature}', which is not declared. Declare it with .Feature(\"{payload.Feature}\", ...) or MsiDefinition.AddFeature."));
                used.Add(id);
            }

            foreach (var feature in declared.Values.Where(f => !used.Contains(f.Id)))
                errors.Add(new ValidationError("IK243", $"{label}: the feature '{feature.Name}' has no files. Add them inside .Feature(\"{feature.Name}\", f => f.Payload(...)) or .Directory(...)."));
        }

        static void CheckRegistry(List<ValidationError> errors, MsiDefinition msi, string label)
        {
            foreach (var entry in msi.RegistryEntries)
            {
                if (string.IsNullOrWhiteSpace(entry.Key) || entry.Key.StartsWith("\\", StringComparison.Ordinal))
                    errors.Add(new ValidationError("IK170", $"{label}: a registry value under {entry.Hive} has the key '{entry.Key}'. Use a path below the hive without a leading backslash, for example Software\\Contoso\\App."));
                else if (entry.Kind == RegistryValueKind.DWord && entry.DWordValue == null)
                    errors.Add(new ValidationError("IK171", $"{label}: {entry} is a DWord but its value '{entry.Value}' is not a whole number."));

                if (entry.Hive == RegistryHive.LocalMachine && msi.Scope == InstallScope.PerUser)
                    errors.Add(new ValidationError("IK172", $"{label}: {entry} is under HKLM, which a per-user install cannot write. Use RegistryHive.CurrentUser, or install per machine."));
            }
        }

        static void CheckEnvironment(List<ValidationError> errors, string label, MsiDefinition msi)
        {
            foreach (var variable in msi.EnvironmentVariables)
            {
                if (string.IsNullOrWhiteSpace(variable.Name) || variable.Name.IndexOf('=') >= 0)
                    errors.Add(new ValidationError("IK180", $"{label}: '{variable.Name}' is not a valid environment variable name (it must not be empty or contain '=')."));
                else if (string.IsNullOrWhiteSpace(variable.Value))
                    errors.Add(new ValidationError("IK181", $"{label}: the environment variable '{variable.Name}' has no value."));
                else if (variable.IsPath && variable.Action == EnvironmentVariableAction.Set)
                    errors.Add(new ValidationError("IK182", $"{label}: setting PATH would replace the whole variable. Use Machine(m => m.PathEntry(...)) to add a folder, or m.EnvironmentVariable(\"PATH\", ..., EnvironmentVariableAction.Append)."));
                else if (variable.Action != EnvironmentVariableAction.Set && variable.Value.IndexOf(';') >= 0)
                    errors.Add(new ValidationError("IK183", $"{label}: the {variable.Name} entry '{variable.Value}' contains ';'. Add one folder per entry."));
            }
        }

        static void CheckAssociations(List<ValidationError> errors, MsiDefinition msi, InstallerContext context, string label)
        {
            var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var association in msi.FileAssociations)
            {
                if (!FileAssociation.IsValidExtension(association.Extension))
                    errors.Add(new ValidationError("IK190", $"{label}: '{association.Extension}' is not a valid file extension. Write it with its dot, for example \".foo\"."));
                else if (!extensions.Add(association.Extension))
                    errors.Add(new ValidationError("IK193", $"{label} associates '{association.Extension}' more than once."));

                if (!string.IsNullOrWhiteSpace(association.ProgId) && !FileAssociation.IsValidProgId(association.ProgId!))
                    errors.Add(new ValidationError("IK194", $"{label}: the ProgId '{association.ProgId}' must start with a letter and contain only letters, digits, '.' and '_'."));

                CheckHandler(errors, msi, context, label, association.ResolveExecutable(msi), $"file association '{association.Extension}'");
            }

            var schemes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var protocol in msi.UrlProtocols)
            {
                if (!UrlProtocol.IsValidScheme(protocol.Scheme))
                    errors.Add(new ValidationError("IK191", $"{label}: '{protocol.Scheme}' is not a valid URL scheme. Use letters, digits, '+', '-' and '.', starting with a letter, and no '://'."));
                else if (!schemes.Add(protocol.Scheme))
                    errors.Add(new ValidationError("IK195", $"{label} registers the URL scheme '{protocol.Scheme}' more than once."));

                CheckHandler(errors, msi, context, label, protocol.ResolveExecutable(msi), $"URL protocol '{protocol.Scheme}'");
            }
        }

        static void CheckFirewall(List<ValidationError> errors, MsiDefinition msi, InstallerContext context, string label)
        {
            foreach (var rule in msi.FirewallRules)
            {
                var what = $"firewall rule '{rule.Name}'";
                if (string.IsNullOrWhiteSpace(rule.Name))
                    errors.Add(new ValidationError("IK210", $"{label}: a firewall rule has no name."));
                else if (rule.Port == null && rule.Executable == null)
                    errors.Add(new ValidationError("IK211", $"{label}: the {what} names neither a port nor a program. Give it at least one."));

                if (!rule.HasValidPort)
                    errors.Add(new ValidationError("IK212", $"{label}: the {what} has the port '{rule.Port}'. Use a number from 1 to 65535, a range such as 8000-8100, or a comma separated list."));
                else if (rule.Port != null && rule.Protocol == FirewallProtocol.Any)
                    errors.Add(new ValidationError("IK213", $"{label}: the {what} has a port, so its protocol must be Tcp or Udp."));

                if (rule.Executable != null)
                    CheckInstalledFile(errors, msi, context, label, rule.Executable, what);

                if (msi.Scope == InstallScope.PerUser)
                    errors.Add(new ValidationError("IK214", $"{label}: the {what} cannot be created by a per-user install, which does not run elevated. Install per machine."));
            }
        }

        static void CheckXmlValues(List<ValidationError> errors, MsiDefinition msi, InstallerContext context, string label)
        {
            foreach (var edit in msi.XmlValues)
            {
                var what = $"XML value '{edit.XPath}' in '{edit.File}'";
                if (string.IsNullOrWhiteSpace(edit.File))
                {
                    errors.Add(new ValidationError("IK220", $"{label}: an XML value has no file."));
                    continue;
                }

                if (string.Equals(Path.GetExtension(edit.File), ".json", StringComparison.OrdinalIgnoreCase))
                    errors.Add(new ValidationError("IK222", $"{label}: {what}: XmlValue edits XML files only. JSON files are not supported yet."));
                else
                    CheckInstalledFile(errors, msi, context, label, edit.File, $"file of the {what}", allowFeature: true);

                if (!edit.HasValidXPath)
                    errors.Add(new ValidationError("IK221", $"{label}: the XPath '{edit.XPath}' for '{edit.File}' is not valid, for example /configuration/appSettings/add[@key='Server']/@value."));
                else if (edit.Value == null)
                    errors.Add(new ValidationError("IK223", $"{label}: the {what} has no value."));
            }
        }

        static void CheckDataFolders(List<ValidationError> errors, MsiDefinition msi, string label)
        {
            var seenFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in msi.DataFolders)
            {
                if (folder.Root != Environment.SpecialFolder.CommonApplicationData)
                    errors.Add(new ValidationError("IK330", $"{label}: a data folder below {folder.Root} is not supported. Use SpecialFolder.CommonApplicationData (%ProgramData%)."));

                if (!folder.HasValidPath)
                    errors.Add(new ValidationError("IK331", $"{label}: '{folder.Path}' is not a folder path below %ProgramData%. Use a relative path such as Contoso\\My App, without '..', a drive, wildcards or MSI properties."));
                else if (!seenFolders.Add(folder.Path))
                    errors.Add(new ValidationError("IK335", $"{label} declares the data folder '{folder.Path}' more than once."));

                if (folder.Access.Count == 0)
                    errors.Add(new ValidationError("IK332", $"{label}: the data folder '{folder.Path}' gives nobody access. Add Allow(\"SYSTEM\", FolderRights.FullControl) and the accounts that need it."));

                var accounts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var access in folder.Access)
                {
                    if (string.IsNullOrWhiteSpace(access.Account))
                        errors.Add(new ValidationError("IK333", $"{label}: an entry of the data folder '{folder.Path}' has no account. Use a name such as Users or a DOMAIN\\name."));
                    else if (!accounts.Add(access.Account))
                        errors.Add(new ValidationError("IK334", $"{label} gives '{access.Account}' rights on the data folder '{folder.Path}' more than once."));
                }
            }
        }

        static void CheckLaunchConditions(List<ValidationError> errors, MsiDefinition msi, string label)
        {
            foreach (var entry in msi.LaunchConditions)
            {
                if (string.IsNullOrWhiteSpace(entry.Condition))
                    errors.Add(new ValidationError("IK320", $"{label}: a launch condition has no condition. Pass an MSI condition such as VersionNT64."));
                if (string.IsNullOrWhiteSpace(entry.Message))
                    errors.Add(new ValidationError("IK321", $"{label}: the launch condition '{entry.Condition}' has no message. Tell the user what is missing."));
            }
        }

        static void CheckCloseApplications(List<ValidationError> errors, MsiDefinition msi, string label)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rule in msi.CloseApplications)
            {
                if (!rule.IsProcessFileName)
                    errors.Add(new ValidationError("IK230", $"{label}: '{rule.ProcessName}' is not a process file name. Use the name of the program's executable, for example MyApp.exe, without a path."));
                else if (!seen.Add(rule.ProcessName))
                    errors.Add(new ValidationError("IK231", $"{label} closes '{rule.ProcessName}' more than once."));

                if (rule.TimeoutSeconds < 1 || rule.TimeoutSeconds > 600)
                    errors.Add(new ValidationError("IK232", $"{label}: the timeout for closing '{rule.ProcessName}' is {rule.TimeoutSeconds} seconds. Use 1 to 600."));
            }
        }

        static void CheckFolderPermissions(List<ValidationError> errors, MsiDefinition msi, string label)
        {
            var payloadFolders = msi.Payloads.Where(p => p.TargetSubdirectory != null).Select(p => p.TargetSubdirectory!.Replace('/', '\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var permission in msi.FolderPermissions)
            {
                var where = permission.Folder == null ? "the install directory" : $"the folder '{permission.Folder}'";

                if (string.IsNullOrWhiteSpace(permission.Account) || permission.UserName.Length == 0)
                    errors.Add(new ValidationError("IK250", $"{label}: a folder permission for {where} has no account. Use a name such as Users or a DOMAIN\\name such as NT AUTHORITY\\LocalService."));

                if (!permission.HasValidFolder)
                {
                    errors.Add(new ValidationError("IK251", $"{label}: '{permission.Folder}' is not a folder below the install directory. Use a relative path such as data or data\\logs, without '..', a drive or wildcards."));
                    continue;
                }

                // A folder inside a payload folder would be created twice: once by the payload, once by the permission.
                if (permission.Folder != null && payloadFolders.Any(f => permission.Folder.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase)))
                    errors.Add(new ValidationError("IK252", $"{label}: {where} is inside a payload folder, which is not supported yet. Give the permission to the payload folder itself, or use a folder outside the payload folders."));

                if (!seen.Add((permission.Folder ?? "") + "|" + permission.Account))
                    errors.Add(new ValidationError("IK253", $"{label} gives '{permission.Account}' rights on {where} more than once."));
            }
        }

        static void CheckDownload(List<ValidationError> errors, string label, PrerequisiteInstaller download)
        {
            var name = download.ResolvedFileName;
            if (!Uri.TryCreate(download.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                errors.Add(new ValidationError("IK260", $"{label}: the download address '{download.Url}' must be a full https URL."));
            if (!download.HasValidHash)
                errors.Add(new ValidationError("IK261", $"{label}: the SHA-512 hash of '{name}' must be 128 hex digits. Get it with: Get-FileHash -Algorithm SHA512 <file>."));
            if (download.Size <= 0 || download.Size > int.MaxValue)
                errors.Add(new ValidationError("IK262", $"{label}: the size of '{name}' must be given in bytes (1 to 2147483647), for example from (Get-Item <file>).Length."));
            if (name.IndexOfAny(new[] { '\\', '/', ':' }) >= 0 || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                errors.Add(new ValidationError("IK263", $"{label}: '{name}' is not a usable installer file name. Use a name ending in .exe without a path."));
        }

        static void CheckPrompts(List<ValidationError> errors, MsiDefinition msi, string label)
        {
            if (msi.PromptedProperties.Count > PromptedProperty.MaxPerInstaller)
                errors.Add(new ValidationError("IK283", $"{label} asks for {msi.PromptedProperties.Count} values, but the setup page has room for {PromptedProperty.MaxPerInstaller}."));

            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var prompt in msi.PromptedProperties)
            {
                if (!prompt.HasValidName)
                    errors.Add(new ValidationError("IK280", $"{label}: '{prompt.Name}' is not a usable property name. Use capital letters, digits and underscores, starting with a letter, for example SERVER."));
                else if (prompt.IsReserved)
                    errors.Add(new ValidationError("IK284", $"{label}: '{prompt.Name}' is a property that Windows Installer or InstallKit uses itself. Pick another name."));
                else if (!names.Add(prompt.Name) || msi.Properties.Keys.Contains(prompt.Name))
                    errors.Add(new ValidationError("IK281", $"{label}: the property '{prompt.Name}' is defined more than once (as a prompt or with Settings(s => s.Property(...)))."));

                if (string.IsNullOrWhiteSpace(prompt.Label))
                    errors.Add(new ValidationError("IK282", $"{label}: the prompt for '{prompt.Name}' has no label."));
            }
        }

        static void CheckHandler(List<ValidationError> errors, MsiDefinition msi, InstallerContext context, string label, string executable, string what)
        {
            if (string.IsNullOrWhiteSpace(executable))
                errors.Add(new ValidationError("IK192", $"{label}: the {what} has no program. Pass the executable, or set MainExecutable."));
            else
                CheckInstalledFile(errors, msi, context, label, executable, what);
        }

        // allowFeature: a service or an XML edit belongs to the feature of its file and is only there when that feature is installed.
        // Everything else that points at a file (the main executable and its shortcuts, file associations, firewall rules) is
        // installed whatever the user chooses, so its file must be too.
        static void CheckInstalledFile(List<ValidationError> errors, MsiDefinition msi, InstallerContext context, string label, string? path, string what, bool allowFeature = false)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;

            var found = FindInstalledFile(msi, context, path!);
            if (found == null)
                errors.Add(new ValidationError("IK121",
                    $"{label}: the {what} '{path}' is not in any payload. It must be at the top level of a payload's target folder."));
            else if (found.Value.Payload.Feature != null && !allowFeature)
                errors.Add(new ValidationError("IK244",
                    $"{label}: the {what} '{path}' is in the optional feature '{found.Value.Payload.Feature}', but it is set up whether or not that feature is installed. " +
                    "Move the file to a payload without a feature. Only services and XML values may live in a feature."));
        }

        static void CheckUpgradeCode(List<ValidationError> errors, Dictionary<Guid, string> seen, string label, string? upgradeCode)
        {
            if (string.IsNullOrWhiteSpace(upgradeCode))
            {
                errors.Add(new ValidationError("IK101",
                    $"{label} has no UpgradeCode. Generate one once and keep it forever, for example: UpgradeCode = \"{Guid.NewGuid():D}\"."));
                return;
            }

            if (!Guid.TryParse(upgradeCode, out var guid) || guid == Guid.Empty)
            {
                errors.Add(new ValidationError("IK102", $"{label}: UpgradeCode '{upgradeCode}' is not a valid GUID."));
                return;
            }

            if (seen.TryGetValue(guid, out var other))
                errors.Add(new ValidationError("IK103", $"{label} uses the same UpgradeCode as {other}. Every MSI and bundle needs its own."));
            else
                seen[guid] = label;
        }

        static void CheckBranding(List<ValidationError> errors, string label, Branding? branding)
        {
            if (branding == null)
                return;

            if (!string.IsNullOrWhiteSpace(branding.AccentColor) && !IsHexColor(branding.AccentColor!))
                errors.Add(new ValidationError("IK152", $"{label}: accent colour '{branding.AccentColor}' must look like #0067C0."));

            if (!string.IsNullOrWhiteSpace(branding.BackgroundColor) && !IsHexColor(branding.BackgroundColor!))
                errors.Add(new ValidationError("IK153", $"{label}: background colour '{branding.BackgroundColor}' must look like #0F1115."));

            if (!string.IsNullOrWhiteSpace(branding.TextColor) && !IsHexColor(branding.TextColor!))
                errors.Add(new ValidationError("IK154", $"{label}: text colour '{branding.TextColor}' must look like #F3F4F6."));

            if (!string.IsNullOrWhiteSpace(branding.LogoFile))
            {
                if (!File.Exists(branding.LogoFile))
                    errors.Add(new ValidationError("IK140", $"{label}: logo '{branding.LogoFile}' does not exist."));
                else if (!new[] { ".png", ".ico", ".bmp", ".jpg", ".jpeg" }.Contains(Path.GetExtension(branding.LogoFile!).ToLowerInvariant()))
                    errors.Add(new ValidationError("IK141", $"{label}: logo '{branding.LogoFile}' must be a .png, .ico, .bmp or .jpg file."));
            }

            CheckOptionalFile(errors, label, branding.BannerImage, "banner image", ".bmp");
            CheckOptionalFile(errors, label, branding.BackgroundImage, "background image", ".bmp");
        }

        internal static bool IsHexColor(string value) =>
            value.Length == 7 && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit);

        static void CheckOptionalFile(List<ValidationError> errors, string label, string? path, string what, string extension)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;

            if (!File.Exists(path))
                errors.Add(new ValidationError("IK140", $"{label}: {what} '{path}' does not exist."));
            else if (!path!.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                errors.Add(new ValidationError("IK141", $"{label}: {what} '{path}' must be a {extension} file."));
        }

        static bool IsUrl(string value) =>
            value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    }
}

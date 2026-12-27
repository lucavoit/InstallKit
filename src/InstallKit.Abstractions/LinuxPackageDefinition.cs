using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using BuilderGenerator;

namespace InstallKit
{
    public enum LinuxFormat { Deb, Rpm, AppImage, Flatpak }

    /// <summary>A Linux application package. One definition can be built in several formats.</summary>
    public sealed class LinuxPackageDefinition
    {
        internal LinuxPackageDefinition(string name) => Name = name;
        internal LinuxPackageDefinition() : this(string.Empty) { }

        /// <summary>Name shown in the application menu.</summary>
        public string Name { get; internal set; }

        /// <summary>Package and command name. Defaults to the name in lower case with dashes (<c>my-app</c>).</summary>
        public string? PackageName { get; set; }

        public string? Description { get; set; }

        /// <summary>Name and email address, for example <c>Contoso &lt;support@contoso.com&gt;</c>.</summary>
        public string? Maintainer { get; set; }

        /// <summary>A .png or .svg icon.</summary>
        public string? IconFile { get; set; }

        /// <summary>Application menu category, for example <c>Utility</c>.</summary>
        public string? Category { get; set; }

        /// <summary>The program to start, relative to the installed files. No <c>.exe</c>.</summary>
        public string? MainExecutable { get; set; }

        /// <summary>Whether the app gets an application menu entry. Default <c>true</c>.</summary>
        public bool MenuShortcut { get; set; } = true;

        /// <summary>
        /// Identifies the app to Flatpak, for example <c>com.contoso.MyApp</c>. Never change it: Flatpak would see another app.
        /// Without one, no Flatpak is built unless <see cref="Formats"/> asks for it.
        /// </summary>
        public string? AppId { get; set; }

        /// <summary>What a Flatpak may use besides the display and the graphics card, for example <c>--share=network</c>.</summary>
        public IList<string> FlatpakPermissions { get; set; } = new List<string>();

        /// <summary>Version of the Freedesktop runtime a Flatpak runs on.</summary>
        public string FlatpakRuntimeVersion { get; set; } = "26.08";

        /// <summary>The formats to build. Empty means every format the project's Linux engines build.</summary>
        public IList<LinuxFormat> Formats { get; set; } = new List<LinuxFormat>();

        public IList<PayloadSource> Payloads { get; set; } = new List<PayloadSource>();

        /// <summary>Optional parts. Those that are not installed by default become packages of their own, see <see cref="Split"/>.</summary>
        public IList<OptionalFeature> Features { get; set; } = new List<OptionalFeature>();

        public IList<FileAssociation> FileAssociations { get; set; } = new List<FileAssociation>();

        public IList<UrlProtocol> UrlProtocols { get; set; } = new List<UrlProtocol>();

        /// <summary>System packages the app needs besides those the engine adds for .NET and Avalonia.</summary>
        public IList<LinuxDependency> Dependencies { get; set; } = new List<LinuxDependency>();

        /// <summary>Commands besides that of <see cref="MainExecutable"/>, which is named after the package.</summary>
        public IList<LinuxCommand> Commands { get; set; } = new List<LinuxCommand>();

        LinuxPackageDefinition? mainPackage;
        IReadOnlyList<LinuxPackageDefinition> featurePackages = new LinuxPackageDefinition[0];

        /// <summary>For the package of an optional feature: the package it belongs to and installs its files into. Otherwise <c>null</c>.</summary>
        public LinuxPackageDefinition? MainPackage => mainPackage;

        /// <summary>Names of the feature packages to suggest to users of this one.</summary>
        public IReadOnlyList<string> SuggestedPackages => featurePackages.Select(p => p.ResolvedPackageName).ToList();

        /// <summary>The packages of the features that are not part of this one.</summary>
        internal IReadOnlyList<LinuxPackageDefinition> FeaturePackages => featurePackages;

        public string ResolvedPackageName => string.IsNullOrWhiteSpace(PackageName) ? PackageNameOf(Name) : PackageName!;

        /// <summary>Whether the format brings everything the app needs, so it can't depend on packages of the distribution.</summary>
        internal static bool IsSelfContained(LinuxFormat format) => format == LinuxFormat.AppImage || format == LinuxFormat.Flatpak;

        internal static string PackageNameOf(string name) => Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');

        /// <summary>
        /// The packages to build: the main one with every feature that is installed by default, then one for each other feature.
        /// </summary>
        internal IReadOnlyList<LinuxPackageDefinition> Split(InstallerContext context)
        {
            var separate = Features.Where(f => !f.InstalledByDefault).ToList();
            if (separate.Count == 0)
                return new[] { this };

            bool In(PayloadSource payload, OptionalFeature feature) =>
                payload.Feature != null && string.Equals(OptionalFeature.IdOf(payload.Feature), feature.Id, StringComparison.OrdinalIgnoreCase);

            var main = (LinuxPackageDefinition)MemberwiseClone();
            main.Payloads = Payloads.Where(p => !separate.Any(f => In(p, f))).ToList();

            var packages = new List<LinuxPackageDefinition> { main };
            packages.AddRange(separate.Select(feature => new LinuxPackageDefinition($"{Name} {feature.Name}")
            {
                PackageName = $"{ResolvedPackageName}-{PackageNameOf(feature.Name)}",
                Description = string.IsNullOrWhiteSpace(feature.Description) ? $"{feature.Name} for {Name}" : feature.Description,
                Maintainer = Maintainer,
                Formats = Formats,
                Payloads = Payloads.Where(p => In(p, feature)).ToList(),
                mainPackage = main,
            }));
            // A command belongs to the package that has its program.
            foreach (var package in packages)
            {
                var files = new HashSet<string>(package.Payloads.SelectMany(p => InstallerValidator.LinuxFiles(p, context)).Select(f => f.Key), StringComparer.Ordinal);
                package.Commands = Commands.Where(c => files.Contains(c.Executable)).ToList();
            }
            main.featurePackages = packages.Skip(1).ToList();
            return packages;
        }

        /// <summary><see cref="MainExecutable"/> below the install folder, with forward slashes, or <c>null</c>.</summary>
        public string? InstalledMainExecutable => string.IsNullOrWhiteSpace(MainExecutable) ? null : MainExecutable!.Replace('\\', '/').TrimStart('/');
    }

    /// <summary>A command in <c>/usr/bin</c> that starts a program of the app.</summary>
    public sealed class LinuxCommand
    {
        public LinuxCommand(string name, string executable)
        {
            Name = name;
            Executable = executable.Replace('\\', '/').TrimStart('/');
        }

        /// <summary>What users type, for example <c>my-tool</c>.</summary>
        public string Name { get; }

        /// <summary>The program below the install folder, for example <c>tools/my-tool</c>.</summary>
        public string Executable { get; }
    }

    /// <summary>A package of the Linux distribution. Names differ between formats, for example <c>libfoo1</c> and <c>foo-libs</c>.</summary>
    public sealed class LinuxDependency
    {
        public LinuxDependency(LinuxFormat format, string name)
        {
            Format = format;
            Name = name;
        }

        public LinuxFormat Format { get; }

        public string Name { get; }
    }

    /// <summary>Fluent builder for <see cref="LinuxPackageDefinition"/>.</summary>
    [BuilderFor(typeof(LinuxPackageDefinition), includeInternals: true)]
    public partial class LinuxPackageBuilder
    {
        public static LinuxPackageBuilder Create(string name) => new LinuxPackageBuilder().WithValuesFrom(new LinuxPackageDefinition(name));

        public LinuxPackageBuilder WithFormats(params LinuxFormat[] formats) => WithFormats((IList<LinuxFormat>)formats.ToList());

        /// <summary>Adds a system package the app needs. Libraries of .NET and Avalonia are added for you.</summary>
        public LinuxPackageBuilder WithDependency(LinuxFormat format, string packageName)
        {
            MsiBuilder.ListOf(Dependencies, WithDependencies).Add(new LinuxDependency(format, packageName));
            return this;
        }

        /// <summary>
        /// Lets the Flatpak use something outside its sandbox. Without permissions it can only show windows.
        /// </summary>
        /// <param name="permission">As in <c>flatpak build-finish</c>, for example <c>--share=network</c> or <c>--filesystem=home</c>.</param>
        public LinuxPackageBuilder WithFlatpakPermission(string permission)
        {
            MsiBuilder.ListOf(FlatpakPermissions, WithFlatpakPermissions).Add(permission);
            return this;
        }

        /// <summary>Lets users start another program of the app by typing its name. The main executable already has a command, named after the package.</summary>
        /// <param name="name">What users type, for example <c>my-tool</c>.</param>
        /// <param name="executable">The program below the install folder, for example <c>tools/my-tool</c>. It can be in an optional feature.</param>
        public LinuxPackageBuilder WithCommand(string name, string executable)
        {
            MsiBuilder.ListOf(Commands, WithCommands).Add(new LinuxCommand(name, executable));
            return this;
        }

        /// <summary>Includes the Linux build of an <c>&lt;InstallerPayload&gt;</c> project.</summary>
        public LinuxPackageBuilder Content(Action<AppContentBuilder> configure)
        {
            var payloads = new List<PayloadSource>(Payloads.Value ?? new List<PayloadSource>());
            configure(new AppContentBuilder(payloads, null));
            return WithPayloads(payloads);
        }

        /// <summary>An optional part of the app, with its files. It becomes a package of its own unless it is installed by default.</summary>
        public LinuxPackageBuilder Feature(string name, string? description, Action<AppContentBuilder> content, bool installedByDefault = true)
        {
            MsiBuilder.ListOf(Features, WithFeatures).Add(new OptionalFeature(name, description, installedByDefault));
            var payloads = new List<PayloadSource>(Payloads.Value ?? new List<PayloadSource>());
            content(new AppContentBuilder(payloads, name));
            return WithPayloads(payloads);
        }
    }
}

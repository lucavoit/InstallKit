using System;
using System.Collections.Generic;
using System.Linq;
using BuilderGenerator;

namespace InstallKit
{
    /// <summary>The processor of a Mac: Apple Silicon or Intel.</summary>
    public enum MacArchitecture { Arm64, X64 }

    /// <summary>A macOS app in a <c>.pkg</c> installer. One definition is built once per architecture.</summary>
    public sealed class MacPackageDefinition
    {
        internal MacPackageDefinition(string name) => Name = name;
        internal MacPackageDefinition() : this(string.Empty) { }

        /// <summary>Name of the app and of its bundle, <c>My App.app</c>.</summary>
        public string Name { get; internal set; }

        /// <summary>Start of the file name. Defaults to the name in lower case with dashes (<c>my-app</c>).</summary>
        public string? PackageName { get; set; }

        /// <summary>The bundle identifier, for example <c>com.contoso.MyApp</c>. Never change it: macOS would see another app.</summary>
        public string? AppId { get; set; }

        /// <summary>The program to start, at the top level of the files.</summary>
        public string? MainExecutable { get; set; }

        /// <summary>An .icns file, or a square .png of 128, 256, 512 or 1024 pixels.</summary>
        public string? IconFile { get; set; }

        /// <summary>The oldest macOS the app runs on. Default <c>12.0</c>, the oldest that programs made with .NET 10 start on.</summary>
        public string MinimumSystemVersion { get; set; } = "12.0";

        /// <summary>A .entitlements file that replaces the default, which only allows the JIT compiler of .NET. Used when the app is signed.</summary>
        public string? EntitlementsFile { get; set; }

        /// <summary>More texts for <c>Info.plist</c>, for example <c>NSCameraUsageDescription</c>.</summary>
        public IDictionary<string, string> InfoPlistValues { get; set; } = new Dictionary<string, string>();

        public IList<PayloadSource> Payloads { get; set; } = new List<PayloadSource>();

        /// <summary>
        /// Optional parts. Those installed by default are in the app. The others are checkboxes in the installer, and their files go to
        /// <see cref="FeatureDirectory"/>, because adding files to a signed app would break its signature.
        /// </summary>
        public IList<OptionalFeature> Features { get; set; } = new List<OptionalFeature>();

        public IList<FileAssociation> FileAssociations { get; set; } = new List<FileAssociation>();

        public IList<UrlProtocol> UrlProtocols { get; set; } = new List<UrlProtocol>();

        public string ResolvedPackageName => string.IsNullOrWhiteSpace(PackageName) ? LinuxPackageDefinition.PackageNameOf(Name) : PackageName!;

        /// <summary>Where the files of the features that are not installed by default go.</summary>
        public string FeatureDirectory => "/Library/Application Support/" + AppId;

        /// <summary>The features with a checkbox in the installer.</summary>
        public IReadOnlyList<OptionalFeature> SeparateFeatures => Features.Where(f => !f.InstalledByDefault).ToList();

        /// <summary>The files in the app itself.</summary>
        public IReadOnlyList<PayloadSource> AppPayloads => Payloads.Where(p => !SeparateFeatures.Any(f => IsIn(p, f))).ToList();

        /// <summary>The files of one feature.</summary>
        public IReadOnlyList<PayloadSource> PayloadsOf(OptionalFeature feature) => Payloads.Where(p => IsIn(p, feature)).ToList();

        static bool IsIn(PayloadSource payload, OptionalFeature feature) =>
            payload.Feature != null && string.Equals(OptionalFeature.IdOf(payload.Feature), feature.Id, StringComparison.OrdinalIgnoreCase);

        internal static string RuntimeIdentifier(MacArchitecture architecture) => architecture == MacArchitecture.Arm64 ? "osx-arm64" : "osx-x64";

        /// <summary>The architectures the SDK published payloads for, or both when nothing was published.</summary>
        internal static IReadOnlyList<MacArchitecture> Architectures(InstallerContext context)
        {
            var all = new[] { MacArchitecture.Arm64, MacArchitecture.X64 };
            var published = all.Where(a => context.Payloads.Keys.Any(k => k.EndsWith("@" + RuntimeIdentifier(a), StringComparison.OrdinalIgnoreCase))).ToList();
            return published.Count > 0 ? published : all.ToList();
        }
    }

    /// <summary>Fluent builder for <see cref="MacPackageDefinition"/>.</summary>
    [BuilderFor(typeof(MacPackageDefinition), includeInternals: true)]
    public partial class MacPackageBuilder
    {
        public static MacPackageBuilder Create(string name) => new MacPackageBuilder().WithValuesFrom(new MacPackageDefinition(name));

        /// <summary>Adds a text to <c>Info.plist</c>, for example why the app uses the camera (<c>NSCameraUsageDescription</c>).</summary>
        public MacPackageBuilder WithInfoPlistValue(string key, string value)
        {
            var values = new Dictionary<string, string>(InfoPlistValues.Value ?? new Dictionary<string, string>()) { [key] = value };
            return WithInfoPlistValues(values);
        }

        /// <summary>Includes the macOS build of an <c>&lt;InstallerPayload&gt;</c> project.</summary>
        public MacPackageBuilder Content(Action<AppContentBuilder> configure)
        {
            var payloads = new List<PayloadSource>(Payloads.Value ?? new List<PayloadSource>());
            configure(new AppContentBuilder(payloads, null));
            return WithPayloads(payloads);
        }

        /// <summary>An optional part of the app, with its files. It is a checkbox in the installer unless it is installed by default.</summary>
        public MacPackageBuilder Feature(string name, string? description, Action<AppContentBuilder> content, bool installedByDefault = true)
        {
            MsiBuilder.ListOf(Features, WithFeatures).Add(new OptionalFeature(name, description, installedByDefault));
            var payloads = new List<PayloadSource>(Payloads.Value ?? new List<PayloadSource>());
            content(new AppContentBuilder(payloads, name));
            return WithPayloads(payloads);
        }
    }
}

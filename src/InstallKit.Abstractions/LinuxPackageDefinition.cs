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

        public IList<LinuxFormat> Formats { get; set; } = new List<LinuxFormat>();

        public IList<PayloadSource> Payloads { get; set; } = new List<PayloadSource>();

        public IList<FileAssociation> FileAssociations { get; set; } = new List<FileAssociation>();

        public IList<UrlProtocol> UrlProtocols { get; set; } = new List<UrlProtocol>();

        /// <summary>Engine-specific customizations. Each engine only applies the ones it knows.</summary>
        public IList<object> EngineCustomizations { get; set; } = new List<object>();

        public string ResolvedPackageName => string.IsNullOrWhiteSpace(PackageName)
            ? Regex.Replace(Name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-')
            : PackageName!;
    }

    /// <summary>Fluent builder for <see cref="LinuxPackageDefinition"/>.</summary>
    [BuilderFor(typeof(LinuxPackageDefinition), includeInternals: true)]
    public partial class LinuxPackageBuilder
    {
        public static LinuxPackageBuilder Create(string name) => new LinuxPackageBuilder().WithValuesFrom(new LinuxPackageDefinition(name));

        /// <summary>Starts from an MSI: name, description, main executable, file associations and URL schemes. Not the files.</summary>
        public static LinuxPackageBuilder From(MsiDefinition msi)
        {
            var package = new LinuxPackageDefinition(msi.Name)
            {
                Description = msi.Description,
                MainExecutable = msi.MainExecutable != null && msi.MainExecutable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? msi.MainExecutable.Substring(0, msi.MainExecutable.Length - 4) : msi.MainExecutable,
                FileAssociations = msi.FileAssociations.ToList(),
                UrlProtocols = msi.UrlProtocols.ToList(),
            };
            return new LinuxPackageBuilder().WithValuesFrom(package);
        }

        public LinuxPackageBuilder WithFormats(params LinuxFormat[] formats) => WithFormats((IList<LinuxFormat>)formats.ToList());

        public LinuxPackageBuilder Content(Action<LinuxContentBuilder> configure)
        {
            var payloads = new List<PayloadSource>();
            configure(new LinuxContentBuilder(payloads));
            return WithPayloads(payloads);
        }
    }

    public sealed class LinuxContentBuilder
    {
        readonly List<PayloadSource> _payloads;
        internal LinuxContentBuilder(List<PayloadSource> payloads) => _payloads = payloads;

        public LinuxContentBuilder Payload(string payloadName, string? targetSubdirectory = null)
        {
            _payloads.Add(PayloadSource.FromPayload(payloadName, targetSubdirectory));
            return this;
        }

        public LinuxContentBuilder Directory(string sourceDirectory, string? targetSubdirectory = null)
        {
            _payloads.Add(PayloadSource.FromDirectory(sourceDirectory, targetSubdirectory));
            return this;
        }
    }
}

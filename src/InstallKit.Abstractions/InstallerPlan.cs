using System;
using System.Collections.Generic;

namespace InstallKit
{
    /// <summary>Collects the MSIs and bundles an installer project produces.</summary>
    public sealed class InstallerPlan
    {
        readonly List<MsiDefinition> msis = new List<MsiDefinition>();
        readonly List<BundleDefinition> bundles = new List<BundleDefinition>();

        readonly List<AppDefinition> apps = new List<AppDefinition>();
        readonly List<LinuxPackageDefinition> linuxPackages = new List<LinuxPackageDefinition>();

        readonly List<MacPackageDefinition> macPackages = new List<MacPackageDefinition>();

        public InstallerPlan(InstallerContext context) => Context = context;

        public InstallerContext Context { get; }

        public IReadOnlyList<MsiDefinition> Msis => msis;

        public IReadOnlyList<BundleDefinition> Bundles => bundles;

        public IReadOnlyList<LinuxPackageDefinition> LinuxPackages => linuxPackages;

        public IReadOnlyList<MacPackageDefinition> MacPackages => macPackages;

        /// <summary>
        /// Adds an application, described once for every platform. The engines of the project decide what is built from it.
        /// </summary>
        public AppDefinition App(AppBuilder builder)
        {
            var app = (builder ?? throw new ArgumentNullException(nameof(builder))).Build(Context);
            apps.Add(app);
            return app;
        }

        /// <summary>Turns every app into the packages the configured engines can build.</summary>
        internal void ExpandApps(bool windows, bool linux, bool mac)
        {
            foreach (var app in apps)
            {
                if (windows)
                    msis.Add(app.Msi);
                if (linux)
                    linuxPackages.Add(app.Linux);
                if (mac)
                    macPackages.Add(app.Mac);
            }
            apps.Clear();
        }

        /// <summary>Adds a Linux package, built once per format.</summary>
        public LinuxPackageDefinition Linux(LinuxPackageBuilder builder)
        {
            var package = (builder ?? throw new ArgumentNullException(nameof(builder))).Build();
            linuxPackages.Add(package);
            return package;
        }

        /// <summary>Adds a macOS installer, built once per architecture.</summary>
        public MacPackageDefinition Mac(MacPackageBuilder builder)
        {
            var package = (builder ?? throw new ArgumentNullException(nameof(builder))).Build();
            macPackages.Add(package);
            return package;
        }

        /// <summary>Signs every built MSI and bundle with your own signer (overrides InstallKitSignCommand).</summary>
        public InstallerPlan UseSigner(IFileSigner signer)
        {
            Context.Signer = signer ?? throw new ArgumentNullException(nameof(signer));
            return this;
        }

        /// <summary>Adds an MSI. Keep the returned definition to chain it into a bundle.</summary>
        public MsiDefinition Msi(string name, Action<MsiDefinition> configure)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("An MSI needs a name.", nameof(name));

            var msi = new MsiDefinition(name);
            configure(msi);
            msis.Add(msi);
            return msi;
        }

        /// <summary>Adds an MSI built with the fluent <see cref="MsiBuilder"/>. Keep the result to chain it into a bundle.</summary>
        public MsiDefinition Msi(MsiBuilder builder)
        {
            var msi = (builder ?? throw new ArgumentNullException(nameof(builder))).Build();
            if (string.IsNullOrWhiteSpace(msi.Name))
                throw new ArgumentException("An MSI needs a name. Start builders with MsiBuilder.Create(\"Name\").", nameof(builder));

            if (!msis.Contains(msi))
                msis.Add(msi);
            return msi;
        }

        /// <summary>Adds a bundle built with the fluent <see cref="BundleBuilder"/>.</summary>
        public BundleDefinition Bundle(BundleBuilder builder)
        {
            var bundle = (builder ?? throw new ArgumentNullException(nameof(builder))).Build();
            if (string.IsNullOrWhiteSpace(bundle.Name))
                throw new ArgumentException("A bundle needs a name. Start builders with BundleBuilder.Create(\"Name\").", nameof(builder));

            if (!bundles.Contains(bundle))
                bundles.Add(bundle);
            return bundle;
        }

        /// <summary>Adds a bundle (setup .exe). It is built after every MSI.</summary>
        public BundleDefinition Bundle(string name, Action<BundleDefinition> configure)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("A bundle needs a name.", nameof(name));

            var bundle = new BundleDefinition(name);
            configure(bundle);
            bundles.Add(bundle);
            return bundle;
        }
    }
}

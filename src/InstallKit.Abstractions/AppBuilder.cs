using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace InstallKit
{
    /// <summary>
    /// One application, described once. The engines of the project decide what is built from it: an MSI with a Windows engine,
    /// Linux packages with a Linux engine, a .pkg with a macOS engine.
    /// </summary>
    public sealed class AppDefinition
    {
        internal AppDefinition(MsiDefinition msi, LinuxPackageDefinition linux, MacPackageDefinition mac)
        {
            Msi = msi;
            Linux = linux;
            Mac = mac;
        }

        /// <summary>The MSI, for example to chain it into a bundle. Only built when the project has a Windows engine.</summary>
        public MsiDefinition Msi { get; }

        /// <summary>The Linux package. Only built when the project has a Linux engine.</summary>
        public LinuxPackageDefinition Linux { get; }

        /// <summary>The macOS installer. Only built when the project has a macOS engine.</summary>
        public MacPackageDefinition Mac { get; }
    }

    /// <summary>Fluent builder for an application that is the same on every platform, except for what <see cref="Windows"/>, <see cref="Linux"/> and <see cref="Mac"/> add.</summary>
    public sealed class AppBuilder
    {
        readonly string name;
        string? publisher, contact, description, executable, icon, appId;
        bool menuShortcut = true;
        readonly List<PayloadSource> payloads = new List<PayloadSource>();
        readonly List<OptionalFeature> features = new List<OptionalFeature>();
        readonly List<FileAssociation> associations = new List<FileAssociation>();
        readonly List<UrlProtocol> protocols = new List<UrlProtocol>();
        readonly List<Action<MsiBuilder>> windows = new List<Action<MsiBuilder>>();
        readonly List<Action<LinuxPackageBuilder>> linux = new List<Action<LinuxPackageBuilder>>();

        readonly List<Action<MacPackageBuilder>> mac = new List<Action<MacPackageBuilder>>();

        AppBuilder(string name) => this.name = name;

        public static AppBuilder Create(string name) => new AppBuilder(name);

        /// <summary>Who publishes the app, and the email address Linux packages must name.</summary>
        public AppBuilder WithPublisher(string publisherName, string? email = null)
        {
            publisher = publisherName;
            contact = email;
            return this;
        }

        /// <summary>
        /// Identifies the app to macOS and Flatpak, for example <c>com.contoso.MyApp</c>. Never change it: they would see another app.
        /// Windows uses the upgrade code instead.
        /// </summary>
        public AppBuilder WithAppId(string id) { appId = id; return this; }

        public AppBuilder WithDescription(string text) { description = text; return this; }

        /// <summary>The program to start, without <c>.exe</c>.</summary>
        public AppBuilder WithMainExecutable(string fileName) { executable = TrimExe(fileName); return this; }

        /// <summary>One .png (at most 256x256) for every platform. The Windows .ico is made from it.</summary>
        public AppBuilder WithIcon(string pngFile) { icon = pngFile; return this; }

        /// <summary>Start menu shortcut on Windows, application menu entry on Linux. macOS always lists the app. Default <c>true</c>.</summary>
        public AppBuilder WithMenuShortcut(bool enabled) { menuShortcut = enabled; return this; }

        /// <summary>The files. A payload is published for each platform the engines build for.</summary>
        public AppBuilder Content(Action<AppContentBuilder> configure)
        {
            configure(new AppContentBuilder(payloads, null));
            return this;
        }

        /// <summary>
        /// An optional part of the app, with its files. On Windows users pick it in the setup. On Linux a feature that is installed
        /// by default is part of the main package, and any other becomes a package of its own (<c>my-app-samples</c>).
        /// On macOS a feature that is installed by default is part of the app, and any other is a checkbox in the installer.
        /// </summary>
        public AppBuilder Feature(string featureName, string? text, Action<AppContentBuilder> content, bool installedByDefault = true)
        {
            features.Add(new OptionalFeature(featureName, text, installedByDefault));
            content(new AppContentBuilder(payloads, featureName));
            return this;
        }

        /// <inheritdoc cref="Feature(string, string, Action{AppContentBuilder}, bool)"/>
        public AppBuilder Feature(string featureName, Action<AppContentBuilder> content, bool installedByDefault = true) => Feature(featureName, null, content, installedByDefault);

        public AppBuilder FileAssociation(string extension, string fileTypeName) { associations.Add(new FileAssociation(extension, fileTypeName)); return this; }

        public AppBuilder UrlProtocol(string scheme, string text) { protocols.Add(new UrlProtocol(scheme, text)); return this; }

        /// <summary>Windows-only settings. Runs after the shared ones, so it can also override them. Ignored without a Windows engine.</summary>
        public AppBuilder Windows(Action<MsiBuilder> configure) { windows.Add(configure); return this; }

        /// <summary>Linux-only settings. Runs after the shared ones, so it can also override them. Ignored without a Linux engine.</summary>
        public AppBuilder Linux(Action<LinuxPackageBuilder> configure) { linux.Add(configure); return this; }

        /// <summary>macOS-only settings. Runs after the shared ones, so it can also override them. Ignored without a macOS engine.</summary>
        public AppBuilder Mac(Action<MacPackageBuilder> configure) { mac.Add(configure); return this; }

        internal AppDefinition Build(InstallerContext context)
        {
            var msi = MsiBuilder.Create(name).WithValuesFrom(new MsiDefinition(name)
            {
                Manufacturer = publisher,
                Description = description,
                MainExecutable = executable == null ? null : executable + ".exe",
                IconFile = icon == null ? null : PngIcon.ToIco(icon, context.IntermediateDirectory),
                Payloads = payloads.ToList(),
                Features = features.ToList(),
                FileAssociations = associations.ToList(),
                UrlProtocols = protocols.ToList(),
                Shortcuts = new ShortcutOptions { StartMenu = menuShortcut },
            });
            foreach (var configure in windows)
                configure(msi);

            var package = LinuxPackageBuilder.Create(name).WithValuesFrom(new LinuxPackageDefinition(name)
            {
                Description = description,
                Maintainer = contact == null ? null : $"{publisher} <{contact}>",
                AppId = appId,
                MainExecutable = executable,
                IconFile = icon,
                MenuShortcut = menuShortcut,
                Payloads = payloads.ToList(),
                Features = features.ToList(),
                FileAssociations = associations.ToList(),
                UrlProtocols = protocols.ToList(),
            });
            foreach (var configure in linux)
                configure(package);

            var macPackage = MacPackageBuilder.Create(name).WithValuesFrom(new MacPackageDefinition(name)
            {
                AppId = appId,
                MainExecutable = executable,
                IconFile = icon,
                Payloads = payloads.ToList(),
                Features = features.ToList(),
                FileAssociations = associations.ToList(),
                UrlProtocols = protocols.ToList(),
            });
            foreach (var configure in mac)
                configure(macPackage);

            return new AppDefinition(msi.Build(), package.Build(), macPackage.Build());
        }

        static string TrimExe(string file) =>
            file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file.Substring(0, file.Length - 4) : file;
    }

    /// <summary>The files of an app. Used by <see cref="AppBuilder.Content"/>.</summary>
    public sealed class AppContentBuilder
    {
        readonly List<PayloadSource> payloads;
        readonly string? feature;

        internal AppContentBuilder(List<PayloadSource> payloads, string? feature)
        {
            this.payloads = payloads;
            this.feature = feature;
        }

        /// <summary>Includes the published output of an <c>&lt;InstallerPayload&gt;</c> project.</summary>
        public AppContentBuilder Payload(string payloadName, string? targetSubdirectory = null)
        {
            payloads.Add(PayloadSource.FromPayload(payloadName, targetSubdirectory, feature));
            return this;
        }

        /// <summary>Includes every file of a directory (recursively), the same on every platform.</summary>
        public AppContentBuilder Directory(string sourceDirectory, string? targetSubdirectory = null)
        {
            payloads.Add(PayloadSource.FromDirectory(sourceDirectory, targetSubdirectory, feature));
            return this;
        }
    }

    /// <summary>Wraps a .png in an .ico, which can hold one unchanged since Windows Vista.</summary>
    static class PngIcon
    {
        public static (int Width, int Height) Size(string pngFile)
        {
            var png = File.ReadAllBytes(pngFile);
            if (png.Length < 24 || png[0] != 0x89 || png[1] != 'P')
                throw new InstallerValidationException(new[] { new ValidationError("IK403", $"The icon '{pngFile}' is not a PNG file.") });
            int Number(int offset) => (png[offset] << 24) | (png[offset + 1] << 16) | (png[offset + 2] << 8) | png[offset + 3];
            return (Number(16), Number(20));
        }

        public static string ToIco(string pngFile, string directory)
        {
            if (!File.Exists(pngFile) || !string.Equals(Path.GetExtension(pngFile), ".png", StringComparison.OrdinalIgnoreCase))
                return pngFile; // validation reports it

            var png = File.ReadAllBytes(pngFile);
            var (width, height) = Size(pngFile);
            if (width > 256 || height > 256)
                throw new InstallerValidationException(new[] { new ValidationError("IK403", $"The icon '{pngFile}' is {width}x{height}. Use a .png of at most 256x256.") });

            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, Path.GetFileNameWithoutExtension(pngFile) + ".ico");
            using (var writer = new BinaryWriter(File.Create(path)))
            {
                writer.Write((short)0); writer.Write((short)1); writer.Write((short)1); // reserved, type icon, one image
                writer.Write((byte)(width % 256)); writer.Write((byte)(height % 256)); // 0 means 256
                writer.Write((short)0); writer.Write((short)1); writer.Write((short)32); // palette and reserved, planes, bits per pixel
                writer.Write(png.Length); writer.Write(22);
                writer.Write(png);
            }
            return path;
        }
    }
}

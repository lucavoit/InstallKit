using System;
using System.Collections.Generic;

namespace InstallKit
{
    /// <summary>
    /// A tool that turns the engine-neutral model into packages. An engine implements the interface of each platform it
    /// builds for: <see cref="IWindowsEngine"/>, <see cref="ILinuxEngine"/>, <see cref="IMacEngine"/> or several. A project can use several engines.
    /// </summary>
    public interface IInstallerEngine
    {
        /// <summary>Short name used in log output.</summary>
        string Name { get; }
    }

    /// <summary>Builds MSIs and setup bundles.</summary>
    public interface IWindowsEngine : IInstallerEngine
    {
        /// <summary>Optional features this engine supports.</summary>
        InstallerCapabilities Capabilities { get; }

        /// <summary>Builds an MSI and returns the path of the .msi file.</summary>
        string BuildMsi(MsiDefinition msi, InstallerContext context);

        /// <summary>Builds a bundle and returns the path of the setup .exe.</summary>
        /// <param name="bundle">The bundle to build.</param>
        /// <param name="builtMsis">Paths of the MSIs built earlier in this run, for chained <see cref="MsiDefinition"/>s.</param>
        /// <param name="context">The build inputs.</param>
        string BuildBundle(BundleDefinition bundle, IReadOnlyDictionary<MsiDefinition, string> builtMsis, InstallerContext context);
    }

    /// <summary>Builds Linux packages in one or more formats.</summary>
    public interface ILinuxEngine : IInstallerEngine
    {
        /// <summary>The formats this engine can build. Each requested format goes to the first engine that lists it.</summary>
        IReadOnlyCollection<LinuxFormat> Formats { get; }

        /// <summary>Builds the package in one format and returns the path of the file.</summary>
        string BuildPackage(LinuxPackageDefinition package, LinuxFormat format, InstallerContext context);
    }

    /// <summary>Builds macOS installers.</summary>
    public interface IMacEngine : IInstallerEngine
    {
        /// <summary>Builds the installer for one architecture and returns the path of the file.</summary>
        string BuildPackage(MacPackageDefinition package, MacArchitecture architecture, InstallerContext context);
    }

    /// <summary>
    /// Names an engine type the entry assembly uses. The InstallKit SDK adds one per engine in the
    /// <c>InstallKitEngine</c> MSBuild property.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class InstallerEngineAttribute : Attribute
    {
        public InstallerEngineAttribute(string engineTypeName) => EngineTypeName = engineTypeName;

        /// <summary>Assembly-qualified type name of an <see cref="IInstallerEngine"/> with a parameterless constructor.</summary>
        public string EngineTypeName { get; }
    }
}

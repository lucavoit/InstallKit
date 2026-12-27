using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace InstallKit
{
    /// <summary>
    /// Entry point of an installer project:
    /// <code>
    /// return InstallerHost.Run(args, plan =&gt; plan.Msi("My App", msi =&gt; { ... }));
    /// </code>
    /// </summary>
    public static class InstallerHost
    {
        /// <summary>Validates and builds the plan. Returns a process exit code.</summary>
        /// <param name="args">Command-line arguments (see <see cref="InstallerContext.FromEnvironment"/>).</param>
        /// <param name="configure">Defines the MSIs and bundles.</param>
        /// <param name="engines">Optional engines. Defaults to those named by <see cref="InstallerEngineAttribute"/>.</param>
        public static int Run(string[] args, Action<InstallerPlan> configure, params IInstallerEngine[] engines)
        {
            try
            {
                var context = InstallerContext.FromEnvironment(args);
                var plan = new InstallerPlan(context);
                configure(plan);

                var outputs = Build(plan, engines.Length > 0 ? engines : ResolveEngines(Assembly.GetEntryAssembly()));

                if (context.OutputsFile != null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(context.OutputsFile))!);
                    File.WriteAllLines(context.OutputsFile, outputs);
                }

                foreach (var output in outputs)
                    Console.WriteLine($"InstallKit: built {output}");

                return 0;
            }
            catch (InstallerValidationException ex)
            {
                foreach (var error in ex.Errors)
                    Console.Error.WriteLine(error);
                return 1;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"InstallKit : error IK900: {ex.Message}");
                Console.Error.WriteLine(ex);
                return 1;
            }
        }

        /// <summary>Validates the plan, builds every MSI, bundle, Linux package and macOS installer, and returns the output paths.</summary>
        public static IReadOnlyList<string> Build(InstallerPlan plan, params IInstallerEngine[] engines)
        {
            var windows = engines.OfType<IWindowsEngine>().FirstOrDefault();
            var linux = engines.OfType<ILinuxEngine>().ToList();
            var mac = engines.OfType<IMacEngine>().FirstOrDefault();
            plan.ExpandApps(windows != null, linux.Count > 0, mac != null);
            foreach (var package in plan.LinuxPackages.Where(p => p.Formats.Count == 0))
                package.Formats = DefaultFormats(package, linux.SelectMany(e => e.Formats).Distinct().ToList());
            CheckEngines(plan, engines, windows);
            if (windows != null)
                ApplyCapabilities(plan, windows);
            SideBySide.Apply(plan);

            var errors = InstallerValidator.Validate(plan);
            if (errors.Count > 0)
                throw new InstallerValidationException(errors);

            foreach (var warning in PlatformChecks.Warnings(plan))
                Console.WriteLine(warning);

            Directory.CreateDirectory(plan.Context.OutputDirectory);
            Directory.CreateDirectory(plan.Context.IntermediateDirectory);

            var outputs = new List<string>();
            var builtMsis = new Dictionary<MsiDefinition, string>();

            foreach (var msi in plan.Msis)
            {
                var path = windows!.BuildMsi(msi, plan.Context);
                EnsureBuilt(path, $"MSI '{msi.Name}'", windows);
                plan.Context.Signer?.Sign(path); // before any bundle embeds it
                builtMsis[msi] = path;
                outputs.Add(path);
            }

            // Bundles are signed by the engine: the bootstrapper engine inside the bundle has to be signed
            // before the bundle itself, which only the engine knows how to do.
            foreach (var bundle in plan.Bundles)
            {
                var path = windows!.BuildBundle(bundle, builtMsis, plan.Context);
                EnsureBuilt(path, $"bundle '{bundle.Name}'", windows);
                outputs.Add(path);
            }

            foreach (var package in plan.LinuxPackages.SelectMany(p => p.Split(plan.Context)))
            {
                foreach (var format in package.Formats)
                {
                    if (format == LinuxFormat.AppImage && package.MainPackage != null)
                    {
                        Console.WriteLine($"InstallKit: '{package.Name}' is not in the AppImage, because the feature is not installed by default and an AppImage has no add-ons.");
                        continue;
                    }

                    var engine = LinuxEngineFor(engines, format)!;
                    var path = engine.BuildPackage(package, format, plan.Context);
                    EnsureBuilt(path, $"{format} package '{package.Name}'", engine);
                    outputs.Add(path);
                }
            }

            foreach (var package in plan.MacPackages)
            {
                foreach (var architecture in MacPackageDefinition.Architectures(plan.Context))
                {
                    var path = mac!.BuildPackage(package, architecture, plan.Context);
                    EnsureBuilt(path, $"{architecture} macOS installer '{package.Name}'", mac);
                    outputs.Add(path);
                }
            }

            return outputs;
        }

        /// <summary>Everything the engines build, but a Flatpak only once the app has the ID it needs.</summary>
        static IList<LinuxFormat> DefaultFormats(LinuxPackageDefinition package, IList<LinuxFormat> formats)
        {
            if (!string.IsNullOrWhiteSpace(package.AppId) || formats.Count < 2 || !formats.Remove(LinuxFormat.Flatpak))
                return formats;
            Console.WriteLine($"InstallKit: no Flatpak of '{package.Name}', because it has no app ID. To build one, add .WithAppId(\"com.contoso.MyApp\").");
            return formats;
        }

        static ILinuxEngine? LinuxEngineFor(IInstallerEngine[] engines, LinuxFormat format) =>
            engines.OfType<ILinuxEngine>().FirstOrDefault(e => e.Formats.Contains(format));

        /// <summary>Every output needs an engine that can build it.</summary>
        static void CheckEngines(InstallerPlan plan, IInstallerEngine[] engines, IWindowsEngine? windows)
        {
            var errors = new List<ValidationError>();
            if (windows == null && plan.Msis.Count + plan.Bundles.Count > 0)
                errors.Add(new ValidationError("IK400", "The plan has an MSI or bundle, but no Windows engine is configured. Add WixSharp to InstallKitEngine."));

            if (plan.MacPackages.Count > 0 && !engines.OfType<IMacEngine>().Any())
                errors.Add(new ValidationError("IK401", $"No configured engine builds macOS installers, which '{plan.MacPackages[0].Name}' is. Add PkgBuild to InstallKitEngine."));

            foreach (var package in plan.LinuxPackages)
                foreach (var format in package.Formats.Where(f => LinuxEngineFor(engines, f) == null))
                    errors.Add(new ValidationError("IK401", $"No configured engine builds {format} packages, which '{package.Name}' asks for. Add one that does to InstallKitEngine, for example WixSharp;Nfpm, or PupNet for AppImage and Flatpak."));

            if (errors.Count > 0)
                throw new InstallerValidationException(errors);
        }

        /// <summary>
        /// Adapts the plan to what the engine supports: a default UI becomes the best one the engine has, a chosen modern UI
        /// the engine lacks falls back with a warning; install event handlers without engine support are an error.
        /// </summary>
        static void ApplyCapabilities(InstallerPlan plan, IWindowsEngine engine)
        {
            var errors = new List<ValidationError>();

            foreach (var msi in plan.Msis)
            {
                // Nothing was chosen: the best UI this engine has, without a warning (nobody asked for it).
                if (msi.Ui == InstallerUi.Default)
                {
                    msi.Ui = engine.Capabilities.HasFlag(InstallerCapabilities.WpfUi) ? InstallerUi.ModernFlat
                        : engine.Capabilities.HasFlag(InstallerCapabilities.ModernUi) ? InstallerUi.ModernInstallDir
                        : InstallerUi.Minimal;
                }

                if (msi.Ui == InstallerUi.ModernFlat && !engine.Capabilities.HasFlag(InstallerCapabilities.WpfUi))
                {
                    Console.WriteLine($"InstallKit : warning IK200: the {engine.Name} engine has no WPF dialogs; MSI '{msi.Name}' uses the native modern dialogs instead of the flat ones.");
                    msi.Ui = InstallerUi.ModernInstallDir;
                }

                if (msi.Ui == InstallerUi.ModernWpf && !engine.Capabilities.HasFlag(InstallerCapabilities.WpfUi))
                {
                    Console.WriteLine($"InstallKit : warning IK200: the {engine.Name} engine has no WPF dialogs; MSI '{msi.Name}' uses the native modern dialogs.");
                    msi.Ui = InstallerUi.Modern;
                }

                if ((msi.Ui == InstallerUi.Modern || msi.Ui == InstallerUi.ModernInstallDir) && !engine.Capabilities.HasFlag(InstallerCapabilities.ModernUi))
                {
                    Console.WriteLine($"InstallKit : warning IK200: the {engine.Name} engine has no modern UI; MSI '{msi.Name}' uses the classic dialogs.");
                    msi.Ui = msi.Ui == InstallerUi.ModernInstallDir ? InstallerUi.InstallDir : InstallerUi.Minimal;
                }

                if (msi.EventHandlers.Count > 0 && !engine.Capabilities.HasFlag(InstallerCapabilities.InstallEvents))
                    errors.Add(new ValidationError("IK201", $"MSI '{msi.Name}' has install event handlers, which the {engine.Name} engine does not support."));
            }

            if (errors.Count > 0)
                throw new InstallerValidationException(errors);
        }

        /// <summary>Creates the engines named by the assembly's <see cref="InstallerEngineAttribute"/>s.</summary>
        public static IInstallerEngine[] ResolveEngines(Assembly? assembly)
        {
            var names = assembly?.GetCustomAttributes(typeof(InstallerEngineAttribute), false)
                                 .OfType<InstallerEngineAttribute>().Select(a => a.EngineTypeName).ToList();

            if (names == null || names.Count == 0)
                throw new InvalidOperationException(
                    "No installer engine is configured. Use the InstallKit SDK (it sets them from the InstallKitEngine property) " +
                    "or pass engines to InstallerHost.Run.");

            return names.Select(name => (IInstallerEngine)Activator.CreateInstance(
                Type.GetType(name, throwOnError: false)
                ?? throw new InvalidOperationException($"Installer engine type '{name}' could not be loaded. Is its package referenced?"))!).ToArray();
        }

        static void EnsureBuilt(string? path, string what, IInstallerEngine engine)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                throw new InvalidOperationException($"The {engine.Name} engine did not produce {what}. See the output above.");
        }
    }
}

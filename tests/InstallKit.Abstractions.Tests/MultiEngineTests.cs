using System.Collections.Generic;
using System.IO;
using System.Linq;
using System;
using InstallKit;
using Xunit;
public class MultiEngineTests
{
    static string Touch(InstallerContext c, string n) { var p = Path.Combine(c.OutputDirectory, n); File.WriteAllText(p, ""); return p; }
    sealed class Wix : IWindowsEngine
    {
        public string Name => "wix"; public InstallerCapabilities Capabilities => InstallerCapabilities.ModernUi;
        public string BuildMsi(MsiDefinition m, InstallerContext c) => Touch(c, m.ResolvedOutputFileName + ".msi");
        public string BuildBundle(BundleDefinition b, IReadOnlyDictionary<MsiDefinition, string> m, InstallerContext c) => throw new NotSupportedException();
    }
    sealed class Linux(string name, params LinuxFormat[] formats) : ILinuxEngine
    {
        public string Name => name; public IReadOnlyCollection<LinuxFormat> Formats => formats;
        public string BuildPackage(LinuxPackageDefinition p, LinuxFormat f, InstallerContext c) => Touch(c, $"{p.ResolvedPackageName}.{p.MainExecutable}.{name}.{f}");
    }
    static InstallerPlan Plan(params LinuxFormat[] formats)
    {
        var dir = Directory.CreateTempSubdirectory().FullName; File.WriteAllText(Path.Combine(dir, "MyApp.exe"), ""); File.WriteAllText(Path.Combine(dir, "MyApp"), "");
        var plan = new InstallerPlan(new InstallerContext(new Version(1, 2, 3), Path.Combine(dir, "out"), Path.Combine(dir, "obj"), "Release",
            new Dictionary<string, string> { ["MyApp"] = dir, ["MyApp.Linux"] = dir }));
        var app = plan.Msi(MsiBuilder.Create("My App").WithManufacturer("Contoso").WithUpgradeCode(Guid.NewGuid().ToString())
            .WithMainExecutable("MyApp.exe").Content(c => c.Payload("MyApp")));
        plan.Linux(LinuxPackageBuilder.From(app).WithFormats(formats).WithMaintainer("Contoso <support@contoso.com>")
            .WithIconFile("icon.png").WithCategory("Utility").Content(c => c.Payload("MyApp.Linux")));
        return plan;
    }
    [Fact] public void Each_output_goes_to_the_engine_that_builds_it()
    {
        var o = InstallerHost.Build(Plan(LinuxFormat.Deb, LinuxFormat.Rpm, LinuxFormat.AppImage), new Wix(),
            new Linux("nfpm", LinuxFormat.Deb, LinuxFormat.Rpm), new Linux("pupnet", LinuxFormat.Deb, LinuxFormat.AppImage));
        Assert.Equal(new[] { "MyApp.msi", "my-app.MyApp.nfpm.Deb", "my-app.MyApp.nfpm.Rpm", "my-app.MyApp.pupnet.AppImage" }, o.Select(Path.GetFileName));
    }
    [Fact] public void A_format_without_an_engine_is_an_error() =>
        Assert.Contains("IK203", Assert.Throws<InstallerValidationException>(() => InstallerHost.Build(Plan(LinuxFormat.Flatpak), new Wix(), new Linux("nfpm", LinuxFormat.Deb))).Message);
    [Fact] public void An_msi_without_a_windows_engine_is_an_error() =>
        Assert.Contains("IK202", Assert.Throws<InstallerValidationException>(() => InstallerHost.Build(Plan(LinuxFormat.Deb), new Linux("nfpm", LinuxFormat.Deb))).Message);
}

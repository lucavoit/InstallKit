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
    sealed class Mac : IMacEngine
    {
        public string Name => "mac";
        public string BuildPackage(MacPackageDefinition p, MacArchitecture a, InstallerContext c) => Touch(c, $"{p.AppId}.{p.MainExecutable}.{a}");
    }
    static InstallerPlan Plan(bool contact = true)
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        File.WriteAllText(Path.Combine(dir, "MyApp.exe"), "");
        File.WriteAllText(Path.Combine(dir, "MyApp"), "");
        var png = new byte[24]; new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }.CopyTo(png, 0); png[18] = 1; png[22] = 1; // 256x256
        var icon = Path.Combine(dir, "icon.png"); File.WriteAllBytes(icon, png);
        var plan = new InstallerPlan(new InstallerContext(new Version(1, 2, 3), Path.Combine(dir, "out"), Path.Combine(dir, "obj"), "Release",
            new Dictionary<string, string> { ["MyApp"] = dir, ["MyApp@linux-x64"] = dir, ["MyApp@osx-arm64"] = dir }));
        plan.App(AppBuilder.Create("My App")
            .WithPublisher("Contoso", contact ? "support@contoso.com" : null)
            .WithMainExecutable("MyApp")
            .WithAppId("com.contoso.MyApp")
            .WithIcon(icon)
            .Content(c => c.Payload("MyApp"))
            .FileAssociation(".foo", "Foo document")
            .Windows(w => w.WithUpgradeCode("0b6f9a8e-3c1d-4e57-9a43-6d2f1c8b7e10"))
            .Linux(l => l.WithCategory("Utility")));
        return plan;
    }
    static readonly Linux Nfpm = new("nfpm", LinuxFormat.Deb, LinuxFormat.Rpm);
    static readonly Linux PupNet = new("pupnet", LinuxFormat.Deb, LinuxFormat.AppImage);
    static string[] Build(params IInstallerEngine[] engines) => InstallerHost.Build(Plan(), engines).Select(o => Path.GetFileName(o)!).ToArray();

    [Fact] public void One_windows_engine() => Assert.Equal(new[] { "MyApp.msi" }, Build(new Wix()));
    [Fact] public void One_linux_engine() => Assert.Equal(new[] { "my-app.MyApp.nfpm.Deb", "my-app.MyApp.nfpm.Rpm" }, Build(Nfpm));
    [Fact] public void Two_engines() => Assert.Equal(new[] { "MyApp.msi", "my-app.MyApp.nfpm.Deb", "my-app.MyApp.nfpm.Rpm" }, Build(new Wix(), Nfpm));
    [Fact] public void Three_engines_build_each_format_once() =>
        Assert.Equal(new[] { "MyApp.msi", "my-app.MyApp.nfpm.Deb", "my-app.MyApp.nfpm.Rpm", "my-app.MyApp.pupnet.AppImage" }, Build(new Wix(), Nfpm, PupNet));

    [Fact] public void A_mac_engine() => Assert.Equal(new[] { "com.contoso.MyApp.MyApp.Arm64" }, Build(new Mac()));
    [Fact] public void The_app_id_is_shared_and_can_be_overridden()
    {
        var plan = Plan(); InstallerHost.Build(plan, Nfpm, new Mac());
        Assert.Equal("com.contoso.MyApp", plan.LinuxPackages.Single().AppId); Assert.Equal("com.contoso.MyApp", plan.MacPackages.Single().AppId);
        var app = new InstallerPlan(plan.Context).App(AppBuilder.Create("My App").WithAppId("a.b").Mac(m => m.WithAppId("c.d")));
        Assert.Equal("a.b", app.Linux.AppId); Assert.Equal("c.d", app.Mac.AppId);
    }
    [Fact] public void A_mac_installer_without_an_engine_is_an_error()
    {
        var plan = Plan(); plan.Mac(MacPackageBuilder.Create("Other"));
        Assert.Contains("IK401", Assert.Throws<InstallerValidationException>(() => InstallerHost.Build(plan, Nfpm)).Message);
    }

    [Fact] public void Shared_settings_reach_both_platforms()
    {
        var plan = Plan(); InstallerHost.Build(plan, new Wix(), Nfpm);
        var msi = Assert.Single(plan.Msis); var linux = Assert.Single(plan.LinuxPackages);
        Assert.Equal("MyApp.exe", msi.MainExecutable); Assert.Equal("MyApp", linux.MainExecutable);
        Assert.Equal("Contoso", msi.Manufacturer); Assert.Equal("Contoso <support@contoso.com>", linux.Maintainer);
        Assert.EndsWith(".ico", msi.IconFile); Assert.EndsWith(".png", linux.IconFile);
        Assert.Single(msi.FileAssociations); Assert.Single(linux.FileAssociations);
    }
    [Fact] public void A_contact_is_only_needed_for_linux()
    {
        InstallerHost.Build(Plan(contact: false), new Wix());
        Assert.Contains("IK402", Assert.Throws<InstallerValidationException>(() => InstallerHost.Build(Plan(contact: false), Nfpm)).Message);
    }
    static InstallerPlan PlanWithFeature(string name, Action<AppContentBuilder> files, string executable = "MyApp")
    {
        var plan = Plan(); var app = AppBuilder.Create("My App").WithPublisher("Contoso", "support@contoso.com").WithMainExecutable(executable).Content(c => c.Payload("MyApp"))
            .Windows(w => w.WithUpgradeCode("0b6f9a8e-3c1d-4e57-9a43-6d2f1c8b7e10"));
        var result = new InstallerPlan(plan.Context); result.App(app.Feature(name, files, installedByDefault: false));
        return result;
    }
    static string Error(InstallerPlan plan) => Assert.Throws<InstallerValidationException>(() => InstallerHost.Build(plan, Nfpm)).Message;

    [Fact] public void A_feature_is_declared_once_for_both_platforms()
    {
        var plan = PlanWithFeature("Extra files", f => f.Payload("MyApp", "extra"));
        var outputs = InstallerHost.Build(plan, new Wix(), Nfpm).Select(Path.GetFileName);
        Assert.Equal(new[] { "MyApp.msi", "my-app.MyApp.nfpm.Deb", "my-app.MyApp.nfpm.Rpm", "my-app-extra-files..nfpm.Deb", "my-app-extra-files..nfpm.Rpm" }, outputs);
        var feature = Assert.Single(plan.Msis.Single().Features);
        Assert.Equal("Extra files", feature.Name); Assert.False(feature.InstalledByDefault);
        Assert.Equal("Extra files", plan.Msis.Single().Payloads[1].Feature);
    }
    [Fact] public void Two_linux_packages_cannot_have_the_same_file() => Assert.Contains("IK407", Error(PlanWithFeature("Extra", f => f.Payload("MyApp"))));
    [Fact] public void The_main_executable_cannot_be_in_a_linux_feature_package() =>
        Assert.Contains("IK244", Error(PlanWithFeature("Extra", f => f.Payload("MyApp", "extra"), "extra/MyApp")));
    [Fact] public void A_feature_name_must_give_a_package_name() => Assert.Contains("IK405", Error(PlanWithFeature("文档", f => f.Payload("MyApp", "extra"))));
    [Fact] public void A_feature_without_files_is_an_error_on_linux() => Assert.Contains("IK243", Error(PlanWithFeature("Extra", _ => { })));
    [Fact] public void A_format_without_an_engine_is_an_error()
    {
        var plan = Plan(); plan.Linux(LinuxPackageBuilder.Create("Other").WithFormats(LinuxFormat.Flatpak));
        Assert.Contains("IK401", Assert.Throws<InstallerValidationException>(() => InstallerHost.Build(plan, new Wix(), Nfpm)).Message);
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace InstallKit.PkgBuild.Tests;

public class PkgBuildEngineTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("installkit test ").FullName;
    readonly string _payload, _extra;

    public PkgBuildEngineTests()
    {
        _payload = Directory.CreateDirectory(Path.Combine(_root, "payload")).FullName;
        _extra = Directory.CreateDirectory(Path.Combine(_root, "extra")).FullName;
        File.WriteAllBytes(Path.Combine(_payload, "MyApp"), [0xCF, 0xFA, 0xED, 0xFE, 0, 0, 0, 0]);
        File.WriteAllText(Path.Combine(_payload, "MyApp.dll"), "MZ some text");
        File.WriteAllText(Path.Combine(_extra, "a.txt"), "extra");
    }

    public void Dispose() => Directory.Delete(_root, true);

    string Icon(int size, string name = "icon.png")
    {
        var png = new byte[24];
        new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }.CopyTo(png, 0);
        (png[18], png[19]) = (png[22], png[23]) = ((byte)(size / 256), (byte)(size % 256));
        File.WriteAllBytes(Path.Combine(_root, name), png);
        return Path.Combine(_root, name);
    }

    InstallerContext Context(string version = "1.2.3", params string[] runtimes) => InstallerContext.FromEnvironment(["--version", version, "--builds-msi", "false",
        "--output", Path.Combine(_root, "out"), "--intermediate", Path.Combine(_root, "obj"),
        .. (runtimes.Length == 0 ? ["osx-arm64", "osx-x64"] : runtimes).SelectMany(r => new[] { "--payload", $"MyApp@{r}={_payload}" })]);

    static MacPackageBuilder Package(Action<MacPackageBuilder>? configure = null)
    {
        var package = MacPackageBuilder.Create("My App").WithAppId("com.contoso.MyApp").WithMainExecutable("MyApp").Content(c => c.Payload("MyApp"));
        configure?.Invoke(package);
        return package;
    }

    sealed class StandIn : IMacEngine
    {
        public string Name => "stand-in";
        public string BuildPackage(MacPackageDefinition package, MacArchitecture architecture, InstallerContext context)
        {
            var path = Path.Combine(context.OutputDirectory, MacFiles.FileName(package, architecture, context));
            File.WriteAllText(path, "");
            return path;
        }
    }

    IEnumerable<string?> Build(Action<MacPackageBuilder>? configure = null, InstallerContext? context = null)
    {
        var plan = new InstallerPlan(context ?? Context());
        plan.Mac(Package(configure));
        return InstallerHost.Build(plan, new StandIn()).Select(Path.GetFileName);
    }

    string ErrorOf(Action<MacPackageBuilder> configure) => Assert.Throws<InstallerValidationException>(() => Build(configure)).Message;

    /// <summary>The value after a key, as XML.</summary>
    static XElement Value(string plist, string key) =>
        (XElement)XDocument.Parse(plist).Descendants("key").Single(k => k.Value == key).NextNode!;

    [Fact]
    public void One_installer_per_published_architecture()
    {
        Assert.Equal(["my-app-1.2.3-arm64.pkg", "my-app-1.2.3-x64.pkg"], Build());
        Assert.Equal(["my-app-1.2.3-rc1-arm64.pkg"], Build(context: Context("1.2.3-rc1", "osx-arm64")));
    }

    [Fact]
    public void Info_plist_describes_the_app()
    {
        var plist = MacFiles.InfoPlist(Package(p => p.WithIconFile("icon.png").WithInfoPlistValue("NSCameraUsageDescription", "Scan <codes> & more")
            .WithFileAssociations([new FileAssociation(".foo", "Foo & Bar")]).WithUrlProtocols([new UrlProtocol("myapp", "My link")])).Build(), Context("1.2.3-rc1"));

        Assert.Equal("com.contoso.MyApp", Value(plist, "CFBundleIdentifier").Value);
        Assert.Equal("MyApp", Value(plist, "CFBundleExecutable").Value);
        Assert.Equal("1.2.3", Value(plist, "CFBundleVersion").Value); // Apple allows only numbers
        Assert.Equal("12.0", Value(plist, "LSMinimumSystemVersion").Value);
        Assert.Equal("AppIcon", Value(plist, "CFBundleIconFile").Value);
        Assert.Equal("Scan <codes> & more", Value(plist, "NSCameraUsageDescription").Value);
        Assert.Equal("foo", Value(plist, "CFBundleTypeExtensions").Value.Trim());
        Assert.Equal("Foo & Bar", Value(plist, "CFBundleTypeName").Value);
        Assert.Equal("myapp", Value(plist, "CFBundleURLSchemes").Value.Trim());
    }

    [Fact]
    public void Only_features_that_are_off_by_default_are_checkboxes()
    {
        var package = Package(p => p.Feature("Guide", null, f => f.Directory(_extra, "guide"))
            .Feature("Sample files", "Try <these>", f => f.Directory(_extra, "samples"), installedByDefault: false)).Build();

        Assert.Equal(["MyApp", "MyApp.dll", "guide/a.txt"], MacFiles.Payload(package.AppPayloads, MacArchitecture.Arm64, Context()).Keys);
        Assert.Equal(["samples/a.txt"], MacFiles.Payload(package.PayloadsOf(package.SeparateFeatures.Single()), MacArchitecture.Arm64, Context()).Keys);

        var xml = XDocument.Parse(MacFiles.Distribution(package, MacArchitecture.X64, Context())).Root!;
        Assert.Equal("always", xml.Element("options")!.Attribute("customize")!.Value);
        Assert.Equal("x86_64", xml.Element("options")!.Attribute("hostArchitectures")!.Value);
        Assert.Equal(["app", "com.contoso.MyApp.feature.Sample-files"], xml.Elements("choice").Select(c => c.Attribute("id")!.Value));
        Assert.Equal("Try <these>", xml.Elements("choice").Last().Attribute("description")!.Value);
        Assert.Equal(["app.pkg", "feature-Sample_files.pkg"], xml.Elements("pkg-ref").Select(p => p.Value));
    }

    [Fact]
    public void Without_checkboxes_the_page_is_skipped() =>
        Assert.Contains("customize=\"never\"", MacFiles.Distribution(Package().Build(), MacArchitecture.Arm64, Context()));

    [Fact]
    public void A_png_becomes_an_icns()
    {
        var icns = MacFiles.Icns(Icon(256));

        Assert.Equal("icns"u8.ToArray(), icns[..4]);
        Assert.Equal([0, 0, 0, 40], icns[4..8]);
        Assert.Equal("ic08"u8.ToArray(), icns[8..12]);
        Assert.Equal([0, 0, 0, 32], icns[12..16]);
        Assert.Equal(File.ReadAllBytes(Icon(256)), icns[16..]);
    }

    [Fact]
    public void Programs_are_recognized()
    {
        string With(string name, params byte[] bytes) { File.WriteAllBytes(Path.Combine(_root, name), bytes); return Path.Combine(_root, name); }

        Assert.True(MacFiles.IsProgram(Path.Combine(_payload, "MyApp")));
        Assert.True(MacFiles.IsProgram(With("universal", 0xCA, 0xFE, 0xBA, 0xBE, 0, 0, 0, 2)));
        Assert.True(MacFiles.IsProgram(With("script", "#!/bin/sh"u8.ToArray())));
        Assert.False(MacFiles.IsProgram(With("a.class", 0xCA, 0xFE, 0xBA, 0xBE, 0, 0, 0, 61)));
        Assert.False(MacFiles.IsProgram(With("lib.dylib", 0xCF, 0xFA, 0xED, 0xFE, 0, 0, 0, 0)));
        Assert.False(MacFiles.IsProgram(With("empty")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("MyApp")]
    [InlineData("com.contoso.My App")]
    [InlineData("com.contoso.MyApp\n")]
    public void A_missing_or_wrong_app_id_is_an_error(string? id) => Assert.Contains("IK430", ErrorOf(p => p.WithAppId(id)));

    [Fact]
    public void The_main_executable_is_checked()
    {
        Assert.Contains("IK432", ErrorOf(p => p.WithMainExecutable((string?)null)));
        Assert.Contains("IK432", ErrorOf(p => p.WithMainExecutable("tools/MyApp")));
        Assert.Contains("IK404", ErrorOf(p => p.WithMainExecutable("myapp")));
        File.WriteAllText(Path.Combine(_extra, "Other"), "");
        Assert.Contains("IK244", ErrorOf(p => p.Feature("Extra", null, f => f.Directory(_extra), installedByDefault: false).WithMainExecutable("Other")));
    }

    [Fact]
    public void Other_settings_are_checked()
    {
        Assert.Contains("IK403", ErrorOf(p => p.WithIconFile(Icon(200))));
        Assert.Contains("IK403", ErrorOf(p => p.WithIconFile(Path.Combine(_payload, "MyApp.dll"))));
        Assert.Contains("IK433", ErrorOf(p => p.WithMinimumSystemVersion("Sonoma")));
        Assert.Contains("IK434", ErrorOf(p => p.WithEntitlementsFile("missing.entitlements")));
        Assert.Contains("IK111", ErrorOf(p => p.Content(c => c.Payload("Other"))));
        Build(p => p.WithIconFile(Icon(1024)).WithMinimumSystemVersion("14.0"));
    }

    [Theory]
    [InlineData("app", null, null, false)]
    [InlineData(null, "installer", null, false)]
    [InlineData(null, null, "profile", false)]
    [InlineData(null, null, null, true)]
    [InlineData("app", "installer", null, true)]
    [InlineData("app", "installer", "profile", true)]
    public void Signing_needs_both_certificates(string? app, string? installer, string? notary, bool valid)
    {
        Environment.SetEnvironmentVariable(PkgBuildEngine.AppIdentityVariable, app);
        Environment.SetEnvironmentVariable(PkgBuildEngine.InstallerIdentityVariable, installer);
        Environment.SetEnvironmentVariable(PkgBuildEngine.NotaryProfileVariable, notary);
        try
        {
            if (valid)
                Assert.Equal((app, installer, notary), PkgBuildEngine.SigningSettings());
            else
                Assert.Contains("IK435", Assert.Throws<InstallerValidationException>(() => PkgBuildEngine.SigningSettings()).Message);
        }
        finally
        {
            foreach (var variable in new[] { PkgBuildEngine.AppIdentityVariable, PkgBuildEngine.InstallerIdentityVariable, PkgBuildEngine.NotaryProfileVariable })
                Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [Fact]
    public void The_notary_answer_is_read()
    {
        const string answer = """Submitting... {"id":"2efe2717","message":"Processing complete","status": "Invalid"}""";

        Assert.Equal("Invalid", PkgBuildEngine.NotaryValue(answer, "status"));
        Assert.Equal("2efe2717", PkgBuildEngine.NotaryValue(answer, "id"));
        Assert.Null(PkgBuildEngine.NotaryValue("Error: no profile", "status"));
    }
}

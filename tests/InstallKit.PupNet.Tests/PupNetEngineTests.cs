using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace InstallKit.PupNet.Tests;

public class PupNetEngineTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("installkit test ").FullName; // with spaces, which PupNet can't handle
    readonly string _payload;

    public PupNetEngineTests()
    {
        _payload = Path.Combine(_root, "payload");
        Directory.CreateDirectory(Path.Combine(_payload, "data"));
        Directory.CreateDirectory(Path.Combine(_payload, "tools"));
        foreach (var program in new[] { "MyApp", "tools/helper", "libcoreclr.so" })
            File.WriteAllBytes(Path.Combine(_payload, program), [0x7F, (byte)'E', (byte)'L', (byte)'F', 0]);
        File.WriteAllText(Path.Combine(_payload, "data", "it's a [1].txt"), "quotes");
        Icon("icon.png", 256);
    }

    public void Dispose() => Directory.Delete(_root, true);

    string Icon(string name, int size)
    {
        var png = new byte[24];
        new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }.CopyTo(png, 0);
        (png[18], png[19]) = (png[22], png[23]) = ((byte)(size / 256), (byte)(size % 256));
        File.WriteAllBytes(Path.Combine(_root, name), png);
        return Path.Combine(_root, name);
    }

    InstallerContext Context(string version = "1.2.3") => InstallerContext.FromEnvironment(["--version", version, "--builds-msi", "false",
        "--output", Path.Combine(_root, "out"), "--intermediate", Path.Combine(_root, "obj"), "--payload", "MyApp@linux-x64=" + _payload]);

    LinuxPackageBuilder Package(Action<LinuxPackageBuilder>? configure = null)
    {
        var package = LinuxPackageBuilder.Create("My App").WithMaintainer("Contoso Ltd <support@contoso.com>").WithMainExecutable("MyApp")
            .WithIconFile(Path.Combine(_root, "icon.png")).WithAppId("com.contoso.MyApp").Content(c => c.Payload("MyApp"));
        configure?.Invoke(package);
        return package;
    }

    /// <summary>The files written for PupNet, by name.</summary>
    Dictionary<string, string> Write(Action<LinuxPackageBuilder>? configure = null, string version = "1.2.3")
    {
        var directory = Directory.CreateDirectory(Path.Combine(_root, "work")).FullName;
        PupNetConfig.Write(Package(configure).Build(), LinuxFormat.Flatpak, Context(version), directory, null);
        return Directory.GetFiles(directory).ToDictionary(f => Path.GetFileName(f), File.ReadAllText);
    }

    /// <summary>Validates and builds with a stand-in for the tools, and returns the outputs.</summary>
    IReadOnlyList<string> Build(Action<LinuxPackageBuilder>? configure = null, ILinuxEngine? engine = null)
    {
        var plan = new InstallerPlan(Context());
        plan.Linux(Package(configure));
        return InstallerHost.Build(plan, engine ?? new StandIn());
    }

    sealed class StandIn : ILinuxEngine
    {
        public string Name => "stand-in";
        public IReadOnlyCollection<LinuxFormat> Formats => new PupNetEngine().Formats;
        public string BuildPackage(LinuxPackageDefinition package, LinuxFormat format, InstallerContext context)
        {
            var path = Path.Combine(context.OutputDirectory, PupNetConfig.FileName(package, format, context));
            File.WriteAllText(path, "");
            return path;
        }
    }

    string ErrorOf(Action<LinuxPackageBuilder> configure) => Assert.Throws<InstallerValidationException>(() => Build(configure)).Message;

    [Fact]
    public void The_config_describes_the_app()
    {
        var config = Write(p => p.WithDescription("Line one\nline two").WithFlatpakPermission("--share=network"), "1.2.3-rc.1+sha")["app.pupnet.conf"];

        Assert.Contains("AppBaseName = MyApp\n", config);
        Assert.Contains("AppId = com.contoso.MyApp\n", config);
        Assert.Contains("AppVersionRelease = 1.2.3-rc.1\n", config);
        Assert.Contains("AppShortSummary = Line one line two\n", config);
        Assert.Contains("PublisherName = Contoso Ltd\nPublisherEmail = support@contoso.com\n", config);
        Assert.Contains("IconFiles = icon.256.png\n", config);
        Assert.Contains("FlatpakPlatformVersion = 26.08\n", config);
        Assert.Contains("--socket=x11\n--share=ipc\n--device=dri\n--share=network\n", config);
    }

    [Fact]
    public void The_menu_entry_starts_the_app_and_has_its_file_types()
    {
        var files = Write(p => p.WithCategory("Utility").WithFileAssociations([new FileAssociation(".foo", "Foo & Bar")]));

        Assert.Equal("[Desktop Entry]\nType=Application\nName=My App\nExec=${INSTALL_EXEC} %f\nIcon=com.contoso.MyApp\nTerminal=false\n" +
            "StartupWMClass=MyApp\nCategories=Utility;\nMimeType=application/x-my-app-foo;\n", files["app.desktop"]);
        Assert.Contains("<comment>Foo &amp; Bar</comment>", files["mime.xml"]);
        Assert.Contains("mime.xml \"$BUILD_SHARE/mime/packages/com.contoso.MyApp.xml\"", files["copy-files.sh"]);
    }

    [Fact]
    public void An_AppImage_needs_no_app_id_icon_or_category()
    {
        var files = Write(p => p.WithAppId((string?)null).WithIconFile((string?)null));

        Assert.Contains("AppId = local.installkit.my-app\n", files["app.pupnet.conf"]);
        Assert.Contains("Icon=local.installkit.my-app\n", files["app.desktop"]); // PupNet adds its own icon under the ID
        Assert.Contains("Categories=Utility;\n", files["app.desktop"]);
    }

    [Fact]
    public void A_Flatpak_is_built_once_the_app_has_an_id()
    {
        Assert.Equal(["my-app-1.2.3-x86_64.AppImage", "my-app-1.2.3-x86_64.flatpak"], Build().Select(Path.GetFileName));
        Assert.Equal(["my-app-1.2.3-x86_64.AppImage"], Build(p => p.WithAppId((string?)null)).Select(Path.GetFileName));
        Assert.Contains("IK410", ErrorOf(p => p.WithAppId((string?)null).WithFormats(LinuxFormat.Flatpak)));
    }

    [Theory]
    [InlineData("contoso.MyApp")]
    [InlineData("com.con-toso.MyApp")]
    [InlineData("com.con_toso.MyApp")] // fine for Flatpak, but not for PupNet
    [InlineData("com.contoso.1App")]
    [InlineData("com.contoso.My App")]
    [InlineData("com.contoso.MyApp\n")]
    public void A_wrong_app_id_is_an_error(string id) => Assert.Contains("IK410", ErrorOf(p => p.WithAppId(id)));

    [Theory]
    [InlineData("share=network")]
    [InlineData("--share=network --socket=pulseaudio")]
    public void A_wrong_permission_is_an_error(string permission) => Assert.Contains("IK413", ErrorOf(p => p.WithFlatpakPermission(permission)));

    [Fact]
    public void An_icon_of_another_size_is_an_error() => Assert.Contains("IK403", ErrorOf(p => p.WithIconFile(Icon("odd.png", 200))));

    [Fact]
    public void No_main_executable_is_an_error() => Assert.Contains("IK411", ErrorOf(p => p.WithMainExecutable((string?)null)));

    [Fact]
    public void An_app_without_the_runtime_is_an_error()
    {
        var config = Path.Combine(_payload, "MyApp.runtimeconfig.json");
        File.WriteAllText(config, """{ "runtimeOptions": { "includedFrameworks": [ { "name": "Microsoft.NETCore.App" } ] } }""");
        Build();

        File.WriteAllText(config, """{ "runtimeOptions": { "framework": { "name": "Microsoft.NETCore.App" } } }""");
        File.Delete(Path.Combine(_payload, "libcoreclr.so"));
        Assert.Contains("IK412", ErrorOf(_ => { }));
    }

    Action<LinuxPackageBuilder> Extra(string? folder)
    {
        var extra = Directory.CreateDirectory(Path.Combine(_root, "extra")).FullName;
        File.WriteAllText(Path.Combine(extra, "a.sh"), "#!/bin/sh");
        return p => p.Feature("Extra files", null, f => f.Directory(extra, folder), installedByDefault: false);
    }

    [Fact]
    public void A_feature_that_is_off_by_default_gets_its_own_Flatpak_but_no_AppImage() =>
        Assert.Equal(["my-app-1.2.3-x86_64.AppImage", "my-app-1.2.3-x86_64.flatpak", "my-app-extra-files-1.2.3-x86_64.flatpak"],
            Build(Extra("more/extra")).Select(Path.GetFileName));

    [Fact]
    public void The_app_and_the_extension_of_a_feature_fit_together()
    {
        var context = Context("1.2.3-rc1");
        var parts = Package(p => { Extra("more/extra")(p); p.WithCommand("extra", "more/extra/a.sh"); }).Build().Split(context);
        string Read(LinuxPackageDefinition part, Action<string> write, string file)
        {
            var directory = Directory.CreateDirectory(Path.Combine(_root, part.ResolvedPackageName)).FullName;
            write(directory);
            return File.ReadAllText(Path.Combine(directory, file));
        }

        var config = Read(parts[0], d => PupNetConfig.Write(parts[0], LinuxFormat.Flatpak, context, d, null), "app.pupnet.conf");
        Assert.Contains("--extension=com.contoso.MyApp.ExtraFiles=directory=bin/_app/more/extra\n", config);
        Assert.Contains("--extension=com.contoso.MyApp.ExtraFiles=version=1.2.3-rc1\n", config);
        var script = File.ReadAllText(Path.Combine(_root, "my-app", "copy-files.sh"));
        Assert.Contains("mkdir -p \"$app\"/'more/extra'\n", script);
        Assert.Contains("ln -s '_app/more/extra/a.sh' \"$bin\"/'extra'\n", script);
        Assert.DoesNotContain("install -m 755 '" + Path.Combine(_root, "extra"), script);

        Read(parts[0], d => PupNetConfig.Write(parts[0], LinuxFormat.AppImage, context, d, null), "app.pupnet.conf");
        Assert.DoesNotContain("extra", File.ReadAllText(Path.Combine(_root, "my-app", "copy-files.sh")));

        Assert.Contains("name=com.contoso.MyApp.ExtraFiles\n\n[ExtensionOf]\nref=app/com.contoso.MyApp/x86_64/master\n",
            Read(parts[1], d => PupNetConfig.WriteExtension(parts[1], context, d), "metadata"));
    }

    [Theory]
    [InlineData(null)] // in the install folder itself
    [InlineData("data")] // the app has files there
    public void The_extension_of_a_feature_needs_its_own_folder(string? folder) => Assert.Contains("IK414", ErrorOf(Extra(folder)));

    [Fact]
    public void An_app_with_extensions_has_no_dash_in_its_id() =>
        Assert.Contains("IK410", ErrorOf(p => { Extra("extra")(p); p.WithAppId("com.contoso.My-App"); }));

    /// <summary>Runs the engine with a small script in place of PupNet that only calls the copy script, as PupNet does.</summary>
    [Fact]
    public void The_files_are_put_in_place()
    {
        if (!OperatingSystem.IsLinux())
            return; // the engine reports IK007

        var pupnet = Path.Combine(_root, "pupnet");
        var tree = Path.Combine(_root, "tree");
        File.WriteAllText(pupnet, $"""
            #!/bin/sh
            set -e
            work=$(dirname "$1")
            case "$work" in *" "*) echo "a space in $work"; exit 1;; esac
            export BUILD_APP_BIN='{tree}/usr/bin' BUILD_SHARE='{tree}/usr/share'
            mkdir -p "$BUILD_APP_BIN" "$BUILD_SHARE" "$work/out"
            "$work/copy-files.sh"
            echo done > "$work/out/$7"

            """.Replace("\r\n", "\n"));
        File.SetUnixFileMode(pupnet, (UnixFileMode)0b111_101_101);

        Environment.SetEnvironmentVariable(PupNetEngine.PathVariable, pupnet);
        try
        {
            var output = Build(p => p.WithFormats(LinuxFormat.AppImage).WithMainExecutable("tools/helper").WithCommand("tool", "MyApp"), new PupNetEngine()).Single();
            Assert.Equal("done\n", File.ReadAllText(output));
        }
        finally
        {
            Environment.SetEnvironmentVariable(PupNetEngine.PathVariable, null);
        }

        const UnixFileMode executable = (UnixFileMode)0b111_101_101, regular = (UnixFileMode)0b110_100_100;
        string In(string path) => Path.Combine(tree, "usr", path);
        Assert.Equal(executable, File.GetUnixFileMode(In("bin/_app/MyApp")));
        Assert.Equal(regular, File.GetUnixFileMode(In("bin/_app/libcoreclr.so")));
        Assert.Equal("quotes", File.ReadAllText(In("bin/_app/data/it's a [1].txt")));
        Assert.Equal("_app/tools/helper", new FileInfo(In("bin/helper")).LinkTarget);
        Assert.Equal("_app/MyApp", new FileInfo(In("bin/tool")).LinkTarget);
    }
}

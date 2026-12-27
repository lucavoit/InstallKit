using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Xunit;

namespace InstallKit.Nfpm.Tests;

public class NfpmEngineTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory().FullName;
    readonly string _payload;

    public NfpmEngineTests()
    {
        _payload = Path.Combine(_root, "payload dir");
        Directory.CreateDirectory(Path.Combine(_payload, "data"));
        File.WriteAllBytes(Path.Combine(_payload, "MyApp"), [0x7F, (byte)'E', (byte)'L', (byte)'F', 0]);
        File.WriteAllBytes(Path.Combine(_payload, "helper"), [0x7F, (byte)'E', (byte)'L', (byte)'F', 0]);
        File.WriteAllBytes(Path.Combine(_payload, "libcoreclr.so"), [0x7F, (byte)'E', (byte)'L', (byte)'F', 0]);
        File.WriteAllText(Path.Combine(_payload, "data", "a [1] {x}.txt"), "glob characters");
        File.WriteAllText(Path.Combine(_payload, "MyApp.runtimeconfig.json"),
            """{ "runtimeOptions": { "frameworks": [ { "name": "Microsoft.NETCore.App", "version": "10.0.1" } ] } }""");
        File.WriteAllBytes(Path.Combine(_root, "icon.png"), [0x89, (byte)'P', (byte)'N', (byte)'G']);
    }

    public void Dispose() => Directory.Delete(_root, true);

    IReadOnlyList<string> Build(string version, Action<LinuxPackageBuilder>? configure = null)
    {
        var context = InstallerContext.FromEnvironment(["--version", version, "--builds-msi", "false", "--output", Path.Combine(_root, "out"),
            "--intermediate", Path.Combine(_root, "obj"), "--payload", "MyApp@linux-x64=" + _payload]);
        var plan = new InstallerPlan(context);
        var package = LinuxPackageBuilder.Create("My App").WithMaintainer("Contoso <support@contoso.com>").WithMainExecutable("MyApp").Content(c => c.Payload("MyApp"));
        configure?.Invoke(package);
        plan.Linux(package);
        return InstallerHost.Build(plan, new NfpmEngine());
    }

    string BuildDeb(string version = "1.2.3", Action<LinuxPackageBuilder>? configure = null) =>
        Build(version, p => { p.WithFormats(LinuxFormat.Deb); configure?.Invoke(p); }).Single();

    /// <summary>The entries of one archive inside a .deb (an ar file with control.tar.gz and data.tar.gz).</summary>
    static Dictionary<string, (UnixFileMode Mode, TarEntryType Type, string Link, string Text)> Read(string deb, string member)
    {
        var bytes = File.ReadAllBytes(deb);
        for (var at = 8; at < bytes.Length;)
        {
            var name = Encoding.ASCII.GetString(bytes, at, 16).Trim().TrimEnd('/');
            var size = int.Parse(Encoding.ASCII.GetString(bytes, at + 48, 10).Trim());
            if (name == member)
            {
                var entries = new Dictionary<string, (UnixFileMode, TarEntryType, string, string)>();
                using var tar = new TarReader(new GZipStream(new MemoryStream(bytes, at + 60, size), CompressionMode.Decompress));
                while (tar.GetNextEntry(copyData: true) is { } entry)
                    entries["/" + entry.Name.TrimStart('.', '/').TrimEnd('/')] = (entry.Mode, entry.EntryType, entry.LinkName,
                        entry.DataStream is null ? "" : new StreamReader(entry.DataStream).ReadToEnd());
                return entries;
            }
            at += 60 + size + size % 2;
        }
        throw new InvalidOperationException($"{member} is not in {deb}");
    }

    static string Control(string deb) => Read(deb, "control.tar.gz")["/control"].Text;

    [Fact]
    public void Both_formats_are_built_by_default()
    {
        var names = Build("1.2.3").Select(Path.GetFileName);
        Assert.Equal(["my-app_1.2.3_amd64.deb", "my-app-1.2.3-1.x86_64.rpm"], names);
    }

    [Fact]
    public void Programs_are_executable_whatever_the_build_machine_is()
    {
        var files = Read(BuildDeb(), "data.tar.gz");
        const UnixFileMode executable = (UnixFileMode)0b111_101_101, regular = (UnixFileMode)0b110_100_100;

        Assert.Equal(executable, files["/usr/lib/my-app/MyApp"].Mode);
        Assert.Equal(executable, files["/usr/lib/my-app/helper"].Mode);
        Assert.Equal(regular, files["/usr/lib/my-app/libcoreclr.so"].Mode);
        Assert.Equal(regular, files["/usr/lib/my-app/data/a [1] {x}.txt"].Mode);
    }

    [Fact]
    public void The_command_and_menu_entry_start_the_app()
    {
        var files = Read(BuildDeb(configure: p => p.WithCategory("Utility").WithIconFile(Path.Combine(_root, "icon.png"))), "data.tar.gz");

        Assert.Equal(TarEntryType.SymbolicLink, files["/usr/bin/my-app"].Type);
        Assert.Equal("../lib/my-app/MyApp", files["/usr/bin/my-app"].Link);
        Assert.Contains("/usr/share/pixmaps/my-app.png", files.Keys);
        Assert.Equal("[Desktop Entry]\nType=Application\nName=My App\nExec=my-app\nIcon=my-app\nTerminal=false\nStartupWMClass=MyApp\nCategories=Utility;\n",
            files["/usr/share/applications/my-app.desktop"].Text);
    }

    [Fact]
    public void Associations_and_schemes_are_registered()
    {
        var files = Read(BuildDeb(configure: p => p
            .WithFileAssociations([new FileAssociation(".foo", "Foo & Bar")])
            .WithUrlProtocols([new UrlProtocol("myapp", "My App link")])), "data.tar.gz");

        Assert.Contains("MimeType=application/x-my-app-foo;x-scheme-handler/myapp;\n", files["/usr/share/applications/my-app.desktop"].Text);
        Assert.Contains("Exec=my-app %u\n", files["/usr/share/applications/my-app.desktop"].Text);
        Assert.Contains("<comment>Foo &amp; Bar</comment>", files["/usr/share/mime/packages/my-app.xml"].Text);
    }

    [Theory]
    [InlineData("1.2.3", "Version: 1.2.3-1\n")]
    [InlineData("1.2.3-rc.1+sha", "Version: 1.2.3~rc.1-1\n")]
    [InlineData("2026.12.70000", "Version: 2026.12.70000-1\n")]
    [InlineData("1.2.3.4", "Version: 1.2.3.4-1\n")]
    public void A_prerelease_sorts_before_its_release(string version, string expected) => Assert.Contains(expected, Control(BuildDeb(version)));

    [Fact]
    public void Texts_are_taken_literally()
    {
        var control = Control(BuildDeb(configure: p => p.WithDescription("Costs $5, \"really\" \\ ${HOME}: é")));
        Assert.Contains("Description: Costs $5, \"really\" \\ ${HOME}: é\n", control);
    }

    [Fact]
    public void Dependencies_follow_from_the_files()
    {
        Assert.DoesNotContain("libx11-6", Control(BuildDeb()));
        Assert.DoesNotContain("dotnet-runtime", Control(BuildDeb()));

        File.WriteAllText(Path.Combine(_payload, "libSkiaSharp.so"), "");
        File.Delete(Path.Combine(_payload, "libcoreclr.so"));
        var control = Control(BuildDeb(configure: p => p.WithDependency(LinuxFormat.Deb, "libsecret-1-0").WithDependency(LinuxFormat.Rpm, "libsecret")));

        Assert.Contains("libx11-6", control);
        Assert.Contains("dotnet-runtime-10.0", control);
        Assert.Contains("libsecret-1-0", control);
        Assert.DoesNotContain("libsecret,", control);
    }

    [Fact]
    public void Default_features_are_in_the_main_package_and_the_others_get_their_own()
    {
        string Folder(string name, byte[] content)
        {
            var path = Path.Combine(_root, name);
            Directory.CreateDirectory(path);
            File.WriteAllBytes(Path.Combine(path, name + ".file"), content);
            return path;
        }
        var debs = Build("1.2.3-rc1", p => p.WithFormats(LinuxFormat.Deb)
            .Feature("Guide", null, f => f.Directory(Folder("guide", [1]), "guide"))
            .Feature("Sample files", "Things to try", f => f.Directory(Folder("samples", [1]), "samples"), installedByDefault: false)
            .WithCommand("my-helper", "helper").WithCommand("my-worker", "worker/worker.file")
            .Feature("Worker", null, f => f.Directory(Folder("worker", [0x7F, (byte)'E', (byte)'L', (byte)'F']), "worker"), installedByDefault: false));

        Assert.Equal(["my-app_1.2.3-rc1_amd64.deb", "my-app-sample-files_1.2.3-rc1_amd64.deb", "my-app-worker_1.2.3-rc1_amd64.deb"], debs.Select(Path.GetFileName));

        var main = Read(debs[0], "data.tar.gz").Keys;
        Assert.Contains("/usr/lib/my-app/guide/guide.file", main);
        Assert.DoesNotContain("/usr/lib/my-app/samples/samples.file", main);
        Assert.Equal("../lib/my-app/helper", Read(debs[0], "data.tar.gz")["/usr/bin/my-helper"].Link);
        Assert.DoesNotContain("/usr/bin/my-worker", main);
        Assert.Equal("../lib/my-app/worker/worker.file", Read(debs[2], "data.tar.gz")["/usr/bin/my-worker"].Link);
        Assert.Contains("Suggests: my-app-sample-files, my-app-worker\n", Control(debs[0]));

        Assert.Equal(["/usr/lib/my-app/samples/samples.file"], Read(debs[1], "data.tar.gz").Where(f => f.Value.Type == TarEntryType.RegularFile).Select(f => f.Key));
        Assert.Contains("Depends: my-app (= 1.2.3~rc1-1)\n", Control(debs[1])); // nothing to run, so no libraries
        Assert.Contains("Description: Things to try\n", Control(debs[1]));
        Assert.Contains("Depends: my-app (= 1.2.3~rc1-1), ca-certificates, libc6", Control(debs[2]));
    }

    [Theory]
    [InlineData("my-app", "helper", "IK408")] // the command of the main executable
    [InlineData("../evil", "helper", "IK408")]
    [InlineData("tool", "Helper", "IK409")]
    public void A_wrong_command_is_an_error(string name, string executable, string code) =>
        Assert.Contains(code, Assert.Throws<InstallerValidationException>(() => BuildDeb(configure: p => p.WithCommand(name, executable))).Message);

    [Fact]
    public void A_command_makes_its_program_executable()
    {
        var files = Read(BuildDeb(configure: p => p.WithCommand("tool", "data/a [1] {x}.txt")), "data.tar.gz");
        Assert.Equal("../lib/my-app/data/a [1] {x}.txt", files["/usr/bin/tool"].Link);
        Assert.Equal((UnixFileMode)0b111_101_101, files["/usr/lib/my-app/data/a [1] {x}.txt"].Mode);
    }

    [Fact]
    public void A_main_executable_that_is_not_in_the_payload_is_an_error()
    {
        var error = Assert.Throws<InstallerValidationException>(() => BuildDeb(configure: p => p.WithMainExecutable("Myapp2")));
        Assert.Contains("IK404", error.Message);
    }
}

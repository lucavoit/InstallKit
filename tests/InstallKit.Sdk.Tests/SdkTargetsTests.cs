using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace InstallKit.Sdk.Tests;

public class SdkTargetsTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_root, true);

    static string SdkDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "InstallKit.Sdk", "Sdk");
            if (File.Exists(Path.Combine(candidate, "Sdk.targets")))
                return candidate;
        }

        throw new InvalidOperationException("src/InstallKit.Sdk/Sdk was not found above the test binaries.");
    }

    /// <summary>
    /// A project that uses the SDK's props and targets. The nested Microsoft.NET.Sdk imports are removed, because the
    /// project itself uses that SDK (the real SDK package is not restored here).
    /// </summary>
    string Project(string folder)
    {
        var copy = Path.Combine(_root, "sdk");
        Directory.CreateDirectory(copy);
        foreach (var name in new[] { "Sdk.props", "Sdk.targets" })
        {
            var text = File.ReadAllText(Path.Combine(SdkDirectory(), name));
            text = Regex.Replace(text, @"^\s*<Import Project=""Sdk\.(props|targets)"" Sdk=""Microsoft\.NET\.Sdk""\s*/>\s*$", "", RegexOptions.Multiline);
            File.WriteAllText(Path.Combine(copy, name), text);
        }

        var dir = Path.Combine(_root, folder);
        Directory.CreateDirectory(dir);
        var project = Path.Combine(dir, "p.csproj");
        File.WriteAllText(project, $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <Import Project="{Path.Combine(copy, "Sdk.props")}" />
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup><InstallerPayload Include="x.csproj" /></ItemGroup>
              <Import Project="{Path.Combine(copy, "Sdk.targets")}" />
            </Project>
            """);
        return project;
    }

    static (int Exit, string Output) Msbuild(string project, params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(project)! };
        foreach (var argument in new[] { "msbuild", project, "-nologo" })
            start.ArgumentList.Add(argument);
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    string Property(string project, string name, params string[] extra)
    {
        var (exit, output) = Msbuild(project, [.. extra, $"-getProperty:{name}"]);
        Assert.True(exit == 0, output);
        return output.Trim();
    }

    [Fact]
    public void Building_the_installer_on_every_build_is_opt_in()
    {
        var project = Project("a");

        Assert.Equal("false", Property(project, "InstallKitBuildOnBuild"));
        Assert.Equal("true", Property(project, "InstallKitBuildOnBuild", "-p:InstallKitBuildOnBuild=true"));
    }

    [Fact]
    public void The_wix_version_is_read_from_a_manifest_with_comments_and_trailing_commas()
    {
        var project = Project("repo/proj");
        Directory.CreateDirectory(Path.Combine(_root, "repo", ".config"));
        File.WriteAllText(Path.Combine(_root, "repo", ".config", "dotnet-tools.json"), """
            {
              // pinned tools
              "version": 1,
              "tools": {
                "other": { "version": "1.0.0", "commands": ["x"] },
                "wix": {
                  "commands": ["wix"],
                  "version": "6.0.2",
                },
              },
            }
            """);

        Assert.Equal("6.0.2", Property(project, "InstallKitWixVersion", "-t:InstallKitResolveWix"));
        Assert.Equal("6", Property(project, "_InstallKitWixMajor", "-t:InstallKitResolveWix"));
    }

    [Fact]
    public void A_manifest_outside_the_default_place_can_be_named()
    {
        var project = Project("custom");
        File.WriteAllText(Path.Combine(_root, "tools.json"), """{ "tools": { "wix": { "version": "7.0.1" } } }""");

        Assert.Equal("7.0.1", Property(project, "InstallKitWixVersion", "-t:InstallKitResolveWix", $"-p:InstallKitToolManifest={Path.Combine(_root, "tools.json")}"));
    }

    [Fact]
    public void A_manifest_in_the_root_is_used_with_a_warning()
    {
        var project = Project("rootmanifest/proj");
        File.WriteAllText(Path.Combine(_root, "rootmanifest", "dotnet-tools.json"), """{ "tools": { "wix": { "version": "5.0.2" } } }""");

        var (exit, output) = Msbuild(project, "-t:InstallKitResolveWix", "-getProperty:InstallKitWixVersion");

        Assert.Equal(0, exit);
        Assert.Contains("5.0.2", output);
        Assert.Contains("IK002", output);
    }

    [Theory]
    [InlineData("0.0.70000")]
    [InlineData("256.0.0")]
    [InlineData("20241114.1.2")]
    public void A_version_that_does_not_fit_an_msi_version_fails_early(string version)
    {
        var project = Project("v");

        var (exit, output) = Msbuild(project, "-t:_InstallKitCheckVersion", $"-p:InstallKitVersion={version}");

        Assert.NotEqual(0, exit);
        Assert.Contains("IK311", output);
    }

    [Theory]
    [InlineData("1.2.3")]
    [InlineData("1.2.3-rc1")]
    [InlineData("255.255.65535")]
    [InlineData("1.2")]
    [InlineData("1.2.0.99999")]
    public void Versions_that_fit_pass(string version)
    {
        var project = Project("ok");

        var (exit, output) = Msbuild(project, "-t:_InstallKitCheckVersion", $"-p:InstallKitVersion={version}");

        Assert.True(exit == 0, output);
        Assert.DoesNotContain("IK311", output);
    }

    [Theory]
    [InlineData("WixSharp", true)]
    [InlineData("WixSharp%3BNfpm", true)]
    [InlineData("WixSharpCore%3B Nfpm", true)]
    [InlineData("Nfpm", true)]
    [InlineData("Nfpm%3BPupNet", true)]
    [InlineData("PkgBuild", true)]
    [InlineData("WixSharp%3BWixSharpCore", false)]
    [InlineData("WixSharp%3BNfmp", false)]
    public void Engines_can_be_listed(string engines, bool valid)
    {
        var (exit, output) = Msbuild(Project("engines"), "-t:_InstallKitCheckEngine", $"-p:InstallKitEngine={engines}");

        Assert.True((exit == 0) == valid, output);
    }

    [Fact]
    public void PupNet_is_an_error_on_other_systems_than_linux()
    {
        var (exit, output) = Msbuild(Project("pupnet"), "-t:_InstallKitCheckPupNet", "-p:InstallKitEngine=PupNet");

        Assert.True((exit == 0) == OperatingSystem.IsLinux(), output);
        Assert.Equal(!OperatingSystem.IsLinux(), output.Contains("IK007"));
    }

    [Theory]
    [InlineData("osx-arm64", true)]
    [InlineData("osx-x64%3B osx-arm64", true)]
    [InlineData("osx-arm", false)]
    public void PkgBuild_needs_macos_and_known_runtimes(string runtimes, bool valid)
    {
        var (exit, output) = Msbuild(Project("pkgbuild"), "-t:_InstallKitCheckMac", "-p:InstallKitEngine=PkgBuild", $"-p:InstallKitMacRuntimes={runtimes}");

        Assert.Equal(!OperatingSystem.IsMacOS(), output.Contains("IK008"));
        Assert.Equal(valid && OperatingSystem.IsMacOS(), exit == 0);
        if (OperatingSystem.IsMacOS())
            Assert.Equal(!valid, output.Contains("IK009"));
    }

    [Theory]
    [InlineData("Nfpm", "linux-x64")]
    [InlineData("PkgBuild", "osx-arm64 osx-x64")]
    [InlineData("Nfpm%3BPkgBuild", "linux-x64 osx-arm64 osx-x64")]
    public void A_payload_is_published_for_each_runtime(string engines, string runtimes)
    {
        var project = Project("payloads");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(project)!, "x.csproj"), """
            <Project>
              <Target Name="Restore" />
              <Target Name="Publish"><WriteLinesToFile File="$(PublishDir)rid.txt" Lines="$(RuntimeIdentifier) $(SelfContained) $(Version)" /></Target>
            </Project>
            """);

        var (exit, output) = Msbuild(project, "-t:InstallKitPublishPayloads", $"-p:InstallKitEngine={engines}", "-p:Version=1.2.3-rc1");
        Assert.True(exit == 0, output);

        var manifest = Directory.GetFiles(Path.GetDirectoryName(project)!, "payloads.txt", SearchOption.AllDirectories);
        var entries = File.ReadAllLines(Assert.Single(manifest)).Select(l => l.Split('=')).ToDictionary(p => p[0], p => p[1]);
        Assert.Equal(runtimes.Split(' ').Select(r => "x@" + r), entries.Keys);
        foreach (var entry in entries)
            Assert.Equal(entry.Key.Substring(2) + " true 1.2.3-rc1", File.ReadAllText(Path.Combine(entry.Value.Replace('\\', '/'), "rid.txt")).Trim());
    }

    [Fact]
    public void Linux_packages_are_not_held_to_the_msi_version_limits()
    {
        var (exit, output) = Msbuild(Project("linux"), "-t:_InstallKitCheckVersion", "-p:InstallKitEngine=Nfpm", "-p:InstallKitVersion=0.0.70000");

        Assert.True(exit == 0, output);
    }
}

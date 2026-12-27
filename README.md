# ![InstallKit](https://raw.githubusercontent.com/lucavoit/InstallKit/main/assets/banner.png)

[![NuGet](https://img.shields.io/nuget/vpre/InstallKit.Sdk?label=InstallKit.Sdk)](https://www.nuget.org/packages/InstallKit.Sdk)
[![NuGet downloads](https://img.shields.io/nuget/dt/InstallKit.Sdk)](https://www.nuget.org/packages/InstallKit.Sdk)
[![CI](https://github.com/lucavoit/InstallKit/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/lucavoit/InstallKit/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/github/license/lucavoit/InstallKit)](LICENSE)

Build installers for Windows, Linux and macOS with plain C# and `dotnet build`. You describe your app once, and InstallKit drives the packaging tools that already exist for each system: [WixSharp](https://github.com/oleg-shilo/wixsharp) and the [WiX Toolset](https://wixtoolset.org/), [nFPM](https://nfpm.goreleaser.com/), [PupNet Deploy](https://github.com/kuiperzone/PupNet-Deploy), and Apple's own tools.

| You get | Engine | Builds on |
|---|---|---|
| **Windows:** MSI and setup `.exe` | `WixSharp` (default) or `WixSharpCore` (preview) | Windows |
| **Linux:** `.deb` and `.rpm` | `Nfpm` | Windows or Linux |
| **Linux:** AppImage and Flatpak | `PupNet` | Linux |
| **macOS:** `.pkg` for Apple Silicon and Intel | `PkgBuild` | macOS |

> **Version 2.0** adds Linux and macOS. Feedback and issues are welcome.

## Why InstallKit

- **Installers as code:** describe the app, its features, file types and links in C#, with validation errors that point at the problem before a packaging tool runs.
- **Nothing twice:** name, icon, files, optional features, file associations and links are set once for every system. `.Windows(...)`, `.Linux(...)` and `.Mac(...)` hold only what differs.
- **One command:** `dotnet build` (with `-p:InstallKitBuildOnBuild=true`) publishes your app for each system, then produces the packages.
- **Full Windows installers:** a modern installer UI in your colours, services, registry, prerequisites, setup `.exe` bundles, and C# code that runs during install.
- **Native on Linux:** menu entry, file types, a terminal command, and the libraries .NET needs as dependencies. See [Linux packages](docs/linux.md).
- **Ready for Apple's checks:** signs and notarizes with your own Apple certificates. See [macOS installers](docs/macos.md).
- **CI included:** an [example GitHub Actions release](samples/HelloDesktop.Installer/github-actions.yml) for all three systems, and Azure DevOps templates that build, sign, smoke-test and publish Windows installers.

## Requirements

- **Build machine:** the .NET SDK, on a system from the table above. For an MSI, WiX is restored as a pinned local tool. AppImage and Flatpak need [a few tools](docs/linux.md#appimage-and-flatpak), and a `.pkg` needs Xcode's command line tools.
- **Target machine:** usually nothing beyond the system itself. See [What target machines need](docs/target-machines.md).

## Example

One app for Windows, Linux and macOS:

```csharp
using InstallKit;

return InstallerHost.Run(args, plan =>
    plan.App(AppBuilder.Create("My App")
        .WithPublisher("Contoso", "support@contoso.com")
        .WithAppId("com.contoso.MyApp")            // for macOS and Flatpak
        .WithMainExecutable("MyApp")               // gets a menu entry
        .WithIcon("icon.png")
        .Content(c => c.Payload("MyApp"))          // published output of <InstallerPayload>
        .Feature("Examples", "Files to try", f => f.Directory("examples", "examples"), installedByDefault: false)
        .FileAssociation(".foo", "Foo document")
        .UrlProtocol("myapp", "My App link")
        .Windows(w => w
            .WithUpgradeCode("0b6f9a8e-3c1d-4e57-9a43-6d2f1c8b7e10")
            .Shell(s => s.DesktopShortcut()))
        .Linux(l => l.WithCategory("Utility"))
        .Mac(m => m.WithIconFile("icon.icns"))));
```

```xml
<Project Sdk="InstallKit.Sdk/2.0.0">
  <PropertyGroup>
    <InstallKitEngine Condition="'$(OS)' == 'Windows_NT'">WixSharp;Nfpm</InstallKitEngine>
    <InstallKitEngine Condition="$([MSBuild]::IsOSPlatform('Linux'))">PupNet</InstallKitEngine>
    <InstallKitEngine Condition="$([MSBuild]::IsOSPlatform('OSX'))">PkgBuild</InstallKitEngine>
  </PropertyGroup>
  <ItemGroup>
    <InstallerPayload Include="..\MyApp\MyApp.csproj" PublishProperties="RuntimeIdentifier=win-x64;SelfContained=true" />
  </ItemGroup>
</Project>
```

`dotnet build -p:Version=1.2.3 -p:InstallKitBuildOnBuild=true` writes the packages of the system it runs on to `bin/installer/Release/`.

**Only Windows?** Leave out the engine lines and use `plan.Msi(...)`, plus `plan.Bundle(...)` for one `setup.exe` with prerequisites:

```csharp
return InstallerHost.Run(args, plan =>
{
    var app = plan.Msi(MsiBuilder.Create("My App")
        .WithManufacturer("Contoso")
        .WithUpgradeCode("0b6f9a8e-3c1d-4e57-9a43-6d2f1c8b7e10")
        .WithMainExecutable("MyApp.exe")
        .Content(c => c.Payload("MyApp"))
        .Shell(s => s.DesktopShortcut()));

    plan.Bundle(BundleBuilder.Create("My App")
        .WithUpgradeCode("5a2e7c41-9d83-4b6f-8e15-c3a09f4d2b77")
        .Prerequisites(p => p.NetFramework(NetFrameworkVersion.NetFx48))
        .Packages(k => k.Msi(app)));
});
```

Next: [Getting started](docs/getting-started.md), or read a complete sample: [Hello Desktop](samples/HelloDesktop.Installer/README.md), an Avalonia app with a command-line tool for all three systems.

## Documentation

Full documentation lives in [`docs/`](docs/README.md):

- **Start here:** [Getting started](docs/getting-started.md) · [Builders](docs/builders.md) · [Using your own build output](docs/own-build-output.md) · [How it works](docs/how-it-works.md)
- **Describe the installer:** [Custom actions](docs/custom-actions.md) · [Registry](docs/registry.md) · [Environment variables and PATH](docs/environment-variables.md) · [File associations and URL protocols](docs/file-associations.md) · [Firewall rules](docs/firewall-rules.md) · [Values in XML config files](docs/xml-values.md) · [Closing running programs](docs/closing-programs.md) · [Optional features](docs/optional-features.md) · [Folder permissions](docs/folder-permissions.md) · [Asking for values](docs/prompted-values.md) · [UI and branding](docs/ui-and-branding.md) · [Bundles](docs/bundles.md) · [Prerequisites](docs/prerequisites.md) · [Signing](docs/signing.md) · [Versions side by side](docs/side-by-side.md) · [Package platform](docs/platform.md) · [Requirements](docs/requirements.md)
- **Tooling:** [Editor checks](docs/editor-checks.md) · [Command line tool](docs/command-line-tool.md)
- **Ship it:** [Azure DevOps](docs/azure-devops.md) · [What target machines need](docs/target-machines.md) · [Engines](docs/engines.md) · [Linux packages](docs/linux.md) · [macOS installers](docs/macos.md) · [WiX version and licence](docs/wix-licence.md)
- **Project:** [Project layout](docs/project-layout.md) · [Contributing](docs/contributing.md) · [QA](docs/qa.md)

AI coding agents: see the [InstallKit skill](skills/installkit/SKILL.md).

## Roadmap

Planned work is tracked in the [open issues](https://github.com/lucavoit/InstallKit/issues) and their milestones.

## License

InstallKit is released under the [MIT License](LICENSE). The tools it drives have their own licences; see [WiX version and licence](docs/wix-licence.md), [nFPM](docs/linux.md#nfpm) and [PupNet](docs/linux.md#pupnet).

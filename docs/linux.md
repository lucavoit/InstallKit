# Windows and Linux from one project

← [Engines](engines.md) · [Docs index](README.md) · [macOS installers](macos.md) →

Describe the app once with `AppBuilder`. The engines in the project file decide what gets built from it:

```csharp
using InstallKit;

return InstallerHost.Run(args, plan =>
    plan.App(AppBuilder.Create("My App")
        .WithPublisher("Contoso", "support@contoso.com")   // Linux packages must name a contact
        .WithDescription("Does useful things.")
        .WithMainExecutable("MyApp")                       // .exe is added on Windows
        .WithIcon("icon.png")                              // one .png of at most 256x256
        .Content(c => c.Payload("MyApp"))
        .FileAssociation(".foo", "Foo document")
        .UrlProtocol("myapp", "My App link")
        .Windows(w => w.WithUpgradeCode("0b6f9a8e-3c1d-4e57-9a43-6d2f1c8b7e10"))
        .Linux(l => l.WithCategory("Utility"))));
```

```xml
<Project Sdk="InstallKit.Sdk/2.0.0">
  <PropertyGroup>
    <InstallKitEngine>WixSharp;Nfpm</InstallKitEngine>
  </PropertyGroup>
  <ItemGroup>
    <InstallerPayload Include="..\MyApp\MyApp.csproj" PublishProperties="RuntimeIdentifier=win-x64;SelfContained=true" />
  </ItemGroup>
</Project>
```

| `InstallKitEngine` | Output | Builds on |
|---|---|---|
| `WixSharp` or `WixSharpCore` | MSI | Windows |
| `Nfpm` | `.deb` and `.rpm` | Windows or Linux |
| `PupNet` | AppImage, and Flatpak once the app has an ID | Linux |
| `WixSharp;Nfpm` | MSI, `.deb` and `.rpm` | Windows |
| `Nfpm;PupNet` | `.deb`, `.rpm`, AppImage and Flatpak | Linux |

On the command line a list needs `%3B` instead of `;`: `-p:InstallKitEngine=WixSharp%3BNfpm`.

- **Windows-only settings:** `.Windows(w => ...)` is a full [`MsiBuilder`](builders.md): services, registry, dialogs, install events and the rest. `.Linux(l => ...)` is a `LinuxPackageBuilder`. Both run after the shared settings, so they can override them, and both are ignored when no engine needs them.
- **Payloads:** each `<InstallerPayload>` is listed once. For Linux it is published again with the same `PublishProperties`, but always for `linux-x64`, and self-contained unless you set `SelfContained=false`. The app's target framework must not be Windows-only (`net10.0`, not `net10.0-windows`).
- **Bundles:** `plan.App(...)` returns the MSI as `app.Msi`, to chain into a `plan.Bundle(...)`. Bundles need a Windows engine.
- **Existing projects:** `plan.Msi(...)` works as before. `plan.Linux(LinuxPackageBuilder.Create(...))` adds a package that exists only on Linux.

The same definition also builds a `.pkg` on a Mac, see [macOS installers](macos.md). [Hello Desktop](../samples/HelloDesktop.Installer/README.md) is a complete Avalonia example for all three systems.

## What the `.deb` and `.rpm` contain

| | |
|---|---|
| `/usr/lib/my-app/` | The published files. Programs and scripts are executable, also when built on Windows |
| `/usr/bin/my-app` | Command that starts the main executable |
| `/usr/share/applications/my-app.desktop` | Application menu entry, file associations and URL schemes |
| `/usr/share/mime/packages/my-app.xml` | The file types of the associations |
| `/usr/share/pixmaps/my-app.png` | The icon |

- **Package name:** the app name in lower case with dashes. Change it with `.Linux(l => l.WithPackageName("..."))`.
- **More commands:** `.Linux(l => l.WithCommand("my-tool", "tools/my-tool"))` lets users type `my-tool` to start another program of the app. The second value is its path below the install folder. If the program is in an optional feature, the command comes with that feature's package. On Windows, use `.Windows(w => w.Machine(m => m.PathEntry("[INSTALLDIR]tools")))`.
- **Version:** `1.2.3-rc1` becomes `1.2.3~rc1`, which sorts before `1.2.3`, so testers get the release as an upgrade. Without a Windows engine, the MSI version limits don't apply.
- **Dependencies:** the libraries .NET needs are added, and those of Avalonia when the app uses it. Add your own per format, because names differ: `.WithDependency(LinuxFormat.Deb, "libsecret-1-0").WithDependency(LinuxFormat.Rpm, "libsecret")`. The `.rpm` uses Fedora and RHEL names, which can differ on openSUSE.

## Optional features

```csharp
plan.App(AppBuilder.Create("My App")
    .Content(c => c.Payload("MyApp"))
    .Feature("Guide", "The user guide", f => f.Directory("guide", "guide"))
    .Feature("Samples", "Example projects", f => f.Directory("samples", "samples"), installedByDefault: false));
```

Linux packages have no setup pages, so the default decides where the files go. A plain install has the same files on both systems.

| Feature | Windows | Linux |
|---|---|---|
| Installed by default (`Guide`) | Ticked in the setup | In the main package; it can't be left out |
| Not installed by default (`Samples`) | Unticked in the setup | A package of its own, `my-app-samples` |

- **Adding and removing:** `apt install ./my-app-samples_1.2.3_amd64.deb` and `apt remove my-app-samples` (or `dnf`). Removing the app removes its feature packages too.
- **Upgrading:** a feature package needs exactly the version of the app it was built with. Pass both new files in one command; with only the new app, `apt` removes the old feature package and `dnf` refuses.
- **Own folder:** two packages can't install the same file, so give a feature with a payload a folder, such as `.Payload("Worker", "worker")` (`IK407`).
- **Changing the default later** moves the files to another package. People who had the feature may have to install it again.

## AppImage and Flatpak

Both are one file with the whole app in it. An AppImage runs without installing it. A Flatpak is installed, runs in a sandbox, and works the same on every distribution.

The `PupNet` engine builds them with [PupNet Deploy](https://github.com/kuiperzone/PupNet-Deploy), which only makes them on Linux. The app definition stays the same. To get every format, build the project once on each system:

```xml
<InstallKitEngine Condition="'$(OS)' == 'Windows_NT'">WixSharp;Nfpm</InstallKitEngine>
<InstallKitEngine Condition="$([MSBuild]::IsOSPlatform('Linux'))">PupNet</InstallKitEngine>
```

**For the AppImage**, add PupNet to the repository's tool manifest, next to `wix`. The build restores it and downloads `appimagetool` once per user:

```bash
dotnet tool install KuiperZone.PupNet
```

**For the Flatpak**, also install its tools on the build machine (`dnf` on Fedora) and give the app an ID:

```bash
sudo apt install flatpak flatpak-builder
flatpak remote-add --user --if-not-exists flathub https://dl.flathub.org/repo/flathub.flatpakrepo
flatpak install --user flathub org.freedesktop.Platform//26.08 org.freedesktop.Sdk//26.08
```

```csharp
.WithAppId("com.contoso.MyApp")                  // never change it: Flatpak would see another app. macOS uses it too
.Linux(l => l
    .WithFlatpakPermission("--share=network"))   // one call per permission
```

- **Flatpak permissions:** the app can show windows and use the graphics card. Everything else needs a [permission](https://docs.flatpak.org/en/latest/sandbox-permissions.html), **including internet access**. File dialogs work without one if the app uses those of the desktop, as Avalonia does.
- **Flatpak runtime:** a new version comes out every August and is supported for about two years. Change it with `.WithFlatpakRuntimeVersion("26.08")`.
- **Optional features:** those installed by default are included. For each other feature you get a second `.flatpak`, `my-app-samples-1.2.3-x86_64.flatpak`, which works only with the app version it was built with. Install it with `flatpak install --user ./my-app-samples-1.2.3-x86_64.flatpak`, and remove it with `flatpak uninstall com.contoso.MyApp.Samples`. The feature needs a folder of its own (`IK414`), which stays there empty without the feature. An AppImage has no add-ons, so there the feature is left out.
- **More commands:** `flatpak run --command=my-tool com.contoso.MyApp`. An AppImage only starts the main executable.
- **Dependencies:** `.WithDependency(...)` has no effect. An AppImage uses the system's `libicu` and `fontconfig`, which desktop systems normally have. `SelfContained=false` is an error (`IK412`).
- **Menu entry and file types:** a Flatpak adds them when it is installed. An AppImage carries them, but only adds them with a tool such as AppImageLauncher.
- **Icon:** a square `.png` of 16, 24, 32, 48, 64, 96, 128, 256 or 512 pixels, or an `.svg` for a package that is only for Linux.

## Not supported yet

Systemd services, install and uninstall scripts, Arm64, package signing (`InstallKitSignCommand` signs MSIs and bundles only), AppStream metadata, which Flathub requires, and package repositories for updates.

## nFPM

The engine runs [nFPM](https://nfpm.goreleaser.com/) (MIT licence). The `InstallKit.Nfpm` package brings a pinned copy, with the licences of everything in it under `tools/`, so there is nothing to install. Set the environment variable `INSTALLKIT_NFPM_PATH` to use your own. The generated config stays in `obj/.../installkit/nfpm/` for review.

## PupNet

PupNet Deploy is under the AGPL-3.0. InstallKit doesn't contain it: you install it, and the engine runs it as a separate program. Without a tool manifest, the engine uses a global installation (`dotnet tool install -g KuiperZone.PupNet`) or the program in the environment variable `INSTALLKIT_PUPNET_PATH`. The generated config stays in `obj/.../installkit/pupnet/`.

---
← [Engines](engines.md) · [Docs index](README.md) · [macOS installers](macos.md) →

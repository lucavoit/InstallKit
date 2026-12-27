# MyProduct.Installer

<!--#if (crossPlatform) -->
This project builds the installers of your product for Windows, Linux and macOS with [InstallKit](https://github.com/lucavoit/InstallKit). Describe the app once in `Program.cs`.

## Build

```bash
# once per repository: pin the tools for the MSI, and for the AppImage and Flatpak
dotnet new tool-manifest
dotnet tool install wix --version 6.0.2
dotnet tool install KuiperZone.PupNet

# the same command on each system
dotnet build -p:Version=1.0.0 -p:InstallKitBuildOnBuild=true
```

| Built on | You get |
|---|---|
| Windows | MSI, `.deb` and `.rpm` |
| Linux | AppImage and Flatpak. The Flatpak needs [its tools](https://github.com/lucavoit/InstallKit/blob/main/docs/linux.md#appimage-and-flatpak); to skip it, add `.WithFormats(LinuxFormat.AppImage)` in `.Linux(...)` |
| macOS | `.pkg` for Apple Silicon and Intel. To give it to others, [sign it with your Apple certificates](https://github.com/lucavoit/InstallKit/blob/main/docs/macos.md#signing-and-notarization) |

[An example release workflow](https://github.com/lucavoit/InstallKit/blob/main/samples/HelloDesktop.Installer/github-actions.yml) builds on all three with GitHub Actions.

<!--#else -->
This project builds the installer of your product with [InstallKit](https://github.com/lucavoit/InstallKit). Describe the MSI (and bundle) in `Program.cs`.

## Build

```bash
# once per repository: pin the WiX toolset
dotnet new tool-manifest
dotnet tool install wix --version 6.0.2

# building the MSI is opt-in and needs Windows
dotnet build -p:Version=1.0.0 -p:InstallKitBuildOnBuild=true
```

<!--#endif -->
A plain `dotnet build` only compiles the installer program. Set `<InstallKitBuildOnBuild>true</InstallKitBuildOnBuild>` in the project to build the packages on every build.

## WiX licence (Open Source Maintenance Fee)

The official WiX 6.0.x binaries that this project pins by default are released under the [Open Source Maintenance Fee EULA](https://wixtoolset.org/osmf/): a fee is owed by users who generate revenue with WiX. WiX 7 and later need an explicit acceptance (`InstallKitAcceptWixEula`). WiX 5.0.2 and older are plain MS-RL; pin one of those with `dotnet tool update wix --version 5.0.2 --allow-downgrade` if the fee does not suit you (5.0.2 is only tested on a best-effort basis).

The build prints a note about this for WiX 6; hide it with `<InstallKitSuppressWixNotice>true</InstallKitSuppressWixNotice>` once you have read it.

More: https://github.com/lucavoit/InstallKit/tree/main/docs

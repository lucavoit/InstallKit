# Getting started

[Docs index](README.md) · [Builders](builders.md) →

The packages are on [nuget.org](https://www.nuget.org/packages?q=InstallKit). Install the project template, with the same version for the SDK:

```bash
dotnet new install InstallKit.Templates::2.0.0
```

## Windows, Linux and macOS

```bash
dotnet new installkit -n MyApp.Installer --sdkVersion 2.0.0 --crossPlatform --product "My App" --manufacturer Contoso \
  --appId com.contoso.MyApp --email support@contoso.com --payload ../MyApp/MyApp.csproj
# once per repository: pin the tools for the MSI, and for the AppImage and Flatpak
dotnet new tool-manifest
dotnet tool install wix --version 6.0.2
dotnet tool install KuiperZone.PupNet
```

Then run the same command on each system:

```bash
dotnet build MyApp.Installer -p:Version=1.0.0 -p:InstallKitBuildOnBuild=true
```

| Built on | You get |
|---|---|
| Windows | MSI, `.deb` and `.rpm` |
| Linux | AppImage and Flatpak. The Flatpak needs [its tools](linux.md#appimage-and-flatpak) |
| macOS | A `.pkg` for Apple Silicon and one for Intel, [unsigned until you add your Apple certificates](macos.md#signing-and-notarization) |

To do that on every release, start from the [example GitHub Actions workflow](../samples/HelloDesktop.Installer/github-actions.yml). [Hello Desktop](../samples/HelloDesktop.Installer/README.md) is a complete app to copy from.

## Windows only

```bash
dotnet new installkit -n MyApp.Installer --sdkVersion 2.0.0 --product "My App" --manufacturer Contoso --payload ../MyApp/MyApp.csproj --bundle
# add --engine WixSharpCore for the .NET 10 preview engine
dotnet new tool-manifest
dotnet tool install wix --version 6.0.2
dotnet build MyApp.Installer -p:Version=1.0.0 -p:InstallKitBuildOnBuild=true
```

## Good to know

- **Building packages is opt-in:** without `-p:InstallKitBuildOnBuild=true` (or the property in the project), `dotnet build` only compiles the installer program, so it works on every system and in a solution build.
- **An engine on the wrong system** stops the build with a message that says where it runs, such as `IK003` for an MSI off Windows. [Engines](engines.md) lists them.
- **Tool manifest:** InstallKit needs it at `.config/dotnet-tools.json`. The .NET 10 SDK creates `dotnet-tools.json` in the root instead. If that happens, create a `.config` folder and move the file into it.
- **Target machines** usually need nothing extra. See [What target machines need](target-machines.md).

---
[Docs index](README.md) · [Builders](builders.md) →

# Project layout

← [WiX version and licence](wix-licence.md) · [Docs index](README.md) · [Contributing](contributing.md) →

| Folder | What it is |
|---|---|
| `src/InstallKit.Abstractions` | Engine-neutral model: `MsiDefinition`, `BundleDefinition`, validation, `InstallerHost`. No WixSharp types. |
| `src/InstallKit.WixSharp` | The default engine: maps the model to WixSharp v2 on .NET Framework 4.8. |
| `src/InstallKit.WixSharp.Core` | Preview engine on WixSharp.Core (.NET 10). It compiles the same engine source. |
| `src/InstallKit.Nfpm` | Linux engine: writes an nFPM config and runs the bundled nFPM to build `.deb` and `.rpm`. |
| `src/InstallKit.PupNet` | Linux engine: writes a PupNet config and runs the PupNet the user installed to build AppImages and Flatpaks. |
| `src/InstallKit.PkgBuild` | macOS engine: makes a `.app`, signs it, and runs Apple's tools to build a `.pkg`. |
| `src/InstallKit.Sdk` | MSBuild SDK: publishes payloads, restores the pinned `wix` tool, runs the installer program. |
| `assets/` | Logo, wordmark and README banner (SVG sources). `icon.png` is the NuGet package icon and `banner.png` heads the README; the README links it by full URL because nuget.org does not show relative images. |
| `templates/` | `dotnet new installkit` project template for Windows, or for all three systems with `--crossPlatform` (generates the upgrade codes for you). |
| `pipelines/` | Azure DevOps step, job and stage templates for Windows installers. |
| `samples/` | A Windows service with an MSI and a bundle, plus an example `azure-pipelines.yml`, and [Hello Desktop](../samples/HelloDesktop.Installer/README.md), an Avalonia app and a command-line tool packaged for Windows, Linux and macOS, with an example GitHub Actions workflow. |
| `tests/` | Unit tests for the model, version handling and validation. |
| `qa/` | End-to-end QA: a demo installer that uses most features, plus Pester tests that install, upgrade, repair and uninstall it on a Windows agent. `qa/linux` and `qa/macos` install and start the sample there. |

---
← [WiX version and licence](wix-licence.md) · [Docs index](README.md) · [Contributing](contributing.md) →

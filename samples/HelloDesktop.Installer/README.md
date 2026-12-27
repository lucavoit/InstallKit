# Hello Desktop: one project, three systems

A small [Avalonia](https://avaloniaui.net/) note editor with a command-line tool, and one installer project that packages both for Windows, Linux and macOS.

| File | What it shows |
|---|---|
| [`Program.cs`](Program.cs) | The whole installer: shared settings once, then only what differs per system |
| [`HelloDesktop.Installer.csproj`](HelloDesktop.Installer.csproj) | The engines for each system, and the two apps to publish |
| [`github-actions.yml`](github-actions.yml) | A release workflow that builds on all three systems, with optional Apple signing |
| [`../HelloDesktop`](../HelloDesktop) | The app: opens files and links on every system ([`Program.cs`](../HelloDesktop/Program.cs)) and finds its optional files ([`InstalledFiles.cs`](../HelloDesktop/InstalledFiles.cs)) |
| [`../HelloDesktop.Cli`](../HelloDesktop.Cli) | The command-line tool `hello` |

## Build it

```bash
dotnet build samples/HelloDesktop.Installer -c Release -p:Version=1.2.3 -p:InstallKitBuildOnBuild=true
```

The packages are in `bin/installer/Release/`:

| Built on | You get |
|---|---|
| Windows | `HelloDesktop.msi`, `.deb` and `.rpm` |
| Linux | `.deb`, `.rpm`, AppImage and Flatpak ([what the Flatpak needs](../../docs/linux.md#appimage-and-flatpak)) |
| macOS | A `.pkg` for Apple Silicon and one for Intel |

## What users get

| | Windows | Linux | macOS |
|---|---|---|---|
| App in the menu | Start menu and desktop | Application menu | Applications |
| `.hello` files and `hello-desktop://` links open the app | ✓ | ✓, an AppImage needs a tool such as AppImageLauncher | ✓ |
| `hello` in a terminal | ✓ | ✓ with `.deb` and `.rpm` | Inside the app only |
| Guide (installed by default) | Ticked in the setup | Included | Included |
| Examples (off by default) | Unticked in the setup | A package of its own; not in the AppImage | An unticked checkbox |

InstallKit's [CI](../../.github/workflows/ci.yml) builds this sample on all three systems, installs it and starts it.

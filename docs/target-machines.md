# What target machines need

← [Azure DevOps](azure-devops.md) · [Docs index](README.md) · [Engines](engines.md) →

The installer project only runs on your build machine.

## Windows

| Installer uses | Target machine needs |
|---|---|
| Plain MSI (classic UI, services, shortcuts, run commands) | Nothing beyond Windows: Windows Installer is built in |
| Default UI or `ModernFlat`, `WixSharp` engine | .NET Framework 4.8 (see the next row) |
| Native modern UI (`Modern`, `ModernInstallDir`, and the default with `WixSharpCore`) | Nothing |
| Install events (`OnAfterInstall`, ...), `WixSharp` engine | .NET Framework 4.8 (included in Windows 10 1903+, Windows 11 and Windows Server 2022+; install it on older systems) |
| Install events, `WixSharpCore` engine | Nothing: they are compiled to native code |
| `ModernWpf` UI | .NET Framework 4.8 |
| Bundle (setup `.exe`) | Nothing: the bundle engine and its standard UI are native code |
| Your application itself | Whatever it needs. Publish it self-contained (`SelfContained=true`, as in the sample) or chain its runtime into a bundle |

- **Clear message instead of an obscure failure:** when the MSI needs .NET Framework 4.8, the `WixSharp` engine adds a launch condition that says so (see [Requirements](requirements.md)).
- **No InstallKit at install time:** neither InstallKit nor WixSharp is installed on the target machine. Custom-action code is embedded in the MSI and runs during installation only.

## Linux

| Package | Target machine needs |
|---|---|
| `.deb`, `.rpm` | Nothing by hand: `apt` and `dnf` install the libraries that .NET and Avalonia need. Other libraries go in [`WithDependency`](linux.md#what-the-deb-and-rpm-contain) |
| AppImage | `libicu` and `fontconfig`, which desktop systems normally have |
| Flatpak | Flatpak, and the Freedesktop runtime from Flathub |

The packages are for 64-bit Intel and AMD machines.

## macOS

macOS 12 or newer, unless you set another version, and the installer that fits the Mac: `arm64` for Apple Silicon, `x64` for Intel. A `.pkg` that isn't [signed and notarized](macos.md#signing-and-notarization) is blocked after a download until the user allows it.

---
← [Azure DevOps](azure-devops.md) · [Docs index](README.md) · [Engines](engines.md) →

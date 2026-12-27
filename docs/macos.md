# macOS installers

← [Windows and Linux from one project](linux.md) · [Docs index](README.md) · [WiX version and licence](wix-licence.md) →

The `PkgBuild` engine turns the app you describe with `AppBuilder` into a macOS app (`My App.app`) inside a `.pkg` installer. It runs Apple's own tools, so it only works **on a Mac**, for example a GitHub Actions `macos-latest` runner.

```csharp
return InstallerHost.Run(args, plan =>
    plan.App(AppBuilder.Create("My App")
        .WithAppId("com.contoso.MyApp")        // the bundle identifier, also used for the Flatpak; never change it
        .WithMainExecutable("MyApp")
        .WithIcon("icon.png")
        .Content(c => c.Payload("MyApp"))
        .FileAssociation(".foo", "Foo document")
        .UrlProtocol("myapp", "My App link")
        .Mac(m => m.WithIconFile("icon.icns"))));
```

The engine depends on the machine, so build the project once on each system:

```xml
<InstallKitEngine Condition="'$(OS)' == 'Windows_NT'">WixSharp;Nfpm</InstallKitEngine>
<InstallKitEngine Condition="$([MSBuild]::IsOSPlatform('Linux'))">PupNet</InstallKitEngine>
<InstallKitEngine Condition="$([MSBuild]::IsOSPlatform('OSX'))">PkgBuild</InstallKitEngine>
```

```bash
dotnet build MyApp.Installer -c Release -p:Version=1.2.3 -p:InstallKitBuildOnBuild=true
```

You get one installer per kind of Mac: `my-app-1.2.3-arm64.pkg` for Apple Silicon and `my-app-1.2.3-x64.pkg` for Intel. For only one, set `<InstallKitMacRuntimes>osx-arm64</InstallKitMacRuntimes>`. Each `<InstallerPayload>` is published for both with the same `PublishProperties`, and self-contained unless you set `SelfContained=false`.

## Settings

- **Icon:** the shared `.png` works, but at most 256x256, which looks soft on large icons. `.Mac(m => m.WithIconFile(...))` takes an `.icns`, or a square `.png` of up to 1024 pixels.
- **Oldest macOS:** 12.0, the oldest that programs made with .NET 10 start on. Microsoft may support fewer versions. Change it with `.WithMinimumSystemVersion("14.0")`.
- **Texts in `Info.plist`:** `.WithInfoPlistValue("NSCameraUsageDescription", "Scans codes.")`. macOS stops an app that uses the camera, the microphone and the like without one.
- **Version:** macOS allows only numbers, so `1.2.3-rc1` is `1.2.3` for macOS. The file name keeps the suffix.
- **Opened files and links:** macOS doesn't pass them as arguments. It tells the running app. In Avalonia, handle `IActivatableLifetime.Activated`, as [`samples/HelloDesktop`](../samples/HelloDesktop/Program.cs) does.

## Optional features

| Feature | In the installer | Where its files go |
|---|---|---|
| Installed by default | Part of the app; it can't be left out | Beside the main executable |
| Not installed by default | An unticked checkbox | `/Library/Application Support/com.contoso.MyApp/` |

**Your app must look in that second folder** for a feature that is off by default. The files can't go into the app: that would break its signature. A feature's own folder is kept, so `.Directory("samples", "samples")` ends up in `/Library/Application Support/com.contoso.MyApp/samples/`. [`InstalledFiles.cs`](../samples/HelloDesktop/InstalledFiles.cs) in the sample looks in both places. An upgrade ticks the features that are already installed.

## Signing and notarization

Without a signature from Apple's programme, macOS blocks a downloaded installer until the user allows it in System Settings. To avoid that, **you need your own [Apple Developer](https://developer.apple.com/programs/) account**. InstallKit has no certificates and never sees yours: they stay in the keychain of the Mac that builds, and you give InstallKit only their names.

| MSBuild property | Environment variable | Value |
|---|---|---|
| `InstallKitMacAppIdentity` | `INSTALLKIT_MAC_APP_IDENTITY` | `Developer ID Application: Contoso (TEAMID)` |
| `InstallKitMacInstallerIdentity` | `INSTALLKIT_MAC_INSTALLER_IDENTITY` | `Developer ID Installer: Contoso (TEAMID)` |
| `InstallKitMacNotaryProfile` | `INSTALLKIT_MAC_NOTARY_PROFILE` | Name of a saved notary login |

1. Create both certificates in your Apple account and add them to the keychain. `security find-identity -v` lists their names.
2. Save a login for notarization once, under a name of your choice:
   ```bash
   xcrun notarytool store-credentials my-notary --key AuthKey_ABC123.p8 --key-id ABC123 --issuer <issuer id>
   ```
3. Build with the three names. The build signs every file, the app and the `.pkg`, sends the `.pkg` to Apple, waits for the answer and attaches it. If Apple refuses, the build fails with Apple's reasons (`IK436`).

Set the first two without the third to sign without notarizing. With none, the app gets a signature without an identity, which is enough to test it on your own Mac.

On GitHub Actions, keep the certificates as secrets and put them in a temporary keychain first. This step is part of the [example release workflow](../samples/HelloDesktop.Installer/github-actions.yml):

```yaml
- name: Import the Apple certificates
  env:
    CERTIFICATES: ${{ secrets.APPLE_CERTIFICATES_P12 }}   # both certificates in one .p12, as base64
    PASSWORD: ${{ secrets.APPLE_CERTIFICATES_PASSWORD }}
    NOTARY_KEY: ${{ secrets.APPLE_NOTARY_KEY }}           # the text of the .p8 file
  run: |
    cd "$RUNNER_TEMP"
    echo "$CERTIFICATES" | base64 --decode > certificates.p12
    echo "$NOTARY_KEY" > notary.p8
    security create-keychain -p temporary build.keychain
    security set-keychain-settings build.keychain
    security unlock-keychain -p temporary build.keychain
    security import certificates.p12 -k build.keychain -P "$PASSWORD" -T /usr/bin/codesign -T /usr/bin/productbuild
    security set-key-partition-list -S apple-tool:,apple: -s -k temporary build.keychain
    security list-keychains -d user -s build.keychain login.keychain
    xcrun notarytool store-credentials my-notary --key notary.p8 --key-id ${{ vars.APPLE_KEY_ID }} --issuer ${{ vars.APPLE_ISSUER_ID }}
    rm certificates.p12 notary.p8
```

**Entitlements:** a notarized app may only do what its entitlements allow. The default allows the JIT compiler of .NET. If your app needs more, such as the camera, write your own file, keep `com.apple.security.cs.allow-jit` in it, and pass it with `.Mac(m => m.WithEntitlementsFile("app.entitlements"))`.

## Removing the app

macOS has no uninstaller. Users drag the app to the Trash. The files of features that were off by default stay in `/Library/Application Support/com.contoso.MyApp`.

## Not supported yet

`.dmg` images, one installer for both kinds of Mac, a licence page, background services, install scripts, commands for the terminal (a second program is only inside the app), automatic updates and the Mac App Store. `.Windows(...)` settings such as services have no effect here.

The app, the installer description and the unsigned parts stay in `obj/.../installkit/pkgbuild/` for review.

---
← [Windows and Linux from one project](linux.md) · [Docs index](README.md) · [WiX version and licence](wix-licence.md) →

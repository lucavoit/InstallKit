using InstallKit;

// One definition for every engine in InstallKitEngine: an MSI with WixSharp, .deb and .rpm with Nfpm, AppImage and Flatpak with PupNet,
// and a .pkg with PkgBuild. Only what differs between the systems is in Windows, Linux and Mac.
return InstallerHost.Run(args, plan =>
    plan.App(AppBuilder.Create("Hello Desktop")
        .WithPublisher("Contoso", "support@contoso.com")  // Linux packages must name a contact
        .WithDescription("Sample Avalonia app for Windows, Linux and macOS.")
        .WithAppId("com.contoso.HelloDesktop")            // for macOS and Flatpak; never change this
        .WithMainExecutable("HelloDesktop")
        .WithIcon("icon.png")
        .Content(c => c
            .Payload("HelloDesktop")
            .Payload("HelloDesktop.Cli", "tools"))        // a second program, in a folder of its own

        // Installed by default: ticked in the MSI, and part of the app on Linux and macOS.
        .Feature("Guide", "A short introduction.", f => f.Directory("guide", "guide"))
        // Off by default: an unticked checkbox on Windows and macOS, and a package of its own on Linux (not for the AppImage).
        .Feature("Examples", "Files to try the app with.", f => f.Directory("examples", "examples"), installedByDefault: false)

        .FileAssociation(".hello", "Hello document")
        .UrlProtocol("hello-desktop", "Hello Desktop link")

        .Windows(w => w
            .WithUpgradeCode("c1f0a4c7-52be-4d0b-9a55-3f7f5d1b6e21") // never change this
            .WithLicenseFile("license.rtf")
            .Appearance(a => a.AccentColor("#2E7D32").Theme(InstallerTheme.Auto))
            .Shell(s => s.DesktopShortcut())
            .Machine(m => m.PathEntry("[INSTALLDIR]tools"))          // so users can type "hello"
            .Lifecycle(l => l.CloseApplication("HelloDesktop.exe"))
            .Requirements(r => r.RequiresWindows(19041)))            // Windows 10 2004

        .Linux(l => l
            .WithCategory("Utility")
            .WithCommand("hello", "tools/hello")                     // so users can type "hello"
            .WithFlatpakPermission("--filesystem=xdg-documents"))    // one call for each thing the sandbox must allow

        .Mac(m => m
            .WithIconFile("icon-mac.png")                            // 1024 pixels, for the large icons of macOS
            .WithMinimumSystemVersion("14.0"))));

using InstallKit;

// One definition for every engine in InstallKitEngine: an MSI with WixSharp, .deb and .rpm with Nfpm, AppImage and Flatpak with PupNet, .pkg with PkgBuild.
return InstallerHost.Run(args, plan =>
    plan.App(AppBuilder.Create("Hello Desktop")
        .WithPublisher("Contoso", "support@contoso.com")
        .WithDescription("Sample Avalonia app for Windows, Linux and macOS.")
        .WithMainExecutable("HelloDesktop")
        .WithAppId("com.contoso.HelloDesktop") // for macOS and the Flatpak; never change this
        .WithIcon("icon.png")
        .Content(c => c.Payload("HelloDesktop"))
        // Unticked in the Windows and macOS installers, and the separate package hello-desktop-examples on Linux (not for the AppImage).
        .Feature("Examples", "Files to try the app with.", f => f.Directory("examples", "examples"), installedByDefault: false)
        .FileAssociation(".hello", "Hello document")
        .Windows(w => w.WithUpgradeCode("c1f0a4c7-52be-4d0b-9a55-3f7f5d1b6e21")) // never change this
        .Linux(l => l.WithCategory("Utility"))));

using InstallKit;

// One definition for every engine in InstallKitEngine: an MSI with WixSharp, .deb and .rpm with Nfpm.
return InstallerHost.Run(args, plan =>
    plan.App(AppBuilder.Create("Hello Desktop")
        .WithPublisher("Contoso", "support@contoso.com")
        .WithDescription("Sample Avalonia app for Windows and Linux.")
        .WithMainExecutable("HelloDesktop")
        .WithIcon("icon.png")
        .Content(c => c.Payload("HelloDesktop"))
        .FileAssociation(".hello", "Hello document")
        .Windows(w => w.WithUpgradeCode("c1f0a4c7-52be-4d0b-9a55-3f7f5d1b6e21")) // never change this
        .Linux(l => l.WithCategory("Utility"))));

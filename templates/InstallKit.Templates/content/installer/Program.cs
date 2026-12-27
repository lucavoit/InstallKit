using InstallKit;

return InstallerHost.Run(args, plan =>
{
#if (crossPlatform)
    var app = plan.App(AppBuilder.Create("My Product")
        .WithPublisher("My Company", "support@example.com")
        .WithAppId("com.example.myproduct")                              // for macOS and Flatpak; never change it
        .WithMainExecutable("MyAppPayload")                              // .exe is added on Windows
        // .WithIcon("icon.png")                                         // one .png of 256x256 for every system
        .Content(c => c.Payload("MyAppPayload"))
        .Windows(w => w
            .WithUpgradeCode("11111111-1111-1111-1111-111111111111")     // generated for you; never change it
            .Shell(s => s.DesktopShortcut()))
        .Linux(l => l.WithCategory("Utility")));
#else
    var app = plan.Msi(MsiBuilder.Create("My Product")
        .WithManufacturer("My Company")
        .WithUpgradeCode("11111111-1111-1111-1111-111111111111") // generated for you; never change it
        .WithMainExecutable("MyAppPayload.exe")
        .Content(c => c.Payload("MyAppPayload"))
        .Shell(s => s.DesktopShortcut()));
#endif
#if (bundle && crossPlatform)

    if (System.Environment.OSVersion.Platform == System.PlatformID.Win32NT) // a bundle is a Windows setup .exe
        plan.Bundle(BundleBuilder.Create("My Product")
            .WithManufacturer("My Company")
            .WithUpgradeCode("22222222-2222-2222-2222-222222222222")
            .Packages(k => k.Msi(app.Msi)));
#endif
#if (bundle && !crossPlatform)

    plan.Bundle(BundleBuilder.Create("My Product")
        .WithManufacturer("My Company")
        .WithUpgradeCode("22222222-2222-2222-2222-222222222222")
        .Packages(k => k.Msi(app)));
#endif
});

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace HelloDesktop;

static class Program
{
    [STAThread]
    public static int Main(string[] args) =>
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
}

sealed class App : Application
{
    public override void Initialize()
    {
        Name = "Hello Desktop"; // the menu bar of macOS
        RequestedThemeVariant = ThemeVariant.Default;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;

            // A .hello file or a hello-desktop:// link the user opened. Windows and Linux start the app with it as the first argument.
            if (desktop.Args is [var opened, ..])
                window.Open(opened);

            // macOS tells the running app instead.
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime lifetime)
                lifetime.Activated += (_, e) =>
                {
                    if (e is FileActivatedEventArgs { Files: [var file, ..] })
                        window.Open(file.Path.LocalPath);
                    else if (e is ProtocolActivatedEventArgs link)
                        window.Open(link.Uri.OriginalString);
                };
        }

        base.OnFrameworkInitializationCompleted();
    }
}

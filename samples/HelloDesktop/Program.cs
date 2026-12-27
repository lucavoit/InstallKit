using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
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
    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Opened through the .hello file association, the file is the first argument on Windows and Linux.
            var file = desktop.Args?.FirstOrDefault();
            var text = new TextBlock
            {
                Text = file is null ? "Hello from one installer project." : $"Opened {file}",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            desktop.MainWindow = new Window
            {
                Title = "Hello Desktop",
                Width = 480,
                Height = 240,
                Content = text,
            };

            // macOS tells the running app instead.
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime lifetime)
                lifetime.Activated += (_, e) =>
                {
                    if (e is FileActivatedEventArgs { Files: [var opened, ..] })
                        text.Text = $"Opened {opened.Name}";
                };
        }

        base.OnFrameworkInitializationCompleted();
    }
}

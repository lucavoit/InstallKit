using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace HelloDesktop;

/// <summary>A small editor for .hello documents: a list of installed documents on the left, the text on the right.</summary>
sealed class MainWindow : Window
{
    const string LinkPrefix = "hello-desktop:";
    static readonly FilePickerFileType HelloFiles = new("Hello document") { Patterns = ["*.hello"] };

    readonly TextBox editor = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Text = "Write something, or pick a document on the left." };
    readonly TextBlock status = new() { Text = "New document", Opacity = 0.7 };
    string? path;

    public MainWindow()
    {
        Title = "Hello Desktop";
        (Width, Height, MinWidth, MinHeight) = (820, 520, 520, 320);
        Icon = new WindowIcon(typeof(MainWindow).Assembly.GetManifestResourceStream("icon.png")!);

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        toolbar.Children.AddRange([Button("New", New), Button("Open…", OpenAsync), Button("Save…", SaveAsync)]);

        var documents = new StackPanel { Spacing = 4, Width = 200 };
        AddDocuments(documents, "Guide", InstalledFiles.Guide, "The guide is missing.");
        AddDocuments(documents, "Examples", InstalledFiles.Examples, "Not installed. Add the Examples feature to see some.");

        var version = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];
        var footer = new DockPanel { Children = { Docked(new TextBlock { Text = $"Version {version}", Opacity = 0.7 }, Dock.Right), status } };

        Content = new DockPanel
        {
            Margin = new Thickness(16),
            Children =
            {
                Docked(toolbar, Dock.Top, new Thickness(0, 0, 0, 12)),
                Docked(footer, Dock.Bottom, new Thickness(0, 12, 0, 0)),
                Docked(new ScrollViewer { Content = documents }, Dock.Left, new Thickness(0, 0, 16, 0)),
                editor,
            },
        };
    }

    /// <summary>Shows a file, or the text of a link such as <c>hello-desktop://new?text=Hi</c>.</summary>
    public void Open(string fileOrLink)
    {
        if (fileOrLink.StartsWith(LinkPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var text = fileOrLink.Split("text=", 2);
            Show(null, text.Length == 2 ? Uri.UnescapeDataString(text[1].Split('&')[0].Replace('+', ' ')) : "", "From a link");
            return;
        }

        try
        {
            Show(fileOrLink, File.ReadAllText(fileOrLink), Path.GetFileName(fileOrLink));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            status.Text = e.Message;
        }
    }

    void Show(string? file, string text, string what)
    {
        path = file;
        editor.Text = text;
        status.Text = what;
        Console.WriteLine($"Opened: {what}"); // read by the tests of the installers
    }

    Task New()
    {
        Show(null, "", "New document");
        return Task.CompletedTask;
    }

    async Task OpenAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { FileTypeFilter = [HelloFiles] });
        if (files is [var file] && file.TryGetLocalPath() is { } local)
            Open(local);
    }

    async Task SaveAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = path == null ? "note" : Path.GetFileName(path),
            DefaultExtension = "hello",
            FileTypeChoices = [HelloFiles],
        });
        if (file == null)
            return;

        await using (var stream = await file.OpenWriteAsync())
        {
            stream.SetLength(0);
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(editor.Text);
        }
        path = file.TryGetLocalPath();
        status.Text = $"Saved {file.Name}";
    }

    void AddDocuments(StackPanel list, string title, IEnumerable<string> files, string none)
    {
        list.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, list.Children.Count == 0 ? 0 : 12, 0, 4) });
        var any = false;
        foreach (var file in files)
        {
            any = true;
            var button = Button(Path.GetFileNameWithoutExtension(file), () => { Open(file); return Task.CompletedTask; });
            (button.HorizontalAlignment, button.HorizontalContentAlignment) = (HorizontalAlignment.Stretch, HorizontalAlignment.Left);
            list.Children.Add(button);
        }
        if (!any)
            list.Children.Add(new TextBlock { Text = none, TextWrapping = TextWrapping.Wrap, Opacity = 0.7 });
    }

    Button Button(string text, Func<Task> action)
    {
        var button = new Button { Content = text };
        button.Click += async (_, _) =>
        {
            try { await action(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { status.Text = e.Message; }
        };
        return button;
    }

    static T Docked<T>(T control, Dock dock, Thickness margin = default) where T : Control
    {
        DockPanel.SetDock(control, dock);
        control.Margin = margin;
        return control;
    }
}

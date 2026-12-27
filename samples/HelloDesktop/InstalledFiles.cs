namespace HelloDesktop;

/// <summary>Finds the documents that the installer put next to the app, on every system.</summary>
static class InstalledFiles
{
    /// <summary>The app ID in HelloDesktop.Installer/Program.cs.</summary>
    const string AppId = "com.contoso.HelloDesktop";

    /// <summary>Part of every installation, because the feature "Guide" is installed by default.</summary>
    public static IEnumerable<string> Guide => In(AppContext.BaseDirectory, "guide");

    /// <summary>
    /// Only there when the user chose the feature "Examples". On macOS a feature that is off by default is not inside the app, because that
    /// would break the signature of the app.
    /// </summary>
    public static IEnumerable<string> Examples =>
        In(OperatingSystem.IsMacOS() ? Path.Combine("/Library/Application Support", AppId) : AppContext.BaseDirectory, "examples");

    static IEnumerable<string> In(string root, string folder)
    {
        var path = Path.Combine(root, folder);
        return Directory.Exists(path) ? Directory.EnumerateFiles(path, "*.hello").Order() : [];
    }
}

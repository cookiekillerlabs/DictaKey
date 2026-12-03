namespace DictaKey;

internal static class AppPaths
{
    public const string AppName = "DictaKey";

    /// <summary>%APPDATA%\DictaKey</summary>
    public static string DataDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName);

    public static string ConfigFile { get; } = Path.Combine(DataDirectory, "config.json");
}

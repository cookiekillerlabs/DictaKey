using DictaKey.Config;
using DictaKey.Diagnostics;

namespace DictaKey;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        // Only one DictaKey per user session.
        using var mutex = new Mutex(initiallyOwned: true, @"Local\DictaKey.SingleInstance", out bool isFirstInstance);
        if (!isFirstInstance)
        {
            return 0;
        }

        AppConfig config = ConfigStore.Load();
        Log.Initialize(config.DebugLog);
        Log.Info($"DictaKey {typeof(Program).Assembly.GetName().Version?.ToString(3)} starting, config: {AppPaths.ConfigFile}");

        try
        {
            using var app = new App(config);
            return app.Run();
        }
        catch (Exception ex)
        {
            Log.Error("Fatal error", ex);
            return 1;
        }
    }
}

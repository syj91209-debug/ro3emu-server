using System.IO;
using System.Windows;
using Ro3Emu.Patcher;

namespace Ro3Emu.Launcher;

public partial class App : Application
{
    /// <summary>The argument a launcher that updated itself starts its new exe with: it waits for the old one to close.</summary>
    internal const string RestartArgument = "--restarted";

    /// <summary>What Ro3Emu.LauncherShell starts this exe with when app\ failed to start: that process has yet to close, too.</summary>
    const string FallbackArgument = "--fallback";

    Mutex? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _singleInstance = new Mutex(true, @"Local\Ro3Emu.Launcher", out bool first);
        if (!first && (e.Args.Contains(RestartArgument) || e.Args.Contains(FallbackArgument))) first = WaitForPrevious(_singleInstance);
        if (!first)
        {
            Shutdown();
            return;
        }
        string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Ro3EmuLauncher.exe");
        SelfUpdate.DeleteLeftovers(exePath);
        var config = LauncherConfig.Load(Path.Combine(Path.GetDirectoryName(exePath)!, "launcher.json"));
        MainWindow = new MainWindow(config, exePath);
        MainWindow.Show();
    }

    /// <summary>The updated launcher's old process holds the single-instance mutex until it has closed (or gives up after 15 s).</summary>
    static bool WaitForPrevious(Mutex mutex)
    {
        try { return mutex.WaitOne(TimeSpan.FromSeconds(15)); }
        catch (AbandonedMutexException) { return true; } // closed without releasing it: ours now
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}

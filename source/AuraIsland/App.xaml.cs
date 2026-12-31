using System.Threading;
using System.Windows;
using AuraIsland.Services;

namespace AuraIsland;

public partial class App : Application
{
    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private MainWindow? _main;

    protected override void OnStartup(StartupEventArgs e)
    {
        AppPaths.Init();
        UpdateService.CleanupPendingVersions();
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write("未处理异常: " + args.Exception);
            args.Handled = true;
        };

        bool created;
        _mutex = new Mutex(true, @"Local\AuraIsland_SingleInstance_v1", out created);
        if (!created)
        {
            try
            {
                using var ev = EventWaitHandle.OpenExisting(@"Local\AuraIsland_Show_v1");
                ev.Set();
            }
            catch { }
            Shutdown();
            return;
        }
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\AuraIsland_Show_v1");
        Task.Run(() =>
        {
            while (true)
            {
                try
                {
                    _showEvent.WaitOne();
                    _main?.Dispatcher.BeginInvoke(new Action(() => _main?.WakeFromExternal()));
                }
                catch { break; }
            }
        });

        base.OnStartup(e);
        _main = new MainWindow(e.Args ?? Array.Empty<string>());
        MainWindow = _main;
        _main.Show();
    }

    public void ReleaseInstanceLock()
    {
        try { _mutex?.ReleaseMutex(); } catch { }
        try { _mutex?.Dispose(); } catch { }
        _mutex = null;
        try { _showEvent?.Dispose(); } catch { }
        _showEvent = null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _main?.DisposeApp(); } catch { }
        try { CoexistenceService.RestoreHidden(); } catch { }
        try { _mutex?.ReleaseMutex(); } catch { }
        try { _showEvent?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
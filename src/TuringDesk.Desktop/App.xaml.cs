// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;

namespace TuringDesk.Desktop;

public partial class App : Application
{
    private Mutex? instance;
    private EventWaitHandle? resume;
    private RegisteredWaitHandle? wait;
    private bool ownsInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Contains("--refresh-login-task", StringComparer.Ordinal))
        {
            try { LoginStartup.RefreshIfEnabled(); Shutdown(); }
            catch (Exception error) { Debug.WriteLine(error); Shutdown(1); }
            return;
        }
        var startup = e.Args.Contains("--startup", StringComparer.Ordinal);
        resume = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\TuringDesk.ShowConsole");
        instance = new Mutex(initiallyOwned: true, @"Local\TuringDesk.Desktop", out ownsInstance);
        var silent = e.Args.Contains("--silent", StringComparer.Ordinal) ||
                     (startup && Preferences.Load().SilentLogin);
        if (!ownsInstance)
        {
            if (!startup)
            {
                try { LoginStartup.RefreshIfEnabled(); }
                catch (Exception error) { Debug.WriteLine(error); }
            }
            if (!silent) resume.Set();
            Shutdown();
            return;
        }
        var console = new MainWindow(startup);
        MainWindow = console;
        wait = ThreadPool.RegisterWaitForSingleObject(resume,
            (_, _) => Dispatcher.BeginInvoke(console.ShowConsole), null, Timeout.Infinite, executeOnlyOnce: false);
        if (silent) console.StartMonitoring();
        else console.Show();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (!e.Cancel && MainWindow is MainWindow console)
            console.EndWindowsSession();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        wait?.Unregister(null);
        resume?.Dispose();
        if (ownsInstance)
            instance?.ReleaseMutex();
        instance?.Dispose();
        base.OnExit(e);
    }
}

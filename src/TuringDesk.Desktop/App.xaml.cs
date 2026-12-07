// SPDX-License-Identifier: GPL-3.0-or-later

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
        resume = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\TuringDesk.ShowConsole");
        instance = new Mutex(initiallyOwned: true, @"Local\TuringDesk.Desktop", out ownsInstance);
        if (!ownsInstance)
        {
            resume.Set();
            Shutdown();
            return;
        }
        var console = new MainWindow();
        MainWindow = console;
        wait = ThreadPool.RegisterWaitForSingleObject(resume,
            (_, _) => Dispatcher.BeginInvoke(console.ShowConsole), null, Timeout.Infinite, executeOnlyOnce: false);
        console.Show();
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

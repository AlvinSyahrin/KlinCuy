using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WinRT;

namespace CleanMyWindows.App;

public static class Program
{
    private const string MutexName = @"Local\KlinCuy_SingleInstance_Mutex";
    private const string ActivateEventName = @"Local\KlinCuy_Activate_Event";

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [STAThread]
    public static void Main(string[] args)
    {
        ComWrappersSupport.InitializeComWrappers();

        bool isRelaunch = args.Any(a => string.Equals(a, "--relaunch", StringComparison.OrdinalIgnoreCase));
        Mutex? mutex = null;
        bool createdNew = false;

        try
        {
            int attempts = isRelaunch ? 40 : 1;
            for (int i = 0; i < attempts; i++)
            {
                mutex?.Dispose();
                mutex = new Mutex(initiallyOwned: true, MutexName, out createdNew);
                if (createdNew)
                {
                    break;
                }

                if (i < attempts - 1)
                {
                    Thread.Sleep(100);
                }
            }

            if (!createdNew)
            {
                SignalExistingInstance();
                return;
            }

            using var activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
            using var shutdownEvent = new ManualResetEventSlim(false);

            var listenerThread = new Thread(() =>
            {
                var handles = new WaitHandle[] { activateEvent, shutdownEvent.WaitHandle };
                while (true)
                {
                    int index = WaitHandle.WaitAny(handles);
                    if (index == 1)
                    {
                        break;
                    }

                    App.BringMainWindowToFront();
                }
            })
            {
                IsBackground = true,
                Name = "KlinCuy.SingleInstanceListener",
            };
            listenerThread.Start();

            try
            {
                Application.Start(p =>
                {
                    var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                    SynchronizationContext.SetSynchronizationContext(context);
                    new App();
                });
            }
            finally
            {
                shutdownEvent.Set();
                listenerThread.Join(TimeSpan.FromMilliseconds(500));
            }
        }
        finally
        {
            if (createdNew && mutex is not null)
            {
                try
                {
                    mutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                }
            }

            mutex?.Dispose();
        }
    }

    private static void SignalExistingInstance()
    {
        try
        {
            using var existingEvent = EventWaitHandle.OpenExisting(ActivateEventName);
            existingEvent.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            // Fallback for cross-elevation or early startup: focus window by title.
        }

        IntPtr hwnd = FindWindow(null, "KlinCuy");
        if (hwnd != IntPtr.Zero)
        {
            const int SwRestore = 9;
            ShowWindow(hwnd, SwRestore);
            SetForegroundWindow(hwnd);
        }
    }
}

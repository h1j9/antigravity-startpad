using System;
using System.Threading;
using System.Windows;

namespace AntigravityStartpad.UI
{
    public partial class App : Application
    {
        private const string MutexName = "Local\\AntigravityStartpad_SingleInstance_Mutex";
        private const string WakeEventName = "Local\\AntigravityStartpad_WakeEvent";

        private Mutex _instanceMutex;
        private EventWaitHandle _wakeEvent;
        private Thread _wakeListenerThread;
        private volatile bool _shuttingDown;
        private MainWindow _mainWindow;

        protected override void OnStartup(StartupEventArgs e)
        {
            bool createdNew;
            _instanceMutex = new Mutex(true, MutexName, out createdNew);

            if (!createdNew)
            {
                try
                {
                    using (EventWaitHandle existingWake = EventWaitHandle.OpenExisting(WakeEventName))
                    {
                        existingWake.Set();
                    }
                }
                catch
                {
                    // Ignore if waking failed.
                }
                Shutdown(0);
                return;
            }

            _wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);

            base.OnStartup(e);

            DispatcherUnhandledException += delegate(object s, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs ex)
            {
                WriteCrashLog(ex.Exception);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs ex)
            {
                WriteCrashLog(ex.ExceptionObject as Exception);
            };

            _mainWindow = new MainWindow();
            MainWindow = _mainWindow;
            _mainWindow.Show();

            _wakeListenerThread = new Thread(ListenForSecondInstance);
            _wakeListenerThread.IsBackground = true;
            _wakeListenerThread.Name = "SingleInstanceWakeListener";
            _wakeListenerThread.Start();
        }

        private void ListenForSecondInstance()
        {
            while (!_shuttingDown)
            {
                try
                {
                    if (_wakeEvent.WaitOne(500))
                    {
                        if (_shuttingDown) break;
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            if (_mainWindow != null)
                            {
                                _mainWindow.RestoreFromTrayOrFocus();
                            }
                        }));
                    }
                }
                catch
                {
                    break;
                }
            }
        }

        private static void WriteCrashLog(Exception ex)
        {
            if (ex == null) return;
            try
            {
                string dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "antigravity-startpad");
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(dir, "crash.log"),
                    string.Format("[{0:yyyy-MM-dd HH:mm:ss}] {1}{2}{2}", DateTime.Now, ex, Environment.NewLine));
            }
            catch { }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _shuttingDown = true;
            if (_wakeEvent != null)
            {
                try { _wakeEvent.Set(); } catch { }
                try { _wakeEvent.Dispose(); } catch { }
            }
            if (_instanceMutex != null)
            {
                try { _instanceMutex.ReleaseMutex(); } catch { }
                try { _instanceMutex.Dispose(); } catch { }
            }
            base.OnExit(e);
        }
    }
}

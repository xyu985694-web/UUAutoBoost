using System;
using System.Reflection;
using System.Runtime;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

[assembly: AssemblyTitle("UU 自动加速助手")]
[assembly: AssemblyDescription("自动检测指定游戏进程并调用网易 UU 加速器自动加速")]
[assembly: AssemblyProduct("UUAutoBoost")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyFileVersion("1.2.0.0")]

namespace UUAutoBoost
{
    public static class Program
    {
        private const string MutexName = @"Local\UUAutoBoost_SingleInstance_Mutex";
        private const string ShowEventName = @"Local\UUAutoBoost_ShowWindow_Event";

        [STAThread]
        public static int Main(string[] args)
        {
            bool selfTest = false;
            bool startMinimizedArg = false;
            bool waitRestartArg = false;

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string a = (args[i] ?? "").Trim().ToLowerInvariant();
                    if (a == "--minimized" || a == "-m")
                    {
                        startMinimizedArg = true;
                    }
                    else if (a == "--self-test")
                    {
                        selfTest = true;
                    }
                    else if (a == "--restart")
                    {
                        waitRestartArg = true;
                    }
                }
            }

            ConfigureLowFootprintRuntime();

            if (selfTest)
            {
                return RunSelfTest();
            }

            bool createdNew = false;
            Mutex singleMutex = AcquireSingleInstanceMutex(waitRestartArg, out createdNew);
            using (singleMutex)
            {
                if (!createdNew)
                {
                    // Signal running instance to show its main window
                    try
                    {
                        using (EventWaitHandle showEvt = EventWaitHandle.OpenExisting(ShowEventName))
                        {
                            showEvt.Set();
                        }
                    }
                    catch { }
                    return 0;
                }

                using (EventWaitHandle activateEvent = CreateCrossElevationWakeEvent())
                {
                    Dispatcher dispatcher = Dispatcher.CurrentDispatcher;

                    AppConfig config = AppConfig.Load();
                    UuCliClient client = new UuCliClient();
                    client.SetConfiguredPath(config.UuCliPath);

                    LogStore logs = new LogStore();
                    dispatcher.UnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs e)
                    {
                        try { logs.AddMessage("界面未处理异常：" + e.Exception.Message); } catch { }
                        e.Handled = true;
                    };
                    System.Threading.Tasks.TaskScheduler.UnobservedTaskException += delegate(object sender, System.Threading.Tasks.UnobservedTaskExceptionEventArgs e)
                    {
                        e.SetObserved();
                    };

                    GameMonitor monitor = new GameMonitor(config, client);
                    monitor.LogAdded += logs.Add;

                    TrayController tray = new TrayController(config, client, monitor, logs);

                    // Wait on the activation event from the thread pool instead of a dedicated thread.
                    RegisteredWaitHandle activateWait = ThreadPool.RegisterWaitForSingleObject(
                        activateEvent,
                        delegate(object state, bool timedOut)
                        {
                            dispatcher.BeginInvoke(new Action(tray.ShowMainWindow));
                        },
                        null,
                        Timeout.Infinite,
                        false);

                    monitor.Start();

                    if (!startMinimizedArg && !config.StartMinimized)
                    {
                        tray.ShowMainWindow();
                    }
                    else
                    {
                        tray.ScheduleMemoryTrim(4);
                    }
                    Dispatcher.Run();

                    activateWait.Unregister(null);
                    tray.Dispose();
                    return 0;
                }
            }
        }

        private static Mutex AcquireSingleInstanceMutex(bool waitForPrevious, out bool createdNew)
        {
            int maxAttempts = waitForPrevious ? 25 : 1;
            for (int i = 0; i < maxAttempts; i++)
            {
                Mutex m = new Mutex(true, MutexName, out createdNew);
                if (createdNew || i == maxAttempts - 1)
                {
                    return m;
                }
                m.Dispose();
                Thread.Sleep(150);
            }
            return new Mutex(true, MutexName, out createdNew);
        }

        private static EventWaitHandle CreateCrossElevationWakeEvent()
        {
            try
            {
                EventWaitHandleSecurity sec = new EventWaitHandleSecurity();
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    if (id.User != null)
                    {
                        sec.AddAccessRule(new EventWaitHandleAccessRule(
                            id.User,
                            EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize,
                            AccessControlType.Allow));
                    }
                }
                bool created;
                return new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName, out created, sec);
            }
            catch
            {
                return new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            }
        }

        private static void ConfigureLowFootprintRuntime()
        {
            try
            {
                // Non-concurrent GC: no background GC thread and a smaller, tighter heap.
                GCSettings.LatencyMode = GCLatencyMode.Batch;
            }
            catch { }

        }

        private static int RunSelfTest()
        {
            AppConfig testCfg = AppConfig.Load();
            UuCliClient testClient = new UuCliClient();
            testClient.SetConfiguredPath(testCfg.UuCliPath);
            LogStore testLogs = new LogStore();
            GameMonitor testMon = new GameMonitor(testCfg, testClient);
            testMon.LogAdded += testLogs.Add;

            // Verify process scanning, UU probe, tray, window and dialogs construct cleanly on the STA thread.
            if (ProcessScanner.GetRunningProcessNames().Count == 0)
            {
                return 2;
            }
            UuEnvironment.DetectInstallDirectory();
            UuEnvironment.IsUuRunningFast();
            UuEnvironment.HasUuClientListeningPort();
            TrayController testTray = new TrayController(testCfg, testClient, testMon, testLogs);
            MainWindow testWin = new MainWindow(testCfg, testClient, testMon, testLogs, testTray);
            AddEditDialog testAdd = new AddEditDialog(null, testClient, null);
            ProcessPickerDialog testPick = new ProcessPickerDialog(null);
            testPick.Close();
            testAdd.Close();
            testWin.Close();
            testTray.Dispose();
            return 0;
        }
    }
}

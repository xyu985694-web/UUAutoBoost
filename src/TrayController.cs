using System;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace UUAutoBoost
{
    /// <summary>
    /// Owns the tray icon for the whole app lifetime. The WPF main window is created only when
    /// the user opens it and is fully destroyed when closed to tray, so the background footprint
    /// stays small (no live visual tree, render resources or per-tick UI rebuilds).
    /// </summary>
    public class TrayController : IDisposable
    {

        private readonly AppConfig _config;
        private readonly UuCliClient _client;
        private readonly GameMonitor _monitor;
        private readonly LogStore _logs;
        private readonly Dispatcher _dispatcher;

        private Forms.NotifyIcon _trayIcon;
        private Forms.MenuItem _trayStatusItem;
        private Forms.MenuItem _trayToggleMonitorItem;
        private System.Drawing.Icon _iconIdle;
        private System.Drawing.Icon _iconActive;
        private bool? _lastIconActive;
        private string _lastTip = "";
        private int _trayUpdateQueued;

        private MainWindow _window;
        private bool _isExiting;
        private DispatcherTimer _releaseAfterClose;

        public TrayController(AppConfig config, UuCliClient client, GameMonitor monitor, LogStore logs)
        {
            _config = config;
            _client = client;
            _monitor = monitor;
            _logs = logs;
            _dispatcher = Dispatcher.CurrentDispatcher;

            InitializeTrayIcon();
            _monitor.StateChanged += OnMonitorStateChanged;
        }

        public bool IsExiting
        {
            get { return _isExiting; }
        }

        public void ShowMainWindow()
        {
            if (_isExiting)
            {
                return;
            }
            if (_window == null)
            {
                if (Application.Current == null)
                {
                    new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
                }
                CancelWindowCleanup();
                _window = new MainWindow(_config, _client, _monitor, _logs, this);
                _window.Closed += OnWindowClosed;
                _monitor.UiVisible = true;
                // Fetch live UU state (ping, doctor) as soon as the user opens the panel.
                var unused = _monitor.ForceRefreshAsync();
            }
            _window.ShowAndActivate();
        }

        public async void SetMonitoringEnabled(bool enabled)
        {
            try
            {
                if (_config.MonitoringEnabled == enabled)
                {
                    return;
                }
                _config.MonitoringEnabled = enabled;
                _config.Save();
                _logs.AddMessage("自动监控已" + (enabled ? "开启" : "暂停"));
                RefreshTrayState();
                await _monitor.ForceRefreshAsync();
            }
            catch (Exception ex)
            {
                _logs.AddMessage("切换监控状态异常：" + ex.Message);
            }
        }

        public void ScheduleMemoryTrim(int delaySeconds)
        {
            CancelWindowCleanup();
            _releaseAfterClose = new DispatcherTimer(DispatcherPriority.ApplicationIdle, _dispatcher);
            _releaseAfterClose.Interval = TimeSpan.FromSeconds(Math.Max(1, delaySeconds));
            _releaseAfterClose.Tick += ReleaseClosedWindow;
            _releaseAfterClose.Start();
        }

        public void ExitApplication()
        {
            if (_isExiting)
            {
                return;
            }
            _isExiting = true;
            _monitor.Stop();
            _monitor.StateChanged -= OnMonitorStateChanged;

            if (_window != null)
            {
                MainWindow w = _window;
                _window = null;
                w.Closed -= OnWindowClosed;
                w.Close();
            }

            Dispose();

            if (Application.Current != null)
            {
                Application.Current.Shutdown();
            }
            _dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
        }

        public void RefreshTrayState()
        {
            if (_trayIcon == null)
            {
                return;
            }

            int activeCount = _monitor.GetActiveBoostCount();
            bool active = activeCount > 0 && _config.MonitoringEnabled;
            if (!_lastIconActive.HasValue || _lastIconActive.Value != active)
            {
                _trayIcon.Icon = active ? _iconActive : _iconIdle;
                _lastIconActive = active;
            }

            int gameCount;
            lock (_config.Games)
            {
                gameCount = _config.Games.Count;
            }

            string stateDesc = !_config.MonitoringEnabled
                ? "监控已暂停"
                : (activeCount > 0 ? string.Format("正在加速 {0} 款游戏", activeCount) : string.Format("监控中 ({0} 款游戏)", gameCount));
            string tip = "UU 自动加速助手 - " + stateDesc;
            if (tip.Length > 63)
            {
                tip = tip.Substring(0, 63);
            }
            if (tip != _lastTip)
            {
                _trayIcon.Text = tip;
                _trayStatusItem.Text = "状态：" + stateDesc;
                _lastTip = tip;
            }

            string toggleText = _config.MonitoringEnabled ? "暂停自动监控" : "恢复自动监控";
            if (_trayToggleMonitorItem.Text != toggleText)
            {
                _trayToggleMonitorItem.Text = toggleText;
            }
        }

        public void Dispose()
        {
            _monitor.StateChanged -= OnMonitorStateChanged;
            CancelWindowCleanup();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                if (_trayIcon.ContextMenu != null)
                {
                    _trayIcon.ContextMenu.Dispose();
                }
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            if (_iconIdle != null)
            {
                _iconIdle.Dispose();
                _iconIdle = null;
            }
            if (_iconActive != null)
            {
                _iconActive.Dispose();
                _iconActive = null;
            }
        }

        private void OnWindowClosed(object sender, EventArgs e)
        {
            MainWindow w = _window;
            _window = null;
            if (w != null)
            {
                w.Closed -= OnWindowClosed;
            }
            _monitor.UiVisible = false;

            if (_isExiting)
            {
                return;
            }
            if (!_config.MinimizeToTrayOnClose)
            {
                ExitApplication();
                return;
            }

            // Run only after an actual window has closed and WPF has processed its teardown.
            ScheduleMemoryTrim(2);
        }

        private void CancelWindowCleanup()
        {
            if (_releaseAfterClose == null) return;
            _releaseAfterClose.Stop();
            _releaseAfterClose.Tick -= ReleaseClosedWindow;
            _releaseAfterClose = null;
        }

        private void ReleaseClosedWindow(object sender, EventArgs e)
        {
            CancelWindowCleanup();
            if (_window == null && !_isExiting)
            {
                MemoryTrimmer.ReleaseAfterWindowClosed();
            }
        }

        private void OnMonitorStateChanged()
        {
            // Coalesce bursts of state notifications into a single UI-thread update.
            if (System.Threading.Interlocked.Exchange(ref _trayUpdateQueued, 1) == 1)
            {
                return;
            }
            _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
            {
                System.Threading.Interlocked.Exchange(ref _trayUpdateQueued, 0);
                if (!_isExiting)
                {
                    RefreshTrayState();
                }
            }));
        }

        private void InitializeTrayIcon()
        {
            _iconIdle = IconGenerator.CreateTrayIcon(false);
            _iconActive = IconGenerator.CreateTrayIcon(true);

            Forms.ContextMenu menu = new Forms.ContextMenu();
            _trayStatusItem = new Forms.MenuItem("状态：正在初始化...") { Enabled = false };
            menu.MenuItems.Add(_trayStatusItem);
            menu.MenuItems.Add(new Forms.MenuItem("-"));

            Forms.MenuItem showItem = new Forms.MenuItem("打开主界面");
            showItem.Click += delegate { _dispatcher.BeginInvoke(new Action(ShowMainWindow)); };
            menu.MenuItems.Add(showItem);

            _trayToggleMonitorItem = new Forms.MenuItem("暂停自动监控");
            _trayToggleMonitorItem.Click += delegate
            {
                _dispatcher.BeginInvoke(new Action(delegate { SetMonitoringEnabled(!_config.MonitoringEnabled); }));
            };
            menu.MenuItems.Add(_trayToggleMonitorItem);

            Forms.MenuItem stopAllItem = new Forms.MenuItem("停止所有 UU 加速");
            stopAllItem.Click += delegate
            {
                _dispatcher.BeginInvoke(new Action(async delegate
                {
                    try { await _monitor.StopAllBoostsAsync(); }
                    catch (Exception ex) { _logs.AddMessage("停止全部加速异常：" + ex.Message); }
                }));
            };
            menu.MenuItems.Add(stopAllItem);

            menu.MenuItems.Add(new Forms.MenuItem("-"));

            Forms.MenuItem exitItem = new Forms.MenuItem("退出程序");
            exitItem.Click += delegate { _dispatcher.BeginInvoke(new Action(ExitApplication)); };
            menu.MenuItems.Add(exitItem);

            _trayIcon = new Forms.NotifyIcon();
            _trayIcon.Icon = _iconIdle;
            _lastIconActive = false;
            _trayIcon.Text = "UU 自动加速助手";
            _trayIcon.ContextMenu = menu;
            _trayIcon.Visible = true;
            _trayIcon.MouseClick += delegate(object sender, Forms.MouseEventArgs e)
            {
                if (e.Button == Forms.MouseButtons.Left)
                {
                    _dispatcher.BeginInvoke(new Action(ShowMainWindow));
                }
            };
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace UUAutoBoost
{
    public class MainWindow : Window
    {
        private readonly AppConfig _config;
        private readonly UuCliClient _client;
        private readonly GameMonitor _monitor;

        private readonly LogStore _logs;
        private readonly TrayController _tray;
        private int _uiUpdateQueued;
        private bool _closed;

        // Header controls
        private Border _uuStatusBadge;
        private TextBlock _uuStatusText;
        private Border _boostCountBadge;
        private TextBlock _boostCountText;
        private CheckBox _masterMonitorToggle;

        // Tab buttons & views
        private Button _tabGamesBtn;
        private Button _tabSettingsBtn;
        private Button _tabLogsBtn;
        private Grid _contentHost;
        private UIElement _gamesView;
        private UIElement _settingsView;
        private UIElement _logsView;

        // Games view controls
        private StackPanel _gamesListPanel;
        private string _lastGamesUiSignature = "";

        // Settings controls
        private TextBox _pollIntervalBox;
        private TextBox _exitDelayBox;
        private TextBlock _timingSaveError;
        private CheckBox _autoStartUuToggle;
        private CheckBox _autoStopExitToggle;
        private CheckBox _autoStartWinToggle;
        private CheckBox _startMinToggle;
        private CheckBox _closeToTrayToggle;
        private TextBox _cliPathBox;
        private TextBlock _resolvedCliLabel;
        private bool _suppressSettingsEvents;

        // Logs & footer controls
        private TextBox _logBox;
        private TextBlock _footerStatusText;
        private TextBlock _footerRightText;

        public MainWindow(AppConfig config, UuCliClient client, GameMonitor monitor, LogStore logs, TrayController tray)
        {
            _config = config;
            _client = client;
            _monitor = monitor;
            _logs = logs;
            _tray = tray;

            Title = "UU 自动加速助手";
            Width = 860;
            Height = 620;
            MinWidth = 760;
            MinHeight = 520;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = UiTheme.BgWindow;
            FontFamily = UiTheme.AppFont;
            Icon = IconGenerator.CreateWindowIconSource();

            BuildLayout();
            RefreshLogDisplay();

            _logs.LineAdded += OnLogLineAdded;
            _monitor.StateChanged += OnMonitorStateChanged;

            // The window is destroyed (not hidden) when closed to the tray. Unhook every
            // long-lived event so the whole visual tree can be garbage-collected.
            Closing += delegate { SaveNumericSettings(false, true); };
            Closed += delegate
            {
                _closed = true;
                _logs.LineAdded -= OnLogLineAdded;
                _monitor.StateChanged -= OnMonitorStateChanged;
                if (_gamesListPanel != null)
                {
                    _gamesListPanel.Children.Clear();
                }
                Content = null;
            };
            Loaded += delegate
            {
                RefreshGamesListUi();
                RefreshHeaderAndTrayUi();
                UpdateResolvedCliDisplay();
            };
        }

        public void ShowAndActivate()
        {
            Show();
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }
            Activate();
            Topmost = true;
            Topmost = false;
            Focus();
        }

        private void BuildLayout()
        {
            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // 1. Header Bar
            Border headerBorder = new Border
            {
                Background = UiTheme.BgHeader,
                BorderBrush = UiTheme.BorderSubtle,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(22, 16, 22, 16)
            };

            Grid headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel titleWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Image logoImg = new Image
            {
                Source = Icon,
                Width = 36,
                Height = 36,
                Margin = new Thickness(0, 0, 12, 0)
            };
            titleWrap.Children.Add(logoImg);

            StackPanel titleTextStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titleTextStack.Children.Add(UiTheme.CreateLabel("UU 自动加速助手", 18, UiTheme.TextPrimary, FontWeights.Bold));
            titleTextStack.Children.Add(UiTheme.CreateLabel("自动检测固定游戏启动 · 自动调用网易 UU 加速与退出停速", 12, UiTheme.TextSecondary, FontWeights.Normal));
            titleWrap.Children.Add(titleTextStack);
            Grid.SetColumn(titleWrap, 0);
            headerGrid.Children.Add(titleWrap);

            StackPanel rightControls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            _uuStatusBadge = new Border
            {
                Background = UiTheme.BgCard,
                BorderBrush = UiTheme.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(13),
                Padding = new Thickness(11, 4, 11, 4),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _uuStatusText = UiTheme.CreateLabel("● 正在检测 UU...", 12, UiTheme.TextSecondary, FontWeights.SemiBold);
            _uuStatusBadge.Child = _uuStatusText;
            rightControls.Children.Add(_uuStatusBadge);

            _boostCountBadge = new Border
            {
                Background = UiTheme.AccentMintBg,
                BorderBrush = UiTheme.AccentMint,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(13),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            _boostCountText = UiTheme.CreateLabel("加速中 0", 12, UiTheme.AccentMint, FontWeights.SemiBold);
            _boostCountBadge.Child = _boostCountText;
            rightControls.Children.Add(_boostCountBadge);

            StackPanel monitorSwitchWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            TextBlock monLbl = UiTheme.CreateLabel("自动监控", 13, UiTheme.TextPrimary, FontWeights.SemiBold);
            monLbl.Margin = new Thickness(0, 0, 8, 0);
            _masterMonitorToggle = UiTheme.CreateToggleSwitch(_config.MonitoringEnabled);
            _masterMonitorToggle.Checked += delegate { _tray.SetMonitoringEnabled(true); };
            _masterMonitorToggle.Unchecked += delegate { _tray.SetMonitoringEnabled(false); };
            monitorSwitchWrap.Children.Add(monLbl);
            monitorSwitchWrap.Children.Add(_masterMonitorToggle);
            rightControls.Children.Add(monitorSwitchWrap);

            Button refreshBtn = UiTheme.CreateSecondaryButton("立即检测", new Thickness(12, 6, 12, 6));
            refreshBtn.Click += async delegate
            {
                refreshBtn.IsEnabled = false;
                await _monitor.ForceRefreshAsync();
                refreshBtn.IsEnabled = true;
            };
            rightControls.Children.Add(refreshBtn);

            Grid.SetColumn(rightControls, 1);
            headerGrid.Children.Add(rightControls);
            headerBorder.Child = headerGrid;
            Grid.SetRow(headerBorder, 0);
            root.Children.Add(headerBorder);

            // 2. Navigation Tab Bar
            Border navBar = new Border
            {
                Padding = new Thickness(22, 12, 22, 6)
            };
            StackPanel navStack = new StackPanel { Orientation = Orientation.Horizontal };
            _tabGamesBtn = UiTheme.CreateSecondaryButton("监控游戏列表", new Thickness(16, 7, 16, 7));
            _tabSettingsBtn = UiTheme.CreateSecondaryButton("自动化与系统设置", new Thickness(16, 7, 16, 7));
            _tabSettingsBtn.Margin = new Thickness(8, 0, 0, 0);
            _tabLogsBtn = UiTheme.CreateSecondaryButton("运行日志", new Thickness(16, 7, 16, 7));
            _tabLogsBtn.Margin = new Thickness(8, 0, 0, 0);

            _tabGamesBtn.Click += delegate { SwitchTab(0); };
            _tabSettingsBtn.Click += delegate { SwitchTab(1); };
            _tabLogsBtn.Click += delegate { SwitchTab(2); };

            navStack.Children.Add(_tabGamesBtn);
            navStack.Children.Add(_tabSettingsBtn);
            navStack.Children.Add(_tabLogsBtn);
            navBar.Child = navStack;
            Grid.SetRow(navBar, 1);
            root.Children.Add(navBar);

            // 3. Main Content Container
            _contentHost = new Grid { Margin = new Thickness(22, 6, 22, 12) };
            _gamesView = BuildGamesView();
            _contentHost.Children.Add(_gamesView);
            Grid.SetRow(_contentHost, 2);
            root.Children.Add(_contentHost);

            // 4. Bottom Status Bar
            Border footerBorder = new Border
            {
                Background = UiTheme.BgHeader,
                BorderBrush = UiTheme.BorderSubtle,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(22, 8, 22, 8)
            };
            Grid footerGrid = new Grid();
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _footerStatusText = UiTheme.CreateLabel("就绪：等待游戏启动", 12, UiTheme.TextSecondary, FontWeights.Normal);
            _footerStatusText.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(_footerStatusText, 0);
            footerGrid.Children.Add(_footerStatusText);

            _footerRightText = UiTheme.CreateLabel("托盘常驻模式已启用", 12, UiTheme.TextMuted, FontWeights.Normal);
            Grid.SetColumn(_footerRightText, 1);
            footerGrid.Children.Add(_footerRightText);

            footerBorder.Child = footerGrid;
            Grid.SetRow(footerBorder, 3);
            root.Children.Add(footerBorder);

            Content = root;
            SwitchTab(0);
        }

        private UIElement BuildGamesView()
        {
            Grid grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            Grid actionRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel leftBtns = new StackPanel { Orientation = Orientation.Horizontal };
            Button addBtn = UiTheme.CreatePrimaryButton("+ 添加监控游戏", new Thickness(16, 8, 16, 8));
            addBtn.Click += delegate { OpenAddGameDialog(); };
            leftBtns.Children.Add(addBtn);
            Grid.SetColumn(leftBtns, 0);
            actionRow.Children.Add(leftBtns);

            Button stopAllBtn = UiTheme.CreateDangerButton("停止全部 UU 加速", new Thickness(14, 7, 14, 7));
            stopAllBtn.Click += async delegate
            {
                stopAllBtn.IsEnabled = false;
                await _monitor.StopAllBoostsAsync();
                stopAllBtn.IsEnabled = true;
            };
            Grid.SetColumn(stopAllBtn, 1);
            actionRow.Children.Add(stopAllBtn);

            Grid.SetRow(actionRow, 0);
            grid.Children.Add(actionRow);

            ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            _gamesListPanel = new StackPanel();
            scroll.Content = _gamesListPanel;
            Grid.SetRow(scroll, 1);
            grid.Children.Add(scroll);

            return grid;
        }

        private UIElement BuildSettingsView()
        {
            ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            StackPanel stack = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };

            _suppressSettingsEvents = true;

            // Card 1: Automation Rules
            Border autoCard = UiTheme.CreateCard(new Thickness(18), new Thickness(0, 0, 0, 12));
            StackPanel autoStack = new StackPanel();
            autoStack.Children.Add(UiTheme.CreateLabel("自动化加速策略", 15, UiTheme.AccentMint, FontWeights.Bold));

            _autoStartUuToggle = UiTheme.CreateToggleSwitch(_config.AutoStartUu);
            _autoStartUuToggle.Checked += delegate { OnSettingsToggleChanged(); };
            _autoStartUuToggle.Unchecked += delegate { OnSettingsToggleChanged(); };
            autoStack.Children.Add(CreateSettingToggleRow("UU 未运行时自动启动 UU 客户端", "检测到游戏启动且 UU 未运行时，自动拉起 UU 并等待服务就绪后再开启加速", _autoStartUuToggle));

            _autoStopExitToggle = UiTheme.CreateToggleSwitch(_config.AutoStopOnExit);
            _autoStopExitToggle.Checked += delegate { OnSettingsToggleChanged(); };
            _autoStopExitToggle.Unchecked += delegate { OnSettingsToggleChanged(); };
            autoStack.Children.Add(CreateSettingToggleRow("游戏退出后自动停止对应加速", "仅停止已退出游戏的加速，不影响其他正在加速的游戏", _autoStopExitToggle));

            Grid timingRow = new Grid { Margin = new Thickness(0, 14, 0, 0) };
            timingRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            timingRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            timingRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            timingRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel pollCol = new StackPanel();
            pollCol.Children.Add(UiTheme.CreateLabel("进程扫描间隔（秒，建议 2~5）", 12.5, UiTheme.TextSecondary, FontWeights.Normal));
            _pollIntervalBox = UiTheme.CreateTextBox(_config.PollIntervalSeconds.ToString());
            _pollIntervalBox.Margin = new Thickness(0, 5, 0, 0);
            pollCol.Children.Add(_pollIntervalBox);
            Grid.SetColumn(pollCol, 0);
            timingRow.Children.Add(pollCol);

            StackPanel delayCol = new StackPanel();
            delayCol.Children.Add(UiTheme.CreateLabel("退出后延迟停止秒数（防重连/切服误停）", 12.5, UiTheme.TextSecondary, FontWeights.Normal));
            _exitDelayBox = UiTheme.CreateTextBox(_config.ExitDelaySeconds.ToString());
            _exitDelayBox.Margin = new Thickness(0, 5, 0, 0);
            delayCol.Children.Add(_exitDelayBox);
            Grid.SetColumn(delayCol, 2);
            timingRow.Children.Add(delayCol);

            Button saveTimingBtn = UiTheme.CreatePrimaryButton("应用时间参数", new Thickness(16, 8, 16, 8));
            saveTimingBtn.VerticalAlignment = VerticalAlignment.Bottom;
            saveTimingBtn.Margin = new Thickness(12, 0, 0, 0);
            saveTimingBtn.Click += delegate { SaveNumericSettings(true); };
            Grid.SetColumn(saveTimingBtn, 3);
            timingRow.Children.Add(saveTimingBtn);

            timingRow.IsKeyboardFocusWithinChanged += delegate
            {
                if (!timingRow.IsKeyboardFocusWithin && !_closed) SaveNumericSettings(false);
            };
            timingRow.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Enter && (_pollIntervalBox.IsKeyboardFocused || _exitDelayBox.IsKeyboardFocused))
                {
                    e.Handled = true;
                    SaveNumericSettings(true);
                }
            };

            autoStack.Children.Add(timingRow);
            _timingSaveError = UiTheme.CreateLabel("", 12, UiTheme.AccentAmber, FontWeights.Normal);
            _timingSaveError.Margin = new Thickness(0, 6, 0, 0);
            _timingSaveError.TextWrapping = TextWrapping.Wrap;
            _timingSaveError.Visibility = Visibility.Collapsed;
            autoStack.Children.Add(_timingSaveError);
            autoCard.Child = autoStack;
            stack.Children.Add(autoCard);

            // Card 2: System & Tray Settings
            Border sysCard = UiTheme.CreateCard(new Thickness(18), new Thickness(0, 0, 0, 12));
            StackPanel sysStack = new StackPanel();
            sysStack.Children.Add(UiTheme.CreateLabel("系统与托盘行为", 15, UiTheme.AccentMint, FontWeights.Bold));

            _autoStartWinToggle = UiTheme.CreateToggleSwitch(StartupManager.IsAutoStartEnabled());
            _autoStartWinToggle.Checked += delegate { ToggleWindowsAutoStart(true); };
            _autoStartWinToggle.Unchecked += delegate { ToggleWindowsAutoStart(false); };
            sysStack.Children.Add(CreateSettingToggleRow("开机自动启动（最高权限计划任务 · 免弹 UAC）", "通过 Windows 任务计划程序在登录时以最高权限静默启动到托盘，后续自动拉起 UU 加速器不再弹出 UAC", _autoStartWinToggle));

            // Privilege status + one-click elevated restart row
            bool isAdmin = StartupManager.IsRunningAsAdministrator();
            Border privRowBorder = new Border
            {
                BorderBrush = UiTheme.BorderSubtle,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 12, 0, 12)
            };
            Grid privRow = new Grid();
            privRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            privRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel privTexts = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
            privTexts.Children.Add(UiTheme.CreateLabel(
                isAdmin ? "当前运行权限：管理员（拉起 UU 免弹 UAC）" : "当前运行权限：普通用户（拉起 UU 时系统会弹 UAC）",
                13.5,
                isAdmin ? UiTheme.AccentMint : UiTheme.AccentAmber,
                FontWeights.SemiBold));
            TextBlock privSub = UiTheme.CreateLabel(
                isAdmin ? "已具备管理员权限，检测到游戏启动时可直接无弹窗拉起 UU 加速器。" : "开启上方「开机自动启动」后下次开机自动生效；也可点击右侧按钮立即切换为管理员权限运行。",
                11.5, UiTheme.TextMuted, FontWeights.Normal);
            privSub.TextWrapping = TextWrapping.Wrap;
            privSub.Margin = new Thickness(0, 3, 0, 0);
            privTexts.Children.Add(privSub);
            Grid.SetColumn(privTexts, 0);
            privRow.Children.Add(privTexts);

            if (!isAdmin)
            {
                Button elevateBtn = UiTheme.CreateSecondaryButton("以管理员权限重启", new Thickness(12, 6, 12, 6));
                elevateBtn.VerticalAlignment = VerticalAlignment.Center;
                elevateBtn.Click += delegate
                {
                    string err;
                    if (StartupManager.TryRestartAsAdministrator(out err))
                    {
                        _tray.ExitApplication();
                    }
                    else if (!string.IsNullOrEmpty(err))
                    {
                        MessageBox.Show(this, err, "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                };
                Grid.SetColumn(elevateBtn, 1);
                privRow.Children.Add(elevateBtn);
            }
            privRowBorder.Child = privRow;
            sysStack.Children.Add(privRowBorder);

            _startMinToggle = UiTheme.CreateToggleSwitch(_config.StartMinimized);
            _startMinToggle.Checked += delegate { OnSettingsToggleChanged(); };
            _startMinToggle.Unchecked += delegate { OnSettingsToggleChanged(); };
            sysStack.Children.Add(CreateSettingToggleRow("双击启动时直接最小化到托盘", "开启后打开程序不弹出主窗口，需要时双击右下角托盘图标打开", _startMinToggle));

            _closeToTrayToggle = UiTheme.CreateToggleSwitch(_config.MinimizeToTrayOnClose);
            _closeToTrayToggle.Checked += delegate { OnSettingsToggleChanged(); };
            _closeToTrayToggle.Unchecked += delegate { OnSettingsToggleChanged(); };
            sysStack.Children.Add(CreateSettingToggleRow("点击右上角关闭按钮时最小化到托盘", "保持后台监控运行；如需彻底退出可右键系统托盘图标选择「退出程序」", _closeToTrayToggle));

            sysCard.Child = sysStack;
            stack.Children.Add(sysCard);

            // Card 3: UU CLI & Config File
            Border cliCard = UiTheme.CreateCard(new Thickness(18), new Thickness(0, 0, 0, 4));
            StackPanel cliStack = new StackPanel();
            cliStack.Children.Add(UiTheme.CreateLabel("UU CLI 接口与配置文件", 15, UiTheme.AccentMint, FontWeights.Bold));

            _resolvedCliLabel = UiTheme.CreateLabel("", 12, UiTheme.TextSecondary, FontWeights.Normal);
            _resolvedCliLabel.TextWrapping = TextWrapping.Wrap;
            _resolvedCliLabel.Margin = new Thickness(0, 8, 0, 8);
            cliStack.Children.Add(_resolvedCliLabel);

            cliStack.Children.Add(UiTheme.CreateLabel("自定义 uu-cli.exe 路径（留空则自动识别）：", 12, UiTheme.TextMuted, FontWeights.Normal));

            Grid cliRow = new Grid { Margin = new Thickness(0, 5, 0, 0) };
            cliRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cliRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            cliRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _cliPathBox = UiTheme.CreateTextBox(_config.UuCliPath);
            Grid.SetColumn(_cliPathBox, 0);
            cliRow.Children.Add(_cliPathBox);

            Button browseCliBtn = UiTheme.CreateSecondaryButton("浏览...", new Thickness(12, 7, 12, 7));
            browseCliBtn.Margin = new Thickness(8, 0, 0, 0);
            browseCliBtn.Click += delegate { BrowseCliPath(); };
            Grid.SetColumn(browseCliBtn, 1);
            cliRow.Children.Add(browseCliBtn);

            Button saveCliBtn = UiTheme.CreatePrimaryButton("保存并检测", new Thickness(14, 7, 14, 7));
            saveCliBtn.Margin = new Thickness(8, 0, 0, 0);
            saveCliBtn.Click += async delegate
            {
                _config.UuCliPath = (_cliPathBox.Text ?? "").Trim();
                _client.SetConfiguredPath(_config.UuCliPath);
                _config.Save();
                UpdateResolvedCliDisplay();
                await _monitor.ForceRefreshAsync();
            };
            Grid.SetColumn(saveCliBtn, 2);
            cliRow.Children.Add(saveCliBtn);
            cliStack.Children.Add(cliRow);

            StackPanel cfgRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            Button openCfgDirBtn = UiTheme.CreateSecondaryButton("打开配置文件目录", new Thickness(12, 6, 12, 6));
            openCfgDirBtn.Click += delegate
            {
                try
                {
                    Process.Start("explorer.exe", AppDomain.CurrentDomain.BaseDirectory);
                }
                catch { }
            };
            cfgRow.Children.Add(openCfgDirBtn);

            TextBlock cfgPathHint = UiTheme.CreateLabel("配置文件：" + AppConfig.GetConfigPath(), 11.5, UiTheme.TextMuted, FontWeights.Normal);
            cfgPathHint.Margin = new Thickness(12, 0, 0, 0);
            cfgRow.Children.Add(cfgPathHint);
            cliStack.Children.Add(cfgRow);

            cliCard.Child = cliStack;
            stack.Children.Add(cliCard);

            _suppressSettingsEvents = false;

            scroll.Content = stack;
            return scroll;
        }

        private UIElement BuildLogsView()
        {
            Grid grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            StackPanel bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 8) };
            Button copyBtn = UiTheme.CreateSecondaryButton("复制日志", new Thickness(12, 6, 12, 6));
            copyBtn.Click += delegate
            {
                try { Clipboard.SetText(_logBox.Text ?? ""); } catch { }
            };
            Button clearBtn = UiTheme.CreateSecondaryButton("清空日志", new Thickness(12, 6, 12, 6));
            clearBtn.Margin = new Thickness(8, 0, 0, 0);
            clearBtn.Click += delegate
            {
                _logs.Clear();
                RefreshLogDisplay();
            };
            bar.Children.Add(copyBtn);
            bar.Children.Add(clearBtn);
            Grid.SetRow(bar, 0);
            grid.Children.Add(bar);

            _logBox = new TextBox
            {
                IsReadOnly = true,
                IsUndoEnabled = false,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = UiTheme.BgInput,
                Foreground = UiTheme.TextSecondary,
                BorderBrush = UiTheme.BorderSubtle,
                BorderThickness = new Thickness(1),
                FontFamily = UiTheme.MonoFont,
                FontSize = 12.5,
                Padding = new Thickness(12)
            };
            Grid.SetRow(_logBox, 1);
            grid.Children.Add(_logBox);

            return grid;
        }

        private static UIElement CreateSettingToggleRow(string title, string desc, CheckBox toggle)
        {
            Border rowBorder = new Border
            {
                BorderBrush = UiTheme.BorderSubtle,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 12, 0, 12)
            };
            Grid row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel texts = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
            texts.Children.Add(UiTheme.CreateLabel(title, 13.5, UiTheme.TextPrimary, FontWeights.SemiBold));
            TextBlock sub = UiTheme.CreateLabel(desc, 11.5, UiTheme.TextMuted, FontWeights.Normal);
            sub.TextWrapping = TextWrapping.Wrap;
            sub.Margin = new Thickness(0, 3, 0, 0);
            texts.Children.Add(sub);

            Grid.SetColumn(texts, 0);
            row.Children.Add(texts);

            Grid.SetColumn(toggle, 1);
            row.Children.Add(toggle);

            rowBorder.Child = row;
            return rowBorder;
        }

        private void SwitchTab(int index)
        {
            _gamesView.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (index == 1 && _settingsView == null)
            {
                _settingsView = BuildSettingsView();
                _contentHost.Children.Add(_settingsView);
                UpdateResolvedCliDisplay();
            }
            if (index == 2 && _logsView == null)
            {
                _logsView = BuildLogsView();
                _contentHost.Children.Add(_logsView);
            }
            if (_settingsView != null) _settingsView.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
            if (_logsView != null) _logsView.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;

            if (index == 2) RefreshLogDisplay();

            StyleTabButton(_tabGamesBtn, index == 0);
            StyleTabButton(_tabSettingsBtn, index == 1);
            StyleTabButton(_tabLogsBtn, index == 2);
        }

        private static void StyleTabButton(Button btn, bool active)
        {
            btn.Background = active ? UiTheme.AccentMintBg : UiTheme.BgCard;
            btn.Foreground = active ? UiTheme.AccentMint : UiTheme.TextSecondary;
            btn.BorderBrush = active ? UiTheme.AccentMint : UiTheme.BorderSubtle;
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        private void RefreshGamesListUi(bool force = true)
        {
            System.Text.StringBuilder sigBuilder = new System.Text.StringBuilder();
            sigBuilder.Append(_config.Games.Count).Append('|');
            for (int i = 0; i < _config.Games.Count; i++)
            {
                GameRule r = _config.Games[i];
                GameRuntimeState s = _monitor.GetState(r.Id);
                sigBuilder.Append(r.Id).Append(':')
                    .Append(r.Enabled).Append(':')
                    .Append(r.DisplayName).Append(':')
                    .Append(r.UuGameId).Append(':')
                    .Append(r.GetRegionSummary()).Append(':')
                    .Append(r.ProcessNames).Append(':')
                    .Append(s.Phase).Append(':')
                    .Append(s.ProcessRunning).Append(':')
                    .Append(s.StatusMessage).Append(';');
            }
            string sig = sigBuilder.ToString();
            if (!force && sig == _lastGamesUiSignature)
            {
                return;
            }
            _lastGamesUiSignature = sig;

            _gamesListPanel.Children.Clear();

            if (_config.Games.Count == 0)
            {
                Border emptyCard = UiTheme.CreateCard(new Thickness(30, 44, 30, 44), new Thickness(0, 8, 0, 0));
                StackPanel emptyStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };

                TextBlock emptyTitle = UiTheme.CreateLabel("尚未添加需要监控的固定游戏", 16, UiTheme.TextPrimary, FontWeights.Bold);
                emptyTitle.HorizontalAlignment = HorizontalAlignment.Center;
                emptyStack.Children.Add(emptyTitle);

                TextBlock emptyDesc = UiTheme.CreateLabel("点击下方按钮搜索 UU 支持的游戏，并绑定对应的游戏进程 (.exe)。\n之后只要启动游戏，本程序就会在后台自动调用 UU 开启对应加速！", 13, UiTheme.TextSecondary, FontWeights.Normal);
                emptyDesc.TextAlignment = TextAlignment.Center;
                emptyDesc.Margin = new Thickness(0, 10, 0, 20);
                emptyStack.Children.Add(emptyDesc);

                Button addFirstBtn = UiTheme.CreatePrimaryButton("+ 添加第一个监控游戏", new Thickness(22, 10, 22, 10));
                addFirstBtn.HorizontalAlignment = HorizontalAlignment.Center;
                addFirstBtn.Click += delegate { OpenAddGameDialog(); };
                emptyStack.Children.Add(addFirstBtn);

                emptyCard.Child = emptyStack;
                _gamesListPanel.Children.Add(emptyCard);
                return;
            }

            for (int i = 0; i < _config.Games.Count; i++)
            {
                GameRule rule = _config.Games[i];
                GameRuntimeState state = _monitor.GetState(rule.Id);
                _gamesListPanel.Children.Add(BuildGameRuleCard(rule, state));
            }
        }

        private UIElement BuildGameRuleCard(GameRule rule, GameRuntimeState state)
        {
            Border card = UiTheme.CreateCard(new Thickness(16, 13, 16, 13), new Thickness(0, 0, 0, 10));
            if (state.Phase == GameBoostPhase.Boosting)
            {
                card.BorderBrush = UiTheme.AccentMint;
            }
            else if (state.Phase == GameBoostPhase.ExitPending)
            {
                card.BorderBrush = UiTheme.AccentAmber;
            }

            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Enable toggle
            CheckBox enableSwitch = UiTheme.CreateToggleSwitch(rule.Enabled);
            enableSwitch.Margin = new Thickness(0, 0, 14, 0);
            enableSwitch.Checked += async delegate
            {
                lock (_config.Games)
                {
                    rule.Enabled = true;
                }
                _config.Save();
                await _monitor.ForceRefreshAsync();
            };
            enableSwitch.Unchecked += async delegate
            {
                lock (_config.Games)
                {
                    rule.Enabled = false;
                }
                _config.Save();
                await _monitor.ForceRefreshAsync();
            };
            Grid.SetColumn(enableSwitch, 0);
            grid.Children.Add(enableSwitch);

            // Game info
            StackPanel infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            StackPanel nameLine = new StackPanel { Orientation = Orientation.Horizontal };
            TextBlock titleTb = UiTheme.CreateLabel(rule.DisplayName, 15, rule.Enabled ? UiTheme.TextPrimary : UiTheme.TextMuted, FontWeights.Bold);
            nameLine.Children.Add(titleTb);

            Border idPill = new Border
            {
                Background = UiTheme.BgInput,
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            idPill.Child = UiTheme.CreateLabel(string.Format("UU ID: {0} · {1}", rule.UuGameId, rule.GetRegionSummary()), 11, UiTheme.TextMuted, FontWeights.Normal);
            nameLine.Children.Add(idPill);

            if (state.ProcessRunning)
            {
                Border runPill = new Border
                {
                    Background = UiTheme.AccentBlueBg,
                    BorderBrush = UiTheme.AccentBlue,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(7, 2, 7, 2),
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                runPill.Child = UiTheme.CreateLabel("游戏运行中", 11, UiTheme.TextPrimary, FontWeights.SemiBold);
                nameLine.Children.Add(runPill);
            }
            infoStack.Children.Add(nameLine);

            TextBlock procTb = UiTheme.CreateLabel("监控进程：" + rule.ProcessNames, 12, UiTheme.TextSecondary, FontWeights.Normal);
            procTb.Margin = new Thickness(0, 5, 0, 0);
            infoStack.Children.Add(procTb);

            Grid.SetColumn(infoStack, 1);
            grid.Children.Add(infoStack);

            // Live Status Pill
            Brush statusBg = UiTheme.BgInput;
            Brush statusFg = UiTheme.TextMuted;
            Brush statusBd = UiTheme.BorderSubtle;

            if (state.Phase == GameBoostPhase.Boosting)
            {
                statusBg = UiTheme.AccentMintBg;
                statusFg = UiTheme.AccentMint;
                statusBd = UiTheme.AccentMint;
            }
            else if (state.Phase == GameBoostPhase.StartingBoost || state.Phase == GameBoostPhase.StartingUu)
            {
                statusBg = UiTheme.AccentBlueBg;
                statusFg = UiTheme.TextPrimary;
                statusBd = UiTheme.AccentBlue;
            }
            else if (state.Phase == GameBoostPhase.ExitPending)
            {
                statusBg = UiTheme.AccentAmberBg;
                statusFg = UiTheme.AccentAmber;
                statusBd = UiTheme.AccentAmber;
            }
            else if (state.Phase == GameBoostPhase.Cooldown)
            {
                statusBg = UiTheme.AccentDangerBg;
                statusFg = UiTheme.AccentDanger;
                statusBd = UiTheme.AccentDanger;
            }

            Border statusBadge = new Border
            {
                Background = statusBg,
                BorderBrush = statusBd,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(12, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            statusBadge.Child = UiTheme.CreateLabel(state.StatusMessage, 12, statusFg, FontWeights.SemiBold);
            Grid.SetColumn(statusBadge, 2);
            grid.Children.Add(statusBadge);

            // Action Buttons
            StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            bool isBoosting = state.Phase == GameBoostPhase.Boosting || state.Phase == GameBoostPhase.ExitPending;
            Button manualBtn = isBoosting
                ? UiTheme.CreateDangerButton("停止", new Thickness(11, 6, 11, 6))
                : UiTheme.CreateSecondaryButton("加速", new Thickness(11, 6, 11, 6));
            manualBtn.IsEnabled = state.Phase != GameBoostPhase.StartingUu && state.Phase != GameBoostPhase.StartingBoost;

            manualBtn.Click += async delegate
            {
                manualBtn.IsEnabled = false;
                if (isBoosting)
                {
                    await _monitor.ManualStopRuleAsync(rule);
                }
                else
                {
                    await _monitor.ManualStartRuleAsync(rule);
                }
                manualBtn.IsEnabled = true;
            };
            actions.Children.Add(manualBtn);

            Button editBtn = UiTheme.CreateSecondaryButton("编辑", new Thickness(11, 6, 11, 6));
            editBtn.Margin = new Thickness(6, 0, 0, 0);
            editBtn.Click += delegate { OpenEditGameDialog(rule); };
            actions.Children.Add(editBtn);

            Button delBtn = UiTheme.CreateGhostButton("删除", new Thickness(11, 6, 11, 6));
            delBtn.Margin = new Thickness(6, 0, 0, 0);
            delBtn.Click += delegate { DeleteGameRule(rule); };
            actions.Children.Add(delBtn);

            Grid.SetColumn(actions, 3);
            grid.Children.Add(actions);

            card.Child = grid;
            return card;
        }

        private void RefreshHeaderAndTrayUi()
        {
            UuDoctorInfo doc = _monitor.LastDoctorInfo;
            if (doc != null)
            {
                if (doc.Status == "ready")
                {
                    _uuStatusBadge.Background = UiTheme.AccentMintBg;
                    _uuStatusBadge.BorderBrush = UiTheme.AccentMint;
                    _uuStatusText.Foreground = UiTheme.AccentMint;
                    _uuStatusText.Text = "● UU 服务就绪";
                }
                else if (doc.Status == "not_running")
                {
                    _uuStatusBadge.Background = UiTheme.AccentAmberBg;
                    _uuStatusBadge.BorderBrush = UiTheme.AccentAmber;
                    _uuStatusText.Foreground = UiTheme.AccentAmber;
                    _uuStatusText.Text = "● UU 未运行";
                }
                else
                {
                    _uuStatusBadge.Background = UiTheme.AccentDangerBg;
                    _uuStatusBadge.BorderBrush = UiTheme.AccentDanger;
                    _uuStatusText.Foreground = UiTheme.AccentDanger;
                    _uuStatusText.Text = "● UU 状态: " + doc.Status;
                }
            }
            else if (!string.IsNullOrEmpty(_monitor.LastDoctorError))
            {
                _uuStatusBadge.Background = UiTheme.AccentDangerBg;
                _uuStatusBadge.BorderBrush = UiTheme.AccentDanger;
                _uuStatusText.Foreground = UiTheme.AccentDanger;
                _uuStatusText.Text = "● " + _monitor.LastDoctorError;
            }

            int activeCount = _monitor.GetActiveBoostCount();
            if (activeCount > 0)
            {
                _boostCountBadge.Visibility = Visibility.Visible;
                _boostCountText.Text = string.Format("加速中 {0}", activeCount);
            }
            else
            {
                _boostCountBadge.Visibility = Visibility.Collapsed;
            }

            if (_masterMonitorToggle != null && _masterMonitorToggle.IsChecked != _config.MonitoringEnabled)
            {
                _masterMonitorToggle.IsChecked = _config.MonitoringEnabled;
            }
            _tray.RefreshTrayState();
        }

        private void OpenAddGameDialog()
        {
            AddEditDialog dlg = new AddEditDialog(this, _client, null);
            if (dlg.ShowDialog() == true && dlg.ResultRule != null)
            {
                lock (_config.Games)
                {
                    _config.Games.Add(dlg.ResultRule);
                }
                _config.Save();
                _logs.Add(string.Format("[{0}] 已添加监控游戏：{1} ({2})", DateTime.Now.ToString("HH:mm:ss"), dlg.ResultRule.DisplayName, dlg.ResultRule.ProcessNames));
                RefreshGamesListUi();
                var unused = _monitor.ForceRefreshAsync();
            }
        }

        private void OpenEditGameDialog(GameRule existing)
        {
            AddEditDialog dlg = new AddEditDialog(this, _client, existing);
            if (dlg.ShowDialog() == true && dlg.ResultRule != null)
            {
                lock (_config.Games)
                {
                    existing.DisplayName = dlg.ResultRule.DisplayName;
                    existing.UuGameId = dlg.ResultRule.UuGameId;
                    existing.UuGameName = dlg.ResultRule.UuGameName;
                    existing.ZoneId = dlg.ResultRule.ZoneId;
                    existing.ZoneName = dlg.ResultRule.ZoneName;
                    existing.ServerId = dlg.ResultRule.ServerId;
                    existing.ServerName = dlg.ResultRule.ServerName;
                    existing.ProcessNames = dlg.ResultRule.ProcessNames;
                }
                _config.Save();
                _logs.Add(string.Format("[{0}] 已更新游戏配置：{1}", DateTime.Now.ToString("HH:mm:ss"), existing.DisplayName));
                RefreshGamesListUi();
                var unused = _monitor.ForceRefreshAsync();
            }
        }

        private void DeleteGameRule(GameRule rule)
        {
            MessageBoxResult confirm = MessageBox.Show(
                this,
                string.Format("确定从监控列表中移除「{0}」吗？", rule.DisplayName),
                "确认移除",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
            {
                return;
            }

            lock (_config.Games)
            {
                _config.Games.Remove(rule);
            }
            _config.Save();
            _logs.Add(string.Format("[{0}] 已移除监控游戏：{1}", DateTime.Now.ToString("HH:mm:ss"), rule.DisplayName));
            RefreshGamesListUi();
            RefreshHeaderAndTrayUi();
            var unused = _monitor.ForceRefreshAsync();
        }

        private void OnSettingsToggleChanged()
        {
            if (_suppressSettingsEvents) return;
            _config.AutoStartUu = _autoStartUuToggle.IsChecked == true;
            _config.AutoStopOnExit = _autoStopExitToggle.IsChecked == true;
            _config.StartMinimized = _startMinToggle.IsChecked == true;
            _config.MinimizeToTrayOnClose = _closeToTrayToggle.IsChecked == true;
            _config.Save();
        }

        private void SaveNumericSettings(bool showConfirmation, bool closing = false)
        {
            if (_pollIntervalBox == null || _exitDelayBox == null) return;

            int poll;
            if (!int.TryParse((_pollIntervalBox.Text ?? "").Trim(), out poll) || poll < 1 || poll > 60)
            {
                if (showConfirmation)
                    MessageBox.Show(this, "扫描间隔请输入 1 到 60 之间的整数秒。", "参数提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            int delay;
            if (!int.TryParse((_exitDelayBox.Text ?? "").Trim(), out delay) || delay < 0 || delay > 600)
            {
                if (showConfirmation)
                    MessageBox.Show(this, "退出延迟秒数请输入 0 到 600 之间的整数秒。", "参数提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _timingSaveError.Visibility = Visibility.Collapsed;
            if (!showConfirmation && poll == _config.PollIntervalSeconds && delay == _config.ExitDelaySeconds) return;

            string error;
            if (!_config.TrySaveTimingSettings(poll, delay, out error))
            {
                _timingSaveError.Text = "时间参数保存失败。请稍后点击「应用时间参数」重试。";
                _timingSaveError.Visibility = Visibility.Visible;
                _logs.AddMessage("时间参数保存失败：" + error);
                if (showConfirmation || closing)
                    MessageBox.Show(this, "时间参数保存失败，下次启动仍会使用上次保存的参数。\n\n" + error, "保存失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _logs.Add(string.Format("[{0}] 已更新参数：扫描间隔 {1}s，退出延迟停止 {2}s", DateTime.Now.ToString("HH:mm:ss"), poll, delay));
            if (showConfirmation)
                MessageBox.Show(this, "时间参数已保存并生效。", "已保存", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void ToggleWindowsAutoStart(bool enable)
        {
            if (_suppressSettingsEvents) return;
            string err;
            if (!StartupManager.SetAutoStart(enable, out err))
            {
                _suppressSettingsEvents = true;
                _autoStartWinToggle.IsChecked = !enable;
                _suppressSettingsEvents = false;
                MessageBox.Show(this, "设置开机自启动失败：" + err, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            else
            {
                _logs.Add(string.Format("[{0}] 开机自动启动（任务计划程序）已{1}", DateTime.Now.ToString("HH:mm:ss"), enable ? "开启" : "关闭"));
                if (enable && !StartupManager.IsRunningAsAdministrator())
                {
                    MessageBoxResult r = MessageBox.Show(
                        this,
                        "已创建免 UAC 高权限开机自启任务（下次登录 Windows 自动生效）。\n\n是否现在就以管理员权限重启本程序，立即生效免弹 UAC？",
                        "设置成功",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);
                    if (r == MessageBoxResult.Yes)
                    {
                        string restartErr;
                        if (StartupManager.TryRestartAsAdministrator(out restartErr))
                        {
                            _tray.ExitApplication();
                        }
                        else if (!string.IsNullOrEmpty(restartErr))
                        {
                            MessageBox.Show(this, restartErr, "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                        }
                    }
                }
            }
        }

        private void BrowseCliPath()
        {
            OpenFileDialog ofd = new OpenFileDialog();
            ofd.Title = "选择 uu-cli.exe";
            ofd.Filter = "uu-cli.exe|uu-cli.exe|可执行文件 (*.exe)|*.exe";
            if (ofd.ShowDialog(this) == true)
            {
                _cliPathBox.Text = ofd.FileName;
            }
        }

        private void UpdateResolvedCliDisplay()
        {
            string resolved = _client.ResolveCliPath();
            bool found = !string.IsNullOrEmpty(resolved);
            _footerRightText.Text = found ? "CLI 已就绪 · 托盘常驻中" : "未找到 uu-cli.exe";
            if (_resolvedCliLabel != null)
            {
                _resolvedCliLabel.Text = found ? "当前生效 CLI：" + resolved
                    : "未自动检测到 uu-cli.exe，请在 UU 加速器「AI 连接设置」中开启授权，或在此手动指定路径。";
                _resolvedCliLabel.Foreground = found ? UiTheme.AccentMint : UiTheme.AccentAmber;
            }
        }

        private void OnMonitorStateChanged()
        {
            if (System.Threading.Interlocked.Exchange(ref _uiUpdateQueued, 1) != 0) return;
            Dispatcher.BeginInvoke(new Action(delegate
            {
                System.Threading.Interlocked.Exchange(ref _uiUpdateQueued, 0);
                if (_closed) return;
                RefreshGamesListUi(false);
                RefreshHeaderAndTrayUi();
            }));
        }

        private int _logUpdateQueued;

        private void OnLogLineAdded(string line)
        {
            if (System.Threading.Interlocked.Exchange(ref _logUpdateQueued, 1) != 0) return;
            Dispatcher.BeginInvoke(new Action(delegate
            {
                System.Threading.Interlocked.Exchange(ref _logUpdateQueued, 0);
                if (!_closed) RefreshLogDisplay();
            }));
        }

        private void RefreshLogDisplay()
        {
            string last = _logs.LastLine;
            _footerStatusText.Text = last.Length == 0 ? "就绪：等待游戏启动" : last;
            if (_logsView != null && _logsView.Visibility == Visibility.Visible)
            {
                _logBox.Text = string.Join(Environment.NewLine, _logs.Snapshot());
                _logBox.ScrollToEnd();
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace UUAutoBoost
{
    public class AddEditDialog : Window
    {
        private readonly UuCliClient _client;
        private readonly TextBox _searchBox;
        private readonly Button _searchBtn;
        private readonly TextBlock _searchHint;
        private readonly ListBox _gameResultsList;

        private readonly TextBox _displayNameBox;
        private readonly TextBox _uuGameIdBox;
        private readonly TextBox _processBox;

        private readonly Button _loadZonesBtn;
        private readonly ListBox _zoneList;
        private readonly ListBox _serverList;
        private readonly TextBlock _regionSummaryLabel;

        private string _lastAutoDisplayName = "";
        private string _lastAutoProcessNames = "";
        private string _selectedUuGameName = "";
        private string _initialZoneId = "";
        private string _initialServerId = "";
        private bool _isClosed;

        public GameRule ResultRule { get; private set; }

        public AddEditDialog(Window owner, UuCliClient client, GameRule existing)
        {
            if (owner != null && owner.IsVisible)
            {
                Owner = owner;
            }
            _client = client;
            Title = existing == null ? "添加监控游戏" : "编辑监控游戏";
            Width = 620;
            Height = 680;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            Background = UiTheme.BgWindow;
            FontFamily = UiTheme.AppFont;
            Icon = IconGenerator.CreateWindowIconSource();

            ResultRule = new GameRule();
            if (existing != null)
            {
                ResultRule.Id = existing.Id;
                ResultRule.DisplayName = existing.DisplayName;
                ResultRule.UuGameId = existing.UuGameId;
                ResultRule.UuGameName = existing.UuGameName;
                ResultRule.ZoneId = existing.ZoneId;
                ResultRule.ZoneName = existing.ZoneName;
                ResultRule.ServerId = existing.ServerId;
                ResultRule.ServerName = existing.ServerName;
                ResultRule.ProcessNames = existing.ProcessNames;
                ResultRule.Enabled = existing.Enabled;
                _selectedUuGameName = existing.UuGameName;
                _initialZoneId = existing.ZoneId;
                _initialServerId = existing.ServerId;
            }

            Grid outer = new Grid();
            outer.Margin = new Thickness(20);
            outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            ScrollViewer scroll = new ScrollViewer();
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            StackPanel form = new StackPanel();
            form.Margin = new Thickness(0, 0, 6, 0);

            // Section 1: Search UU Game
            Border searchCard = UiTheme.CreateCard(new Thickness(14), new Thickness(0, 0, 0, 12));
            StackPanel searchStack = new StackPanel();

            searchStack.Children.Add(UiTheme.CreateLabel("1. 搜索并关联 UU 加速游戏", 14, UiTheme.AccentMint, FontWeights.SemiBold));

            Grid searchBar = new Grid { Margin = new Thickness(0, 8, 0, 6) };
            searchBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            searchBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _searchBox = UiTheme.CreateTextBox(existing != null ? existing.DisplayName : "");
            _searchBox.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Enter)
                {
                    DoSearchAsync();
                }
            };
            Grid.SetColumn(_searchBox, 0);
            searchBar.Children.Add(_searchBox);

            _searchBtn = UiTheme.CreatePrimaryButton("搜索 UU 游戏", new Thickness(16, 7, 16, 7));
            _searchBtn.Margin = new Thickness(10, 0, 0, 0);
            _searchBtn.Click += delegate { DoSearchAsync(); };
            Grid.SetColumn(_searchBtn, 1);
            searchBar.Children.Add(_searchBtn);

            searchStack.Children.Add(searchBar);

            _searchHint = UiTheme.CreateLabel("输入中英文关键词（如 CS2、Apex、原神、绝地求生）搜索对应的 UU 游戏 ID", 11.5, UiTheme.TextMuted, FontWeights.Normal);
            _searchHint.Margin = new Thickness(0, 0, 0, 6);
            searchStack.Children.Add(_searchHint);

            _gameResultsList = UiTheme.CreateDarkListBox(110);
            _gameResultsList.SelectionChanged += OnGameResultSelected;
            searchStack.Children.Add(_gameResultsList);

            Grid idRow = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            idRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
            idRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            idRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            StackPanel nameCol = new StackPanel();
            nameCol.Children.Add(UiTheme.CreateLabel("显示名称", 12, UiTheme.TextSecondary, FontWeights.Normal));
            _displayNameBox = UiTheme.CreateTextBox(ResultRule.DisplayName);
            _displayNameBox.Margin = new Thickness(0, 4, 0, 0);
            nameCol.Children.Add(_displayNameBox);
            Grid.SetColumn(nameCol, 0);
            idRow.Children.Add(nameCol);

            StackPanel uuIdCol = new StackPanel();
            uuIdCol.Children.Add(UiTheme.CreateLabel("UU 游戏 ID（搜索后自动填入，也可手动填）", 12, UiTheme.TextSecondary, FontWeights.Normal));
            _uuGameIdBox = UiTheme.CreateTextBox(ResultRule.UuGameId);
            _uuGameIdBox.Margin = new Thickness(0, 4, 0, 0);
            uuIdCol.Children.Add(_uuGameIdBox);
            Grid.SetColumn(uuIdCol, 2);
            idRow.Children.Add(uuIdCol);

            searchStack.Children.Add(idRow);
            searchCard.Child = searchStack;
            form.Children.Add(searchCard);

            // Section 2: Process Binding
            Border procCard = UiTheme.CreateCard(new Thickness(14), new Thickness(0, 0, 0, 12));
            StackPanel procStack = new StackPanel();
            procStack.Children.Add(UiTheme.CreateLabel("2. 绑定要监控的游戏进程名 (.exe)", 14, UiTheme.AccentMint, FontWeights.SemiBold));

            TextBlock procTip = UiTheme.CreateLabel("当检测到以下任意进程启动时自动加速；支持多个进程名，用英文逗号分隔（如 r5apex.exe, r5apex_dx12.exe）", 11.5, UiTheme.TextMuted, FontWeights.Normal);
            procTip.TextWrapping = TextWrapping.Wrap;
            procTip.Margin = new Thickness(0, 4, 0, 8);
            procStack.Children.Add(procTip);

            _processBox = UiTheme.CreateTextBox(ResultRule.ProcessNames);
            procStack.Children.Add(_processBox);

            StackPanel procBtnRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            Button pickRunBtn = UiTheme.CreateSecondaryButton("从当前运行进程选择...", new Thickness(12, 6, 12, 6));
            pickRunBtn.Click += delegate { PickFromRunningProcess(); };
            Button browseExeBtn = UiTheme.CreateSecondaryButton("浏览游戏 .exe 文件...", new Thickness(12, 6, 12, 6));
            browseExeBtn.Margin = new Thickness(10, 0, 0, 0);
            browseExeBtn.Click += delegate { BrowseGameExe(); };
            procBtnRow.Children.Add(pickRunBtn);
            procBtnRow.Children.Add(browseExeBtn);
            procStack.Children.Add(procBtnRow);

            procCard.Child = procStack;
            form.Children.Add(procCard);

            // Section 3: Optional Zone & Server
            Border zoneCard = UiTheme.CreateCard(new Thickness(14), new Thickness(0, 0, 0, 4));
            StackPanel zoneStack = new StackPanel();

            Grid zoneHeader = new Grid();
            zoneHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            zoneHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel zhLeft = new StackPanel();
            zhLeft.Children.Add(UiTheme.CreateLabel("3. 指定加速区服（可选，默认智能选区）", 14, UiTheme.TextPrimary, FontWeights.SemiBold));
            _regionSummaryLabel = UiTheme.CreateLabel("当前选择：" + ResultRule.GetRegionSummary(), 12, UiTheme.AccentMint, FontWeights.Normal);
            _regionSummaryLabel.Margin = new Thickness(0, 3, 0, 0);
            zhLeft.Children.Add(_regionSummaryLabel);
            Grid.SetColumn(zhLeft, 0);
            zoneHeader.Children.Add(zhLeft);

            _loadZonesBtn = UiTheme.CreateSecondaryButton("读取区服列表", new Thickness(12, 6, 12, 6));
            _loadZonesBtn.Click += delegate { LoadZonesAsync(); };
            Grid.SetColumn(_loadZonesBtn, 1);
            zoneHeader.Children.Add(_loadZonesBtn);

            zoneStack.Children.Add(zoneHeader);

            Grid zoneListsGrid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            zoneListsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            zoneListsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            zoneListsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _zoneList = UiTheme.CreateDarkListBox(92);
            _zoneList.SelectionChanged += OnZoneSelected;
            Grid.SetColumn(_zoneList, 0);
            zoneListsGrid.Children.Add(_zoneList);

            _serverList = UiTheme.CreateDarkListBox(92);
            _serverList.SelectionChanged += OnServerSelected;
            Grid.SetColumn(_serverList, 2);
            zoneListsGrid.Children.Add(_serverList);

            zoneStack.Children.Add(zoneListsGrid);
            zoneCard.Child = zoneStack;
            form.Children.Add(zoneCard);

            InitDefaultZoneOption();

            scroll.Content = form;
            Grid.SetRow(scroll, 0);
            outer.Children.Add(scroll);

            // Footer Buttons
            StackPanel footer = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0)
            };
            Button cancelBtn = UiTheme.CreateGhostButton("取消", new Thickness(20, 8, 20, 8));
            cancelBtn.Click += delegate { DialogResult = false; };
            Button saveBtn = UiTheme.CreatePrimaryButton("保存监控规则", new Thickness(22, 8, 22, 8));
            saveBtn.Margin = new Thickness(10, 0, 0, 0);
            saveBtn.Click += delegate { OnSaveClicked(); };

            footer.Children.Add(cancelBtn);
            footer.Children.Add(saveBtn);
            Grid.SetRow(footer, 1);
            outer.Children.Add(footer);

            Content = outer;
            Closed += delegate { _isClosed = true; };
            Loaded += delegate { _searchBox.Focus(); };
        }

        private void InitDefaultZoneOption()
        {
            _zoneList.Items.Clear();
            _serverList.Items.Clear();
            UuZoneItem defZone = new UuZoneItem { Id = "", Name = "默认区服（不指定）" };
            _zoneList.Items.Add(defZone);
            if (string.IsNullOrEmpty(_initialZoneId))
            {
                _zoneList.SelectedIndex = 0;
            }
        }

        private async void DoSearchAsync()
        {
            string kw = (_searchBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(kw))
            {
                _searchHint.Text = "请先输入游戏名称关键词";
                _searchHint.Foreground = UiTheme.AccentAmber;
                return;
            }

            _searchBtn.IsEnabled = false;
            _searchBtn.Content = "搜索中...";
            _searchHint.Text = "正在从 UU 加速器检索游戏列表...";
            _searchHint.Foreground = UiTheme.TextSecondary;
            _gameResultsList.Items.Clear();

            UuCommandResult<List<UuGameItem>> res;
            try
            {
                res = await _client.SearchGamesAsync(kw);
            }
            catch (Exception ex)
            {
                if (_isClosed) return;
                _searchBtn.IsEnabled = true;
                _searchBtn.Content = "搜索 UU 游戏";
                _searchHint.Text = "搜索异常：" + ex.Message;
                _searchHint.Foreground = UiTheme.AccentDanger;
                return;
            }
            if (_isClosed)
            {
                return;
            }
            _searchBtn.IsEnabled = true;
            _searchBtn.Content = "搜索 UU 游戏";

            if (!res.Success)
            {
                _searchHint.Text = string.Format("搜索失败：[{0}] {1}", res.ErrorCode, res.ErrorMessage);
                _searchHint.Foreground = UiTheme.AccentDanger;
                return;
            }

            if (res.Data == null || res.Data.Count == 0)
            {
                _searchHint.Text = "未找到匹配游戏，请尝试更简短的中英文名称";
                _searchHint.Foreground = UiTheme.AccentAmber;
                return;
            }

            for (int i = 0; i < res.Data.Count; i++)
            {
                _gameResultsList.Items.Add(res.Data[i]);
            }
            _searchHint.Text = string.Format("找到 {0} 个结果，点击选择要加速的游戏：", res.Data.Count);
            _searchHint.Foreground = UiTheme.AccentMint;
            _gameResultsList.SelectedIndex = 0;
        }

        private void OnGameResultSelected(object sender, SelectionChangedEventArgs e)
        {
            UuGameItem item = _gameResultsList.SelectedItem as UuGameItem;
            if (item == null)
            {
                return;
            }

            _uuGameIdBox.Text = item.Id;
            _selectedUuGameName = item.Name;

            string curDisp = (_displayNameBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(curDisp) || curDisp == _lastAutoDisplayName)
            {
                _displayNameBox.Text = item.Name;
                _lastAutoDisplayName = item.Name;
            }

            string curProc = (_processBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(curProc) || curProc == _lastAutoProcessNames)
            {
                string suggested = SuggestProcessForGame(item.Name);
                _processBox.Text = suggested;
                _lastAutoProcessNames = suggested;
            }

            _initialZoneId = "";
            _initialServerId = "";
            InitDefaultZoneOption();
            UpdateRegionSummary("", "", "", "");
        }

        private async void LoadZonesAsync()
        {
            string gameId = (_uuGameIdBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(gameId))
            {
                MessageBox.Show(this, "请先搜索选择游戏或填写 UU 游戏 ID。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _loadZonesBtn.IsEnabled = false;
            _loadZonesBtn.Content = "读取中...";

            UuCommandResult<UuGameItem> res;
            try
            {
                res = await _client.GetGameDetailsAsync(gameId);
            }
            catch (Exception ex)
            {
                if (_isClosed) return;
                _loadZonesBtn.IsEnabled = true;
                _loadZonesBtn.Content = "读取区服列表";
                MessageBox.Show(this, "读取区服异常：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (_isClosed)
            {
                return;
            }
            _loadZonesBtn.IsEnabled = true;
            _loadZonesBtn.Content = "读取区服列表";

            _zoneList.Items.Clear();
            _serverList.Items.Clear();

            UuZoneItem defZone = new UuZoneItem { Id = "", Name = "默认区服（不指定）" };
            _zoneList.Items.Add(defZone);

            if (!res.Success || res.Data == null)
            {
                _zoneList.SelectedIndex = 0;
                MessageBox.Show(this, string.Format("读取区服失败：{0}", res.ErrorMessage), "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int selectIdx = 0;
            for (int i = 0; i < res.Data.Zones.Count; i++)
            {
                UuZoneItem z = res.Data.Zones[i];
                _zoneList.Items.Add(z);
                if (!string.IsNullOrEmpty(_initialZoneId) && z.Id == _initialZoneId)
                {
                    selectIdx = i + 1;
                }
            }

            _zoneList.SelectedIndex = selectIdx;
        }

        private void OnZoneSelected(object sender, SelectionChangedEventArgs e)
        {
            _serverList.Items.Clear();
            UuZoneItem zone = _zoneList.SelectedItem as UuZoneItem;
            if (zone == null || string.IsNullOrEmpty(zone.Id))
            {
                UpdateRegionSummary("", "", "", "");
                return;
            }

            int srvIdx = 0;
            for (int i = 0; i < zone.Servers.Count; i++)
            {
                _serverList.Items.Add(zone.Servers[i]);
                if (!string.IsNullOrEmpty(_initialServerId) && zone.Servers[i].Id == _initialServerId)
                {
                    srvIdx = i;
                }
            }

            if (_serverList.Items.Count > 0)
            {
                _serverList.SelectedIndex = srvIdx;
            }
            else
            {
                UpdateRegionSummary("", "", "", "");
            }
        }

        private void OnServerSelected(object sender, SelectionChangedEventArgs e)
        {
            UuZoneItem zone = _zoneList.SelectedItem as UuZoneItem;
            UuServerItem srv = _serverList.SelectedItem as UuServerItem;
            if (zone != null && !string.IsNullOrEmpty(zone.Id) && srv != null && !string.IsNullOrEmpty(srv.Id))
            {
                UpdateRegionSummary(zone.Id, zone.Name, srv.Id, srv.Name);
            }
            else
            {
                UpdateRegionSummary("", "", "", "");
            }
        }

        private void UpdateRegionSummary(string zId, string zName, string sId, string sName)
        {
            ResultRule.ZoneId = zId;
            ResultRule.ZoneName = zName;
            ResultRule.ServerId = sId;
            ResultRule.ServerName = sName;
            _regionSummaryLabel.Text = "当前选择：" + ResultRule.GetRegionSummary();
        }

        private void PickFromRunningProcess()
        {
            ProcessPickerDialog dlg = new ProcessPickerDialog(this);
            if (dlg.ShowDialog() == true && !string.IsNullOrEmpty(dlg.SelectedExeName))
            {
                AppendProcessName(dlg.SelectedExeName);
            }
        }

        private void BrowseGameExe()
        {
            OpenFileDialog ofd = new OpenFileDialog();
            ofd.Title = "选择游戏主程序 (.exe)";
            ofd.Filter = "可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*";
            if (ofd.ShowDialog(this) == true)
            {
                string fileName = Path.GetFileName(ofd.FileName);
                if (!string.IsNullOrEmpty(fileName))
                {
                    AppendProcessName(fileName);
                }
            }
        }

        private void AppendProcessName(string exeName)
        {
            string current = (_processBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(current))
            {
                _processBox.Text = exeName;
                return;
            }
            if (current.IndexOf(exeName, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return;
            }
            _processBox.Text = current + ", " + exeName;
        }

        private void OnSaveClicked()
        {
            string disp = (_displayNameBox.Text ?? "").Trim();
            string gameId = (_uuGameIdBox.Text ?? "").Trim();
            string procs = (_processBox.Text ?? "").Trim();

            if (string.IsNullOrEmpty(gameId))
            {
                MessageBox.Show(this, "请先搜索并选择 UU 游戏（或填写 UU 游戏 ID）。", "缺少信息", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (string.IsNullOrEmpty(procs))
            {
                MessageBox.Show(this, "请填写至少一个要监控的游戏进程名（如 cs2.exe）。", "缺少信息", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (string.IsNullOrEmpty(disp))
            {
                disp = !string.IsNullOrEmpty(_selectedUuGameName) ? _selectedUuGameName : ("游戏 " + gameId);
            }

            ResultRule.DisplayName = disp;
            ResultRule.UuGameId = gameId;
            ResultRule.UuGameName = !string.IsNullOrEmpty(_selectedUuGameName) ? _selectedUuGameName : disp;
            ResultRule.ProcessNames = procs;

            if (ResultRule.GetNormalizedProcessList().Count == 0)
            {
                MessageBox.Show(this, "进程名格式无效，请检查后重试。", "格式错误", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            DialogResult = true;
        }

        private static string SuggestProcessForGame(string gameName)
        {
            if (string.IsNullOrEmpty(gameName)) return "";
            string n = gameName.ToLowerInvariant();

            if (n.Contains("apex")) return "r5apex.exe, r5apex_dx12.exe";
            if (n.Contains("cs2") || n.Contains("cs:go") || n.Contains("counter-strike") || n.Contains("反恐精英")) return "cs2.exe";
            if (n.Contains("valorant") || n.Contains("无畏契约")) return "VALORANT-Win64-Shipping.exe";
            if (n.Contains("pubg") || n.Contains("绝地求生")) return "TslGame.exe";
            if (n.Contains("原神") || n.Contains("genshin")) return "YuanShen.exe, GenshinImpact.exe";
            if (n.Contains("英雄联盟") || n.Contains("league of legends")) return "League of Legends.exe, LeagueClientUx.exe";
            if (n.Contains("守望先锋") || n.Contains("overwatch")) return "Overwatch.exe";
            if (n.Contains("dota")) return "dota2.exe";
            if (n.Contains("彩虹六号") || n.Contains("rainbow six")) return "RainbowSix.exe, RainbowSix_Vulkan.exe";
            if (n.Contains("永劫无间") || n.Contains("naraka")) return "NarakaBladepoint.exe";
            if (n.Contains("三角洲") || n.Contains("delta force")) return "DeltaForceClient-Win64-Shipping.exe";
            if (n.Contains("漫威争锋") || n.Contains("marvel rivals")) return "Marvel-Win64-Shipping.exe";
            if (n.Contains("使命召唤") || n.Contains("call of duty")) return "cod.exe";
            if (n.Contains("鸣潮") || n.Contains("wuthering")) return "Client-Win64-Shipping.exe";
            if (n.Contains("流放之路") || n.Contains("path of exile")) return "PathOfExile.exe, PathOfExileSteam.exe";
            if (n.Contains("怪猎") || n.Contains("怪物猎人") || n.Contains("monster hunter")) return "MonsterHunterWilds.exe, MonsterHunterWorld.exe";
            if (n.Contains("逃离塔科夫") || n.Contains("tarkov")) return "EscapeFromTarkov.exe";
            if (n.Contains("终末地") || n.Contains("endfield")) return "Endfield.exe";
            if (n.Contains("明日方舟") || n.Contains("arknights")) return "Arknights.exe";
            if (n.Contains("mumu")) return "MuMuPlayer.exe, MuMuNxMain.exe";
            return "";
        }
    }
}

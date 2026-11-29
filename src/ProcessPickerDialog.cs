using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace UUAutoBoost
{
    public class RunningProcessEntry
    {
        public string ExeName { get; set; }
        public string WindowTitle { get; set; }
        public bool HasWindow { get; set; }

        public override string ToString()
        {
            if (!string.IsNullOrWhiteSpace(WindowTitle))
            {
                return string.Format("{0}.exe  —  {1}", ExeName, WindowTitle);
            }
            return string.Format("{0}.exe", ExeName);
        }
    }

    public class ProcessPickerDialog : Window
    {
        private readonly TextBox _filterBox;
        private readonly CheckBox _onlyWindowedCheck;
        private readonly ListBox _listBox;
        private List<RunningProcessEntry> _allEntries = new List<RunningProcessEntry>();

        public string SelectedExeName { get; private set; }

        public ProcessPickerDialog(Window owner)
        {
            if (owner != null && owner.IsVisible)
            {
                Owner = owner;
            }
            Title = "选择运行中的游戏进程";
            Width = 520;
            Height = 480;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            Background = UiTheme.BgWindow;
            FontFamily = UiTheme.AppFont;
            Icon = IconGenerator.CreateWindowIconSource();

            Grid root = new Grid();
            root.Margin = new Thickness(18);
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBlock header = UiTheme.CreateLabel("从当前正在运行的进程中选择（双击可直接选中）：", 13.5, UiTheme.TextPrimary, FontWeights.SemiBold);
            header.Margin = new Thickness(0, 0, 0, 10);
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            Grid filterRow = new Grid();
            filterRow.Margin = new Thickness(0, 0, 0, 10);
            filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _filterBox = UiTheme.CreateTextBox("");
            _filterBox.TextChanged += delegate { ApplyFilter(); };
            Grid.SetColumn(_filterBox, 0);
            filterRow.Children.Add(_filterBox);

            StackPanel toggleWrap = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            _onlyWindowedCheck = UiTheme.CreateToggleSwitch(true);
            _onlyWindowedCheck.Checked += delegate { ApplyFilter(); };
            _onlyWindowedCheck.Unchecked += delegate { ApplyFilter(); };
            TextBlock toggleLbl = UiTheme.CreateLabel("仅窗口程序", 12, UiTheme.TextSecondary, FontWeights.Normal);
            toggleLbl.Margin = new Thickness(6, 0, 0, 0);
            toggleWrap.Children.Add(_onlyWindowedCheck);
            toggleWrap.Children.Add(toggleLbl);
            Grid.SetColumn(toggleWrap, 1);
            filterRow.Children.Add(toggleWrap);

            Button refreshBtn = UiTheme.CreateSecondaryButton("刷新", new Thickness(12, 6, 12, 6));
            refreshBtn.Margin = new Thickness(10, 0, 0, 0);
            refreshBtn.Click += delegate { LoadProcesses(); };
            Grid.SetColumn(refreshBtn, 2);
            filterRow.Children.Add(refreshBtn);

            Grid.SetRow(filterRow, 1);
            root.Children.Add(filterRow);

            _listBox = UiTheme.CreateDarkListBox(double.NaN);
            _listBox.Height = double.NaN;
            _listBox.MouseDoubleClick += delegate
            {
                ConfirmSelection();
            };
            Grid.SetRow(_listBox, 2);
            root.Children.Add(_listBox);

            StackPanel footer = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0)
            };
            Button cancelBtn = UiTheme.CreateGhostButton("取消", new Thickness(18, 7, 18, 7));
            cancelBtn.Click += delegate { DialogResult = false; };
            Button okBtn = UiTheme.CreatePrimaryButton("选择此进程", new Thickness(18, 7, 18, 7));
            okBtn.Margin = new Thickness(10, 0, 0, 0);
            okBtn.Click += delegate { ConfirmSelection(); };

            footer.Children.Add(cancelBtn);
            footer.Children.Add(okBtn);
            Grid.SetRow(footer, 3);
            root.Children.Add(footer);

            Content = root;
            Loaded += delegate
            {
                LoadProcesses();
                _filterBox.Focus();
            };
        }

        private void LoadProcesses()
        {
            Dictionary<string, RunningProcessEntry> map = new Dictionary<string, RunningProcessEntry>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "svchost", "csrss", "smss", "wininit", "winlogon", "services", "lsass",
                "dwm", "explorer", "sihost", "taskhostw", "RuntimeBroker", "SearchHost",
                "StartMenuExperienceHost", "TextInputHost", "conhost", "dllhost", "Idle", "System"
            };

            Process[] procs = Process.GetProcesses();
            for (int i = 0; i < procs.Length; i++)
            {
                Process p = procs[i];
                try
                {
                    string name = p.ProcessName;
                    if (string.IsNullOrWhiteSpace(name) || ignored.Contains(name))
                    {
                        continue;
                    }
                    string title = "";
                    try { title = p.MainWindowTitle ?? ""; } catch { }
                    bool hasWin = !string.IsNullOrWhiteSpace(title);

                    RunningProcessEntry existing;
                    if (!map.TryGetValue(name, out existing))
                    {
                        existing = new RunningProcessEntry
                        {
                            ExeName = name,
                            WindowTitle = title,
                            HasWindow = hasWin
                        };
                        map[name] = existing;
                    }
                    else if (!existing.HasWindow && hasWin)
                    {
                        existing.WindowTitle = title;
                        existing.HasWindow = true;
                    }
                }
                catch { }
                finally
                {
                    try { p.Dispose(); } catch { }
                }
            }

            _allEntries = map.Values
                .OrderByDescending(x => x.HasWindow)
                .ThenBy(x => x.ExeName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            ApplyFilter();
        }

        private void ApplyFilter()
        {
            string kw = (_filterBox.Text ?? "").Trim().ToLowerInvariant();
            bool onlyWin = _onlyWindowedCheck.IsChecked == true;

            _listBox.Items.Clear();
            for (int i = 0; i < _allEntries.Count; i++)
            {
                RunningProcessEntry item = _allEntries[i];
                if (onlyWin && !item.HasWindow && string.IsNullOrEmpty(kw))
                {
                    continue;
                }
                if (!string.IsNullOrEmpty(kw))
                {
                    bool matchName = item.ExeName.ToLowerInvariant().Contains(kw);
                    bool matchTitle = !string.IsNullOrEmpty(item.WindowTitle) && item.WindowTitle.ToLowerInvariant().Contains(kw);
                    if (!matchName && !matchTitle)
                    {
                        continue;
                    }
                }
                _listBox.Items.Add(item);
            }

            if (_listBox.Items.Count > 0)
            {
                _listBox.SelectedIndex = 0;
            }
        }

        private void ConfirmSelection()
        {
            RunningProcessEntry entry = _listBox.SelectedItem as RunningProcessEntry;
            if (entry == null)
            {
                MessageBox.Show(this, "请先在列表中选择一个进程。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            SelectedExeName = entry.ExeName + ".exe";
            DialogResult = true;
        }
    }
}

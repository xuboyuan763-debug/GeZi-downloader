// GeZi —— 多网盘下载器 (Multi-cloud downloader)
// Copyright (C) 2026  Yi Yuan
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU Affero General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU Affero General Public License for more details.
//
// You should have received a copy of the GNU Affero General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/agpl-3.0>.

using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using GeZi.Mobile.Services;

namespace GeZi.Mobile.ViewModels
{
    /// <summary>
    /// 壳视图模型：底部四个页签 + 顶部提示条 + 侧栏式状态。
    /// <para>
    /// 桌面端是一窗口多区域（标题栏 / 侧栏 / 主区 / 日志区 / 灵动岛）；6 寸屏放不下，
    /// 这里按**移动端惯用结构**重排：顶部一条灵岛式提示（对应桌面端 <c>MainWindow.Island</c> 的
    /// 「解析/入队/登录结果不打断当前操作」那套语义），中间是当前页，底部四个页签。
    /// </para>
    /// </summary>
    public sealed class ShellViewModel : ObservableObject
    {
        private int _tab;
        private string _toast = "";
        private bool _toastVisible;
        private int _toastToken;
        private string _startupError = "";
        private double _viewportWidth = 400;
        private MobileTask _selectedTask;

        public ShellViewModel(MobilePaths paths, MobileSettings settings, AccountVault vault,
            PanSession session, LogHub log)
        {
            Paths = paths;
            Settings = settings;
            Vault = vault;
            Session = session;
            Log = log;

            Center = new DownloadCenter(vault, session, paths) { Settings = settings };

            Parse = new ParseViewModel(session, vault, Center, log, ShowToast);
            Accounts = new AccountsViewModel(session, vault, log);
            SettingsVm = new SettingsViewModel(settings, paths, log);
            LogLines = new ObservableCollection<string>();

            foreach (var line in log.Entries)
                LogLines.Add(line);
            log.Appended += line => Dispatcher.UIThread.Post(() =>
            {
                LogLines.Add(line);
                while (LogLines.Count > 300)
                    LogLines.RemoveAt(0);
            });

            SwitchCommand = new RelayCommand<int>(Switch);
            Tab0 = new RelayCommand(() => Switch(0));
            Tab1 = new RelayCommand(() => Switch(1));
            Tab2 = new RelayCommand(() => Switch(2));
            Tab3 = new RelayCommand(() => Switch(3));
            Tab4 = new RelayCommand(() => Switch(4));

            Center.Tasks.CollectionChanged += (s, e) =>
            {
                Raise("TaskCountText");
                Raise("HasTasks");
            };
            Center.Changed += () =>
            {
                Raise("TaskCountText");
                Raise("RunningCountText");
            };
        }

        public MobilePaths Paths { get; private set; }
        public MobileSettings Settings { get; private set; }
        public AccountVault Vault { get; private set; }
        public PanSession Session { get; private set; }
        public LogHub Log { get; private set; }
        public DownloadCenter Center { get; private set; }

        public ParseViewModel Parse { get; private set; }
        public AccountsViewModel Accounts { get; private set; }
        public SettingsViewModel SettingsVm { get; private set; }
        public ObservableCollection<string> LogLines { get; private set; }

        public RelayCommand<int> SwitchCommand { get; private set; }
        public RelayCommand Tab0 { get; private set; }
        public RelayCommand Tab1 { get; private set; }
        public RelayCommand Tab2 { get; private set; }
        public RelayCommand Tab3 { get; private set; }
        public RelayCommand Tab4 { get; private set; }

        /// <summary>当前页签：0 解析 / 1 任务 / 2 账号 / 3 设置 / 4 日志。</summary>
        public int Tab
        {
            get { return _tab; }
            set
            {
                if (Set(ref _tab, value))
                {
                    Raise("IsParse");
                    Raise("IsTasks");
                    Raise("IsAccounts");
                    Raise("IsSettings");
                    Raise("IsLogs");
                }
            }
        }

        public bool IsParse { get { return _tab == 0; } }
        public bool IsTasks { get { return _tab == 1; } }
        public bool IsAccounts { get { return _tab == 2; } }
        public bool IsSettings { get { return _tab == 3; } }
        public bool IsLogs { get { return _tab == 4; } }

        /// <summary>
        /// 当前可用宽度（DIP，由 MainView 在尺寸变化时推过来）。
        /// 平板适配的全部判断都基于它，**不看设备型号、不看 inches**：
        /// 同一台平板横屏/竖屏、分屏多任务时宽度差别很大，按型号判断一定会错。
        /// </summary>
        public double ViewportWidth { get { return _viewportWidth; } }

        /// <summary>
        /// 是否走平板布局（≥ 720 DIP 就当平板）。
        /// 720 的来历：iPad 竖屏 768pt、Android 平板常见 800dp、折叠屏展开约 700–900dp，
        /// 取 720 能把「手机横屏（约 800×360）」之外的大屏设备都归进来，
        /// 同时不会把普通手机横屏误判成平板（横屏手机高度只有 ~360，仍是手机版式的体验）。
        /// </summary>
        public bool IsTablet { get { return _viewportWidth >= 720; } }

        /// <summary>由视图层在 SizeChanged 时调用；值没变就直接返回，避免无谓重排。</summary>
        public void SetViewport(double width)
        {
            if (width <= 0 || Math.Abs(width - _viewportWidth) < 1)
                return;
            _viewportWidth = width;
            Raise("ViewportWidth");
            Raise("IsTablet");
            if (Parse != null)
                Parse.IsTablet = IsTablet;
            if (Accounts != null)
                Accounts.Columns = IsTablet ? 2 : 1;
            if (SettingsVm != null)
                SettingsVm.Columns = IsTablet ? 2 : 1;
        }

        /// <summary>任务页选中的那一行（平板右栏显示详情用）。</summary>
        public MobileTask SelectedTask
        {
            get { return _selectedTask; }
            set
            {
                if (Set(ref _selectedTask, value))
                    Raise("HasSelectedTask");
            }
        }

        public bool HasSelectedTask { get { return _selectedTask != null; } }

        public bool HasTasks { get { return Center.Tasks.Count > 0; } }

        public string TaskCountText { get { return Center.Tasks.Count == 0 ? "暂无任务" : Center.Tasks.Count + " 个任务"; } }

        public string RunningCountText
        {
            get
            {
                int running = Center.Tasks.Count(t => t.State == MobileTaskState.Running);
                int queued = Center.Tasks.Count(t => t.State == MobileTaskState.Queued);
                return running == 0 ? (queued > 0 ? "排队 " + queued : "") : running + " 个在下载";
            }
        }

        /// <summary>
        /// 启动期降级/异常摘要（空 = 一切正常）。
        /// 界面上是一条红色横幅：手机上拿不到 logcat，这条横幅就是用户唯一能截给我们的现场。
        /// </summary>
        public string StartupError
        {
            get { return _startupError; }
            set
            {
                if (Set(ref _startupError, value))
                    Raise("HasStartupError");
            }
        }

        public bool HasStartupError { get { return !string.IsNullOrEmpty(_startupError); } }

        /// <summary>顶部提示条文字（对应桌面端灵动岛）。</summary>
        public string Toast
        {
            get { return _toast; }
            set { Set(ref _toast, value); }
        }

        public bool ToastVisible
        {
            get { return _toastVisible; }
            set { Set(ref _toastVisible, value); }
        }

        private void Switch(int tab)
        {
            Tab = tab;
        }

        /// <summary>灵岛式提示：3 秒自动收起，不打断当前操作。</summary>
        public void ShowToast(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;

            int token = ++_toastToken;
            Dispatcher.UIThread.Post(() =>
            {
                Toast = text;
                ToastVisible = true;
            });

            Task.Delay(3000).ContinueWith(_ =>
            {
                // 后来者优先：期间又弹了一条，就别把新的那条收掉。
                if (token != _toastToken)
                    return;
                Dispatcher.UIThread.Post(() => ToastVisible = false);
            });
        }
    }
}
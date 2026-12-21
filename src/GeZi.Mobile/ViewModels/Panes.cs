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
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GeZi.Core.Api;
using GeZi.Core.Models;
using GeZi.Core.Support;
using GeZi.Mobile.Services;
using GeZi.Providers;
using GeZi.Providers.Aliyun;
using GeZi.Providers.Shared;
using GeZi.Providers.Uc;
using GeZi.Providers.Xunlei;

namespace GeZi.Mobile.ViewModels
{
    /// <summary>分享列表里的一行（文件或目录）。</summary>
    public sealed class ShareRow : ObservableObject
    {
        private bool _selected;

        public PanFileEntry Entry { get; set; }
        public string Name { get { return Entry != null ? Entry.Name : ""; } }
        public bool IsDir { get { return Entry != null && Entry.IsDir; } }
        public string Fid { get { return Entry != null ? Entry.Fid : ""; } }
        public long Size { get { return Entry != null ? Entry.Size : 0; } }
        public bool HasDirectUrl { get { return Entry != null && !string.IsNullOrEmpty(Entry.DirectUrl); } }

        public string SizeText
        {
            get
            {
                if (IsDir) return "目录";
                if (HasDirectUrl) return Util.FormatSize(Size) + " · 分享自带直链";
                return Util.FormatSize(Size);
            }
        }

        public string Icon
        {
            get
            {
                if (IsDir) return "📁";
                string n = (Name ?? "").ToLowerInvariant();
                if (n.EndsWith(".mp4") || n.EndsWith(".mkv") || n.EndsWith(".avi") || n.EndsWith(".mov")) return "🎬";
                if (n.EndsWith(".mp3") || n.EndsWith(".flac") || n.EndsWith(".m4a")) return "🎵";
                if (n.EndsWith(".zip") || n.EndsWith(".rar") || n.EndsWith(".7z")) return "🗜";
                if (n.EndsWith(".jpg") || n.EndsWith(".png") || n.EndsWith(".webp")) return "🖼";
                return "📄";
            }
        }

        public bool IsSelected
        {
            get { return _selected; }
            set { Set(ref _selected, value); }
        }
    }

    /// <summary>
    /// 分享解析页（对应桌面端主界面「粘贴链接 → 解析 → 勾选文件 → 下载」这条主链）。
    /// <para>
    /// 与桌面端的差异（都是平台导致的，不是省功能）：
    /// </para>
    /// <list type="bullet">
    /// <item>不做拖拽/剪贴板图片识别（手机上没有拖拽；二维码识别在「识别二维码」按钮里单独给）</item>
    /// <item>不做「我的网盘」浏览（桌面端那套目录树在 6 寸屏上没有可用性，
    /// 手机上的主用法就是「别人给的分享链接 → 下下来」）</item>
    /// <item>目录逐级进入用返回栈，不做侧边树</item>
    /// </list>
    /// </summary>
    public sealed class ParseViewModel : ObservableObject
    {
        private readonly PanSession _session;
        private readonly AccountVault _vault;
        private readonly DownloadCenter _center;
        private readonly LogHub _log;
        private readonly Action<string> _toast;

        private string _link = "";
        private string _passcode = "";
        private bool _busy;
        private string _status = "复制分享链接，粘到这里 → 解析";
        private string _title = "";
        private PanShareRef _share;
        private string _fid = "0";
        private readonly Stack<KeyValuePair<string, string>> _stack = new Stack<KeyValuePair<string, string>>();
        private bool _isTablet;

        public ParseViewModel(PanSession session, AccountVault vault, DownloadCenter center,
            LogHub log, Action<string> toast)
        {
            _session = session;
            _vault = vault;
            _center = center;
            _log = log;
            _toast = toast;
            Items = new ObservableCollection<ShareRow>();

            ParseCommand = new AsyncCommand(ParseAsync, null, OnError);
            DownloadCommand = new AsyncCommand(() => DownloadAsync(false), () => HasSelection, OnError);
            DownloadAllCommand = new AsyncCommand(() => DownloadAsync(true), () => Items.Count > 0, OnError);
            UpCommand = new AsyncCommand(UpAsync, () => _stack.Count > 0, OnError);
            PasteCommand = new AsyncCommand(PasteAsync, null, OnError);
            ScanQrCommand = new AsyncCommand(ScanQrAsync, null, OnError);
        }

        public ObservableCollection<ShareRow> Items { get; private set; }

        /// <summary>平板布局开关（由主壳按可用宽度推送，页面自己不去量尺寸）。</summary>
        public bool IsTablet
        {
            get { return _isTablet; }
            set { Set(ref _isTablet, value); }
        }

        public AsyncCommand ParseCommand { get; private set; }
        public AsyncCommand DownloadCommand { get; private set; }
        public AsyncCommand DownloadAllCommand { get; private set; }
        public AsyncCommand UpCommand { get; private set; }
        public AsyncCommand PasteCommand { get; private set; }

        /// <summary>
        /// 从相册/文件里挑一张二维码图片并识别（桌面端的「二维码识别」功能）。
        /// 平台层注入：返回图片的本地路径；用户取消返回 null。
        /// </summary>
        public Func<System.Threading.Tasks.Task<string>> QRCodePicker { get; set; }

        public AsyncCommand ScanQrCommand { get; private set; }

        /// <summary>
        /// 平台层注入：从系统剪贴板取文本（Android 10+ 只允许前台应用读）。
        /// <para>
        /// ⚠️ 必须是异步的：Avalonia 的剪贴板读取要回到 UI 线程完成，
        /// 在 UI 线程上 `.Result` 等它 = 自己等自己（死锁，界面直接卡死）。
        /// </para>
        /// </summary>
        public Func<System.Threading.Tasks.Task<string>> ClipboardReader { get; set; }

        public string Link
        {
            get { return _link; }
            set { Set(ref _link, value); }
        }

        public string Passcode
        {
            get { return _passcode; }
            set { Set(ref _passcode, value); }
        }

        public bool IsBusy
        {
            get { return _busy; }
            set { if (Set(ref _busy, value)) { ParseCommand.RaiseCanExecuteChanged(); } }
        }

        public string Status
        {
            get { return _status; }
            set { Set(ref _status, value); }
        }

        /// <summary>当前分享的标题行（网盘名 + 分享 ID + 提取码状态）。</summary>
        public string Title
        {
            get { return _title; }
            set { Set(ref _title, value); }
        }

        public bool HasSelection
        {
            get { return Items.Any(i => i.IsSelected && !i.IsDir); }
        }

        private void OnError(Exception ex)
        {
            IsBusy = false;
            Status = "出错：" + ex.Message;
            _log.Warn("解析/下载出错：" + ex.Message);
        }

        private async Task PasteAsync()
        {
            try
            {
                string text = ClipboardReader != null ? await ClipboardReader().ConfigureAwait(true) : null;
                if (string.IsNullOrWhiteSpace(text))
                {
                    Status = "剪贴板里没有文字（Android 10+ 只允许前台应用读剪贴板）";
                    return;
                }
                Link = text.Trim();
                Status = "已粘贴，点「解析」";
            }
            catch (Exception ex)
            {
                Status = "读剪贴板失败：" + ex.Message;
            }
        }

        /// <summary>识别二维码图片 → 把结果填进链接框（不自动解析，让用户先看一眼）。</summary>
        private async Task ScanQrAsync()
        {
            if (QRCodePicker == null)
            {
                Status = "当前平台没有接入图片选择";
                return;
            }

            string path = await QRCodePicker().ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(path))
                return;

            Status = "正在识别二维码…";
            try
            {
                var result = GeZi.Providers.Qr.QrDecoder.DecodeFile(path);
                if (result == null || !result.Ok)
                {
                    Status = "没识别出内容：" + (result != null ? result.Error : "未知原因");
                    _log.Warn("二维码识别失败：" + (result != null ? result.Error : "未知原因"));
                    return;
                }

                Link = result.Text;
                Status = "已识别（" + (result.Format ?? "QR") + " / 第 " + (result.Attempt ?? "1") + " 轮）：" + result.Text;
                _log.Info("二维码识别成功：" + (result.Format ?? "QR") + "，第 " + (result.Attempt ?? "1") + " 轮");
            }
            catch (Exception ex)
            {
                Status = "识别出错：" + ex.Message;
            }
        }

        private async Task ParseAsync()
        {
            string text = (_link ?? "").Trim();
            if (string.IsNullOrEmpty(text))
            {
                Status = "先粘贴一条分享链接";
                return;
            }

            // 提取码单独填了的话，拼进文本让 PanUrlParser 一起认（它本来就支持整段文案）。
            if (!string.IsNullOrWhiteSpace(_passcode))
                text = text + " 提取码：" + _passcode.Trim();

            var share = PanUrlParser.Parse(text);
            if (share == null)
            {
                Status = "这不是能识别的分享链接（支持夸克 / UC / 阿里云盘 / 迅雷云盘）";
                return;
            }

            IsBusy = true;
            Status = "正在打开分享…";
            try
            {
                var provider = _session.Provider(share.Kind);
                if (!provider.IsLoggedIn)
                {
                    Status = PanUrlParser.DisplayNameOf(share.Kind) + " 还没登录，请先去「账号」页填 Cookie";
                    return;
                }

                _share = share;
                _fid = string.IsNullOrEmpty(share.StartFid) ? "0" : share.StartFid;
                _stack.Clear();

                var list = await provider.ListShareAsync(share, _fid, CancellationToken.None)
                    .ConfigureAwait(true);

                Items.Clear();
                foreach (var e in list)
                    Items.Add(new ShareRow { Entry = e });

                Title = PanUrlParser.DisplayNameOf(share.Kind) + " · 分享 " + share.ShareId
                    + (share.HasPasscode ? " · 提取码 " + share.Passcode : "");
                Status = list.Count == 0 ? "这个分享里没有文件" : "共 " + list.Count + " 项";
                _log.Info("解析成功：" + Title + "，" + list.Count + " 项");
                DownloadCommand.RaiseCanExecuteChanged();
                DownloadAllCommand.RaiseCanExecuteChanged();
            }
            catch (Exception ex)
            {
                Status = "解析失败：" + ex.Message;
                _log.Warn("解析失败：" + ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task UpAsync()
        {
            if (_stack.Count == 0)
                return;
            var up = _stack.Pop();
            _fid = up.Key;
            await LoadDirAsync(up.Key).ConfigureAwait(true);
        }

        private async Task LoadDirAsync(string fid)
        {
            if (_share == null)
                return;
            IsBusy = true;
            try
            {
                var provider = _session.Provider(_share.Kind);
                var list = await provider.ListShareAsync(_share, fid, CancellationToken.None).ConfigureAwait(true);
                Items.Clear();
                foreach (var e in list)
                    Items.Add(new ShareRow { Entry = e });
                Status = list.Count == 0 ? "空目录" : "共 " + list.Count + " 项";
            }
            catch (Exception ex)
            {
                Status = "打开目录失败：" + ex.Message;
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>点一行：目录 → 进入；文件 → 切勾选。</summary>
        public async Task OpenRowAsync(ShareRow row)
        {
            if (row == null || row.Entry == null)
                return;

            if (row.IsDir)
            {
                _stack.Push(new KeyValuePair<string, string>(_fid, row.Name));
                _fid = row.Fid;
                await LoadDirAsync(row.Fid).ConfigureAwait(true);
                UpCommand.RaiseCanExecuteChanged();
                return;
            }

            row.IsSelected = !row.IsSelected;
            DownloadCommand.RaiseCanExecuteChanged();
        }

        private async Task DownloadAsync(bool all)
        {
            if (_share == null)
            {
                Status = "先解析一条分享链接";
                return;
            }

            var rows = Items.Where(i => !i.IsDir && (all || i.IsSelected)).ToList();
            var files = rows.Select(r => r.Entry).ToList();
            if (files.Count == 0)
            {
                Status = "没有勾选任何文件";
                return;
            }

            IsBusy = true;
            Status = "正在取直链（" + files.Count + " 个文件）…";
            try
            {
                var provider = _session.Provider(_share.Kind);
                var links = await provider.GetShareDownloadLinksAsync(_share, files, CancellationToken.None)
                    .ConfigureAwait(true);

                if (links == null || links.Count == 0)
                {
                    Status = "这条分享没取到可用的直链";
                    return;
                }

                _center.Enqueue(links, _share.Kind, true);
                Status = "已加入下载队列：" + links.Count + " 个文件";
                _toast("已开始下载 " + links.Count + " 个文件");
                _log.Info("取链成功 " + links.Count + "/" + files.Count + "，已入队");
                foreach (var r in rows)
                    r.IsSelected = false;
                DownloadCommand.RaiseCanExecuteChanged();
            }
            catch (Exception ex)
            {
                Status = "取链失败：" + ex.Message;
                _log.Warn("取链失败：" + ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }
    }

    /// <summary>账号页里的一张网盘卡片。</summary>
    public sealed class PanAccountRow : ObservableObject
    {
        private string _nick = "";
        private string _state = "未登录";
        private string _input = "";
        private string _nick2 = "";

        public PanKind Kind { get; set; }
        public string DisplayName { get; set; }

        /// <summary>输入框的提示文字（每家要的东西不一样）。</summary>
        public string Placeholder { get; set; }

        /// <summary>怎么拿到这段凭据的一句话说明（手机上没法内嵌浏览器，只能手工取）。</summary>
        public string Help { get; set; }

        public string Nick
        {
            get { return _nick; }
            set { Set(ref _nick, value); }
        }

        public string State
        {
            get { return _state; }
            set { if (Set(ref _state, value)) { Raise("LoggedIn"); } }
        }

        public bool LoggedIn
        {
            get { return _state == "已登录" || _state == "需续期"; }
        }

        public string Input
        {
            get { return _input; }
            set { Set(ref _input, value); }
        }

        public string Extra { get; set; } = "";

        public string Hint
        {
            get { return string.IsNullOrEmpty(_nick) ? "" : _nick; }
            set { Set(ref _nick2, value); Raise("Hint"); }
        }

        public AsyncCommand SaveCommand { get; set; }
        public AsyncCommand ValidateCommand { get; set; }
        public RelayCommand LogoutCommand { get; set; }

        /// <summary>内嵌网页登录（平台层提供；没有就隐藏按钮）。</summary>
        public AsyncCommand WebLoginCommand { get; set; }

        public bool CanWebLogin { get { return AppHooks.HasWebLogin; } }
    }

    /// <summary>
    /// 账号页：四家网盘各一张卡片。
    /// <para>
    /// 🚨 登录方式与桌面端**不同，且这是 Android 上的必然结果**：
    /// 桌面端用内嵌 WebView2 打开网盘网页 → 读 Cookie（UC/阿里/迅雷都这么登）；
    /// Android 上没法在进程内拿到别家 App/浏览器的 Cookie（系统沙箱），
    /// 也没有可用的 WebView2 运行时。所以手机端的登录通道是：
    /// </para>
    /// <list type="number">
    /// <item>粘贴 Cookie / token（主通道，四家都支持）</item>
    /// <item>扫码登录（夸克）：手机就在手上，「扫自己屏幕」没有意义，故不做</item>
    /// </list>
    /// <para>
    /// 剪贴板读取由平台层注入（<see cref="ClipboardReader"/>），用户在浏览器里登录后
    /// 复制 Cookie 再回来粘贴即可。
    /// </para>
    /// </summary>
    public sealed class AccountsViewModel : ObservableObject
    {
        private readonly PanSession _session;
        private readonly AccountVault _vault;
        private readonly LogHub _log;
        private string _status = "";
        private int _columns = 1;

        public AccountsViewModel(PanSession session, AccountVault vault, LogHub log)
        {
            _session = session;
            _vault = vault;
            _log = log;
            Rows = new ObservableCollection<PanAccountRow>();
            Build();
        }

        public ObservableCollection<PanAccountRow> Rows { get; private set; }

        /// <summary>卡片列数：手机 1 列、平板 2 列（由主壳按可用宽度推送）。</summary>
        public int Columns
        {
            get { return _columns; }
            set { Set(ref _columns, Math.Max(1, value)); }
        }

        /// <summary>剪贴板读取（异步，理由同 <see cref="ParseViewModel.ClipboardReader"/>）。</summary>
        public Func<System.Threading.Tasks.Task<string>> ClipboardReader { get; set; }

        public string Status
        {
            get { return _status; }
            set { Set(ref _status, value); }
        }

        private void Build()
        {
            Rows.Clear();
            foreach (var kind in PanProviderRegistry.All)
            {
                var a = _vault.Get(kind);
                var row = new PanAccountRow
                {
                    Kind = kind,
                    DisplayName = PanUrlParser.DisplayNameOf(kind),
                    Nick = a.Nick ?? "",
                    State = a.LoggedIn ? "已登录" : "未登录",
                };

                switch (kind)
                {
                    case PanKind.Quark:
                        row.Placeholder = "备用：手动粘贴 Cookie 串";
                        row.Help = "点「网页登录」→ 在页面里登录 → 回到本页点「完成」，"
                                 + "自动读取 __puus（手机上没有 F12，不需要手动找）。";
                        break;
                    case PanKind.Uc:
                        row.Placeholder = "备用：手动粘贴 Cookie 串";
                        row.Help = "点「网页登录」→ 登录 drive.uc.cn → 点「完成」，自动读取 __puus。"
                                 + "登录态在 Cookie 里，不需要翻请求头。";
                        break;
                    case PanKind.Aliyun:
                        row.Placeholder = "备用：手动粘贴 refresh_token / access_token";
                        row.Help = "点「网页登录」→ 等页面进到自己的网盘（能看到文件列表）→ 点「完成」。"
                                 + "阿里把 token 放在页面存储里，会自动取出来（refresh 优先，否则 2 小时有效的 access）。";
                        break;
                    case PanKind.Xunlei:
                        row.Placeholder = "备用：手动粘贴 pan_token";
                        row.Help = "点「网页登录」→ 登录 pan.xunlei.com → 点「完成」，"
                                 + "自动取 pan_token 与 deviceid（设备标识必须与签发 token 的那台一致）。";
                        break;
                }

                row.SaveCommand = new AsyncCommand(() => SaveAsync(row), null, ex => Status = "保存失败：" + ex.Message);
                row.WebLoginCommand = new AsyncCommand(() => WebLoginAsync(row), () => row.CanWebLogin,
                    ex => Status = "网页登录失败：" + ex.Message);
                row.ValidateCommand = new AsyncCommand(() => ValidateAsync(row), null, ex => Status = "校验失败：" + ex.Message);
                row.LogoutCommand = new RelayCommand(() => Logout(row));
                Rows.Add(row);
            }
        }

        /// <summary>
        /// 内嵌网页登录：打开系统 WebView 让用户在自己熟悉的网页里登录，
        /// 完成后由平台层用 CookieManager 把 Cookie 取回来，写进同一个档案通道。
        /// </summary>
        private async Task WebLoginAsync(PanAccountRow row)
        {
            if (!AppHooks.HasWebLogin)
            {
                Status = "当前平台不支持内嵌登录，请用粘贴通道";
                return;
            }

            Status = "正在打开 " + row.DisplayName + " 登录页…";
            try
            {
                var result = await AppHooks.WebLogin(row.Kind).ConfigureAwait(true);
                if (result == null || result.IsEmpty)
                {
                    Status = "已取消网页登录（没有抓到登录态）";
                    return;
                }

                var cred = LoginCredentialExtractor.Extract(row.Kind, result);
                if (!cred.HasAny)
                {
                    Status = row.DisplayName + "：" + cred.Note;
                    _log.Warn("网页登录未取到可用凭据：" + cred.Note);
                    return;
                }

                // 直接写档案（不再经过「输入框 → 保存」那条手工路，避免把整串 Cookie
                // 塞进 token 字段这种错配）。
                var a = _vault.Get(row.Kind);
                a.Kind = row.Kind;

                if (!string.IsNullOrEmpty(cred.Cookie))
                {
                    if (row.Kind == PanKind.Quark || row.Kind == PanKind.Uc)
                        a.Cookie = cred.Cookie;
                }
                if (!string.IsNullOrEmpty(cred.RefreshToken)) a.RefreshToken = cred.RefreshToken;
                if (!string.IsNullOrEmpty(cred.AccessToken)) a.AccessToken = cred.AccessToken;
                if (!string.IsNullOrEmpty(cred.PanToken)) a.PanToken = cred.PanToken;
                if (!string.IsNullOrEmpty(cred.DeviceId)) a.DeviceId = cred.DeviceId;
                if (!string.IsNullOrEmpty(cred.CaptchaToken)) a.CaptchaToken = cred.CaptchaToken;

                _vault.Set(row.Kind, a);
                _session.Invalidate(row.Kind);
                row.Input = "";

                Status = row.DisplayName + "：" + cred.Note + "，正在校验…";
                _log.Info("网页登录：" + row.DisplayName + " → " + cred.Note);
                await ValidateAsync(row).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Status = "网页登录出错：" + ex.Message;
            }
        }

        private async Task SaveAsync(PanAccountRow row)
        {
            string input = (row.Input ?? "").Trim();
            if (string.IsNullOrEmpty(input))
            {
                Status = "先把 " + row.DisplayName + " 的凭据粘进输入框";
                return;
            }

            var a = _vault.Get(row.Kind);
            a.Kind = row.Kind;

            if (row.Kind == PanKind.Quark || row.Kind == PanKind.Uc)
                a.Cookie = input;
            else if (row.Kind == PanKind.Aliyun)
            {
                if (input.StartsWith("rt_", StringComparison.OrdinalIgnoreCase) || input.Length > 120)
                    a.RefreshToken = input;
                else
                    a.AccessToken = input;
            }
            else
                a.PanToken = input;

            _vault.Set(row.Kind, a);
            _session.Invalidate(row.Kind);
            row.Input = "";
            Status = row.DisplayName + " 凭据已保存，正在校验…";
            _log.Info("账号：" + row.DisplayName + " 凭据已保存");
            await ValidateAsync(row).ConfigureAwait(true);
        }

        private async Task ValidateAsync(PanAccountRow row)
        {
            try
            {
                var provider = _session.Provider(row.Kind);
                string nick = null;
                bool ok = false;

                // 四家的 ValidateAsync 都在具体客户端上（不在 IPanProvider 上，
                // 因为桌面端只有「登录窗口」需要它）。这里逐个类型调用，不引入反射。
                if (provider is GeZi.Providers.Quark.QuarkProviderAdapter q)
                {
                    var r = await q.ValidateAsync(CancellationToken.None).ConfigureAwait(true);
                    ok = r.ok; nick = r.nick;
                }
                else if (provider is UcDriveClient uc)
                {
                    var r = await uc.ValidateAsync(CancellationToken.None).ConfigureAwait(true);
                    ok = r.ok; nick = r.nick;
                }
                else if (provider is AliyunClient ali)
                {
                    var r = await ali.ValidateAsync(CancellationToken.None).ConfigureAwait(true);
                    ok = r.ok; nick = r.nick;
                }
                else if (provider is XunleiClient xl)
                {
                    var r = await xl.ValidateAsync(CancellationToken.None).ConfigureAwait(true);
                    ok = r.ok; nick = r.nick;
                }
                else
                {
                    ok = provider.IsLoggedIn;
                    nick = provider.AccountName;
                }

                var a = _vault.Get(row.Kind);
                a.LoggedIn = ok && (provider.IsLoggedIn || !string.IsNullOrEmpty(nick));
                a.Nick = nick ?? provider.AccountName ?? "";
                a.AccountId = provider.AccountId ?? "";
                _vault.Set(row.Kind, a);

                row.Nick = a.Nick;
                row.State = a.LoggedIn ? "已登录" : "未登录";
                Status = row.DisplayName + (a.LoggedIn ? " 登录态有效：" + a.Nick : " 登录态无效，请重新取 Cookie");
                _log.Info("账号校验：" + row.DisplayName + " → " + (a.LoggedIn ? "有效 " + a.Nick : "无效"));
            }
            catch (Exception ex)
            {
                row.State = "未登录";
                Status = row.DisplayName + " 校验出错：" + ex.Message;
                _log.Warn("账号校验出错：" + row.DisplayName + " — " + ex.Message);
            }
        }

        private void Logout(PanAccountRow row)
        {
            _vault.Clear(row.Kind);
            _session.Invalidate(row.Kind);
            row.Nick = "";
            row.State = "未登录";
            Status = row.DisplayName + " 已退出登录（档案已删除）";
        }

        public async Task PasteIntoAsync(PanAccountRow row)
        {
            try
            {
                string text = ClipboardReader != null ? await ClipboardReader().ConfigureAwait(true) : null;
                if (string.IsNullOrWhiteSpace(text))
                {
                    Status = "剪贴板里没有文字";
                    return;
                }
                row.Input = text.Trim();
                Status = "已粘贴到 " + row.DisplayName + "，点「保存并校验」";
            }
            catch (Exception ex)
            {
                Status = "读剪贴板失败：" + ex.Message;
            }
        }
    }

    /// <summary>设置页（对应桌面端「设置」里的移动端有意义的那一部分）。</summary>
    public sealed class SettingsViewModel : ObservableObject
    {
        private readonly MobileSettings _settings;
        private readonly MobilePaths _paths;
        private readonly LogHub _log;
        private string _status = "";
        private int _columns = 1;

        public SettingsViewModel(MobileSettings settings, MobilePaths paths, LogHub log)
        {
            _settings = settings;
            _paths = paths;
            _log = log;
            SaveCommand = new RelayCommand(Save);
            TlsProbeCommand = new AsyncCommand(ProbeTlsAsync, null, ex => Status = "自检出错：" + ex.Message);
        }

        public RelayCommand SaveCommand { get; private set; }

        /// <summary>
        /// TLS 通道自检：对三家关键 API 主机各做一次真实握手，报出协议/套件/ALPN。
        /// Android 的 TLS 栈与桌面端（OpenSSL 3.5.7）完全不同，能不能过网盘那道
        /// 「ClientHello 指纹过滤」只能实测 —— 这个按钮就是那台「测量仪」。
        /// </summary>
        public AsyncCommand TlsProbeCommand { get; private set; }

        private async Task ProbeTlsAsync()
        {
            Status = "正在做 TLS 握手自检（最多 45 秒）…";
            try
            {
                var lines = await Task.Run(() => new[]
                {
                    GeZi.Core.Support.OpenSslTls.Probe("pan.quark.cn"),
                    GeZi.Core.Support.OpenSslTls.Probe("pc-api.uc.cn"),
                    GeZi.Core.Support.OpenSslTls.Probe("www.alipan.com"),
                }).ConfigureAwait(true);

                Status = string.Join("\n", lines);
                foreach (var l in lines)
                    _log.Info("[TLS 自检] " + l);
            }
            catch (Exception ex)
            {
                Status = "自检失败：" + ex.Message;
            }
        }

        /// <summary>分组列数：手机 1 列、平板 2 列。</summary>
        public int Columns
        {
            get { return _columns; }
            set { Set(ref _columns, Math.Max(1, value)); }
        }

        public IReadOnlyList<string> TierOptions { get; } = new[] { "标准（32 分片）", "输出（64 分片）", "超载（128 分片）" };
        public IReadOnlyList<string> SpeedOptions { get; } = new[] { "不限速", "2 MB/s", "5 MB/s", "10 MB/s" };
        public IReadOnlyList<string> ThemeOptions { get; } = new[] { "跟随系统", "浅色", "深色" };

        public int TierIndex
        {
            get { return (int)_settings.Tier; }
            set
            {
                _settings.Tier = (ThreadsTier)Math.Max(0, Math.Min(2, value));
                Raise("TierIndex");
                Raise("ThreadsText");
            }
        }

        public string ThreadsText
        {
            get { return "当前每文件 " + _settings.Threads + " 条连接"; }
        }

        public int SpeedIndex
        {
            get
            {
                long v = _settings.MaxTotalSpeedBytes;
                if (v <= 0) return 0;
                if (v <= 2L * 1024 * 1024) return 1;
                if (v <= 5L * 1024 * 1024) return 2;
                return 3;
            }
            set
            {
                switch (value)
                {
                    case 1: _settings.MaxTotalSpeedBytes = 2L * 1024 * 1024; break;
                    case 2: _settings.MaxTotalSpeedBytes = 5L * 1024 * 1024; break;
                    case 3: _settings.MaxTotalSpeedBytes = 10L * 1024 * 1024; break;
                    default: _settings.MaxTotalSpeedBytes = 0; break;
                }
                Raise("SpeedIndex");
            }
        }

        public int ParallelFiles
        {
            get { return _settings.ParallelFiles; }
            set
            {
                _settings.ParallelFiles = Math.Max(1, Math.Min(6, value));
                Raise("ParallelFiles");
            }
        }

        public bool StrictVerify
        {
            get { return _settings.StrictVerify; }
            set { _settings.StrictVerify = value; Raise("StrictVerify"); }
        }

        public int ThemeIndex
        {
            get
            {
                if (string.Equals(_settings.Theme, "Light", StringComparison.OrdinalIgnoreCase)) return 1;
                if (string.Equals(_settings.Theme, "Dark", StringComparison.OrdinalIgnoreCase)) return 2;
                return 0;
            }
            set
            {
                _settings.Theme = value == 1 ? "Light" : value == 2 ? "Dark" : "System";
                Raise("ThemeIndex");
                try
                {
                    if (Avalonia.Application.Current != null)
                    {
                        Avalonia.Application.Current.RequestedThemeVariant = _settings.Theme == "Light"
                            ? Avalonia.Styling.ThemeVariant.Light
                            : _settings.Theme == "Dark"
                                ? Avalonia.Styling.ThemeVariant.Dark
                                : Avalonia.Styling.ThemeVariant.Default;
                    }
                }
                catch { }
            }
        }

        public string DownloadDir
        {
            get { return _paths.DownloadDir; }
        }

        public string Status
        {
            get { return _status; }
            set { Set(ref _status, value); }
        }

        private void Save()
        {
            _settings.DownloadDir = _paths.DownloadDir;
            _settings.Save(_paths);
            Status = "设置已保存";
            _log.Info("设置已保存：分片 " + _settings.Threads + "，并发文件 " + _settings.ParallelFiles
                + "，限速 " + (_settings.MaxTotalSpeedBytes <= 0 ? "不限" : Util.FormatSize(_settings.MaxTotalSpeedBytes) + "/s")
                + "，主题 " + _settings.Theme);
        }

        /// <summary>平台层注入：改下载目录（Android 上走 SAF 目录选择，天然带权限）。</summary>
        public Func<Task<string>> DirectoryPicker { get; set; }

        public async Task PickDirectoryAsync()
        {
            try
            {
                string dir = DirectoryPicker != null ? await DirectoryPicker().ConfigureAwait(true) : null;
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    _paths.DownloadDir = dir;
                    Raise("DownloadDir");
                    Status = "下载目录已改为：" + dir + "（记得点保存）";
                }
            }
            catch (Exception ex)
            {
                Status = "选目录失败：" + ex.Message;
            }
        }
    }
}
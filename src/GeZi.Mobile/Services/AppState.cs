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
using System.IO;
using System.Text;
using GeZi.Core.Api;
using GeZi.Core.Support;
using GeZi.Providers;
using GeZi.Providers.Shared;

namespace GeZi.Mobile.Services
{
    /// <summary>
    /// Android 端的三个根目录（新增）。
    /// <para>
    /// 桌面端的配置/缓存/下载目录都来自 <c>%LOCALAPPDATA%</c> 与用户选的盘符；
    /// Android 上这三者是三个**语义完全不同**的位置：
    /// </para>
    /// <list type="bullet">
    /// <item><see cref="StateDir"/> —— 应用私有目录（<c>/data/data/&lt;包名&gt;/files</c>），
    /// 存账号档案、设置、续传记录。卸载即消失，其它应用读不到。</item>
    /// <item><see cref="DownloadDir"/> —— 用户可见的下载目录（默认
    /// <c>/storage/emulated/0/Download/GeZi</c>），文件管理器能看到、能被其它播放器打开。
    /// 拿不到「所有文件访问」权限时回退到应用专属外部目录（见 Platform 层的说明）。</item>
    /// <item><see cref="PartsDir"/> —— 分片/续传临时区，放私有目录，不污染用户的下载目录。</item>
    /// </list>
    /// </summary>
    public sealed class MobilePaths
    {
        /// <summary>应用私有根目录（由平台层注入，构造 <see cref="MobilePaths"/> 时不猜）。</summary>
        public string Root { get; private set; }

        public string StateDir { get { return Root; } }

        public string PartsDir
        {
            get
            {
                string p = Path.Combine(Root, "parts");
                Directory.CreateDirectory(p);
                return p;
            }
        }

        public string AccountFile { get { return Path.Combine(Root, "accounts.json"); } }

        public string SettingsFile { get { return Path.Combine(Root, "settings.json"); } }

        public string LogFile { get { return Path.Combine(Root, "GeZi.log"); } }

        /// <summary>用户可见的下载目录（可被设置页改掉，改完立即生效）。</summary>
        public string DownloadDir { get; set; }

        private static MobilePaths _current;

        /// <summary>进程内唯一的路径解析器（平台层启动时注入一次）。</summary>
        public static MobilePaths Current
        {
            get
            {
                if (_current == null)
                {
                    // 兜底：没有平台层注入时用当前目录，保证任何调用点都不会空引用崩溃。
                    _current = new MobilePaths(Path.Combine(Directory.GetCurrentDirectory(), "GeZiData"),
                        Path.Combine(Directory.GetCurrentDirectory(), "GeZiDownload"));
                }
                return _current;
            }
            set { _current = value; }
        }

        public MobilePaths(string root, string downloadDir)
        {
            if (string.IsNullOrWhiteSpace(root))
                throw new ArgumentException("root 不能为空", "root");
            Root = root;
            Directory.CreateDirectory(Root);
            DownloadDir = string.IsNullOrWhiteSpace(downloadDir)
                ? Path.Combine(root, "download")
                : downloadDir;
        }
    }

    /// <summary>
    /// 单文件并发档位。
    /// <para>
    /// 🚨 桌面端的三档是 512 / 1024 / 3000 条连接 —— 那是给有线桌面网卡准备的。
    /// 手机上是**同一份引擎、完全不同的预算**：RAM 小、发热受限、Wi-Fi/蜂窝链路
    /// 的丢包与排队远多于桌面，连接数开太大反而互相抢窗口，速度掉、耗电涨。
    /// 所以这里保留三档的语义（标准 / 输出 / 超载），但数值按移动端实测常规区间下调，
    /// 并且**档位值集中在这一处**，别再散到 UI 里。
    /// </para>
    /// </summary>
    public enum ThreadsTier
    {
        Standard = 0,
        Boost = 1,
        Overload = 2,
    }

    /// <summary>Android 端设置（桌面端的 GeZi.config.xml 在这里换成 JSON，字段语义对齐）。</summary>
    public sealed class MobileSettings
    {
        public ThreadsTier Tier { get; set; } = ThreadsTier.Standard;

        /// <summary>下载目录（空 = 用 <see cref="MobilePaths.DownloadDir"/> 的默认值）。</summary>
        public string DownloadDir { get; set; } = "";

        /// <summary>全场总速上限（字节/秒，0 = 不限）。</summary>
        public long MaxTotalSpeedBytes { get; set; } = 0;

        /// <summary>同时在下的文件数（手机内存有限，默认 2）。</summary>
        public int ParallelFiles { get; set; } = 2;

        /// <summary>严格校验（全量/抽样哈希）。默认关：手机上收尾多花几十秒不值。</summary>
        public bool StrictVerify { get; set; } = false;

        /// <summary>主题：System / Light / Dark。</summary>
        public string Theme { get; set; } = "System";

        /// <summary>档位 → 单文件分片并发。</summary>
        public int Threads
        {
            get
            {
                switch (Tier)
                {
                    case ThreadsTier.Boost: return 64;
                    case ThreadsTier.Overload: return 128;
                    default: return 32;
                }
            }
        }

        public static MobileSettings Load(MobilePaths paths)
        {
            MobileSettings s = null;
            try
            {
                if (File.Exists(paths.SettingsFile))
                {
                    string text = File.ReadAllText(paths.SettingsFile, Encoding.UTF8);
                    var dict = PanJson.AsDict(JsonBridge.Deserialize(text));
                    if (dict != null)
                    {
                        s = new MobileSettings();
                        s.Tier = ParseTier(PanJson.AsString(PanJson.Get(dict, "Tier")));
                        s.DownloadDir = PanJson.AsString(PanJson.Get(dict, "DownloadDir")) ?? "";
                        s.MaxTotalSpeedBytes = PanJson.AsLong(PanJson.Get(dict, "MaxTotalSpeedBytes"));
                        s.ParallelFiles = (int)Math.Min(8, Math.Max(1, PanJson.AsLong(PanJson.Get(dict, "ParallelFiles"))));
                        s.StrictVerify = PanJson.AsBool(PanJson.Get(dict, "StrictVerify"));
                        s.Theme = PanJson.AsString(PanJson.Get(dict, "Theme")) ?? "System";
                    }
                }
            }
            catch
            {
                // 设置文件坏了就用默认值启动 —— 绝不能因为一份配置让 App 打不开。
                s = null;
            }

            if (s == null)
                s = new MobileSettings();

            if (!string.IsNullOrWhiteSpace(s.DownloadDir))
                paths.DownloadDir = s.DownloadDir;

            return s;
        }

        private static ThreadsTier ParseTier(string s)
        {
            if (string.Equals(s, "Boost", StringComparison.OrdinalIgnoreCase)) return ThreadsTier.Boost;
            if (string.Equals(s, "Overload", StringComparison.OrdinalIgnoreCase)) return ThreadsTier.Overload;
            return ThreadsTier.Standard;
        }

        public void Save(MobilePaths paths)
        {
            try
            {
                var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                dict["Tier"] = Tier.ToString();
                dict["DownloadDir"] = DownloadDir ?? "";
                dict["MaxTotalSpeedBytes"] = MaxTotalSpeedBytes;
                dict["ParallelFiles"] = ParallelFiles;
                dict["StrictVerify"] = StrictVerify;
                dict["Theme"] = Theme ?? "System";
                Directory.CreateDirectory(paths.Root);
                File.WriteAllText(paths.SettingsFile, JsonBridge.Serialize(dict), Encoding.UTF8);
            }
            catch
            {
                // 保存失败不抛：设置是「尽力保存」，下次启动读回旧值总比崩掉好。
            }
        }
    }

    /// <summary>
    /// 一个账号档案。字段与桌面端 <c>accounts/</c> 下的档案一一对应，
    /// **敏感字段一律经 <see cref="SecretProtector"/> 加密后落盘**（Android 上走 AES-GCM）。
    /// </summary>
    public sealed class StoredAccount
    {
        public PanKind Kind { get; set; }

        /// <summary>夸克/UC 的 Cookie 串（<c>__puus</c> 等）。</summary>
        public string Cookie { get; set; } = "";

        /// <summary>阿里 refresh_token（可续期）。</summary>
        public string RefreshToken { get; set; } = "";

        /// <summary>阿里网页登录的 access_token（约 2 小时）。</summary>
        public string AccessToken { get; set; } = "";

        public string AliyunDeviceId { get; set; } = "";
        public string AliyunDevicePrivateKey { get; set; } = "";

        /// <summary>迅雷 pan_token。</summary>
        public string PanToken { get; set; } = "";

        public string CaptchaToken { get; set; } = "";
        public string DeviceId { get; set; } = "";

        /// <summary>上次校验拿到的昵称（界面直接显示，避免每次启动都打接口）。</summary>
        public string Nick { get; set; } = "";

        /// <summary>网盘自己的账号 ID（同名不同号靠它区分）。</summary>
        public string AccountId { get; set; } = "";

        public bool LoggedIn { get; set; }

        public bool HasSecret
        {
            get
            {
                return !string.IsNullOrEmpty(Cookie)
                    || !string.IsNullOrEmpty(RefreshToken)
                    || !string.IsNullOrEmpty(AccessToken)
                    || !string.IsNullOrEmpty(PanToken);
            }
        }
    }

    /// <summary>
    /// 账号档案仓（Android 版）。
    /// <para>
    /// 桌面端用 XML + 每账号一个文件；这里合成一份 <c>accounts.json</c>，
    /// 理由：手机的账号通常就是「一人一号/一盘一号」，文件数越少越不容易写出
    /// 「只存了一半」的中间态。写入用「临时文件 → 原子替换」，避免断电留下半份 JSON。
    /// </para>
    /// </summary>
    public sealed class AccountVault
    {
        private readonly MobilePaths _paths;
        private readonly Dictionary<PanKind, StoredAccount> _accounts = new Dictionary<PanKind, StoredAccount>();
        private readonly object _lock = new object();

        public AccountVault(MobilePaths paths)
        {
            _paths = paths;
            Load();
        }

        public StoredAccount Get(PanKind kind)
        {
            lock (_lock)
            {
                StoredAccount a;
                if (_accounts.TryGetValue(kind, out a))
                    return a;
                return new StoredAccount { Kind = kind };
            }
        }

        public IList<StoredAccount> All()
        {
            lock (_lock)
            {
                var list = new List<StoredAccount>();
                foreach (var k in PanProviderRegistry.All)
                    list.Add(Get(k));
                return list;
            }
        }

        public void Set(PanKind kind, StoredAccount account)
        {
            lock (_lock)
            {
                account.Kind = kind;
                _accounts[kind] = account;
                SaveLocked();
            }
        }

        public void Clear(PanKind kind)
        {
            lock (_lock)
            {
                _accounts[kind] = new StoredAccount { Kind = kind };
                SaveLocked();
            }
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(_paths.AccountFile))
                    return;
                string text = File.ReadAllText(_paths.AccountFile, Encoding.UTF8);
                var root = PanJson.AsDict(JsonBridge.Deserialize(text));
                if (root == null)
                    return;

                foreach (var kind in PanProviderRegistry.All)
                {
                    var d = PanJson.AsDict(PanJson.Get(root, kind.ToString()));
                    if (d == null)
                        continue;

                    var a = new StoredAccount { Kind = kind };
                    a.Cookie = Unprotect(PanJson.AsString(PanJson.Get(d, "Cookie")));
                    a.RefreshToken = Unprotect(PanJson.AsString(PanJson.Get(d, "RefreshToken")));
                    a.AccessToken = Unprotect(PanJson.AsString(PanJson.Get(d, "AccessToken")));
                    a.AliyunDeviceId = PanJson.AsString(PanJson.Get(d, "AliyunDeviceId")) ?? "";
                    a.AliyunDevicePrivateKey = Unprotect(PanJson.AsString(PanJson.Get(d, "AliyunDevicePrivateKey")));
                    a.PanToken = Unprotect(PanJson.AsString(PanJson.Get(d, "PanToken")));
                    a.CaptchaToken = PanJson.AsString(PanJson.Get(d, "CaptchaToken")) ?? "";
                    a.DeviceId = PanJson.AsString(PanJson.Get(d, "DeviceId")) ?? "";
                    a.Nick = PanJson.AsString(PanJson.Get(d, "Nick")) ?? "";
                    a.AccountId = PanJson.AsString(PanJson.Get(d, "AccountId")) ?? "";
                    a.LoggedIn = PanJson.AsBool(PanJson.Get(d, "LoggedIn"));
                    _accounts[kind] = a;
                }
            }
            catch
            {
                // 档案读不出来就当没登录；不要让 App 起不来。
            }
        }

        private static string Unprotect(string stored)
        {
            // 解不开（比如从桌面端拷过来的 DPAPI 密文）返回空串 —— 按「未登录」处理。
            return SecretProtector.UnprotectField(stored) ?? "";
        }

        private void SaveLocked()
        {
            var root = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var kv in _accounts)
            {
                var a = kv.Value;
                var d = new Dictionary<string, object>(StringComparer.Ordinal);
                d["Cookie"] = SecretProtector.ProtectField(a.Cookie);
                d["RefreshToken"] = SecretProtector.ProtectField(a.RefreshToken);
                d["AccessToken"] = SecretProtector.ProtectField(a.AccessToken);
                d["AliyunDeviceId"] = a.AliyunDeviceId ?? "";
                d["AliyunDevicePrivateKey"] = SecretProtector.ProtectField(a.AliyunDevicePrivateKey);
                d["PanToken"] = SecretProtector.ProtectField(a.PanToken);
                d["CaptchaToken"] = a.CaptchaToken ?? "";
                d["DeviceId"] = a.DeviceId ?? "";
                d["Nick"] = a.Nick ?? "";
                d["AccountId"] = a.AccountId ?? "";
                d["LoggedIn"] = a.LoggedIn;
                root[kv.Key.ToString()] = d;
            }

            string tmp = _paths.AccountFile + ".tmp";
            try
            {
                File.WriteAllText(tmp, JsonBridge.Serialize(root), Encoding.UTF8);
                // 原子替换：Android 上没有 File.Replace 的跨设备语义，先删目标再改名。
                if (File.Exists(_paths.AccountFile))
                    File.Delete(_paths.AccountFile);
                File.Move(tmp, _paths.AccountFile);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
    }

    /// <summary>
    /// 网盘客户端会话：把「档案 → <see cref="PanCredential"/> → <see cref="IPanProvider"/>」串起来，
    /// 并按需重建（账号换了、Cookie 更新了都要重建，不能复用旧客户端）。
    /// </summary>
    public sealed class PanSession : IDisposable
    {
        private readonly AccountVault _vault;
        private readonly Dictionary<PanKind, IPanProvider> _providers = new Dictionary<PanKind, IPanProvider>();
        private readonly object _lock = new object();

        public PanSession(AccountVault vault)
        {
            _vault = vault;
        }

        public PanCredential Credential(PanKind kind)
        {
            var a = _vault.Get(kind);
            var cred = new PanCredential
            {
                QuarkCookie = kind == PanKind.Quark ? a.Cookie : "",
                UcCookie = kind == PanKind.Uc ? a.Cookie : "",
                RefreshToken = a.RefreshToken,
                AccessToken = a.AccessToken,
                AliyunDeviceId = a.AliyunDeviceId,
                AliyunDevicePrivateKey = a.AliyunDevicePrivateKey,
                PanToken = a.PanToken,
                CaptchaToken = a.CaptchaToken,
                DeviceId = a.DeviceId,
            };
            return cred;
        }

        public IPanProvider Provider(PanKind kind)
        {
            lock (_lock)
            {
                IPanProvider p;
                if (_providers.TryGetValue(kind, out p))
                    return p;

                p = PanProviderRegistry.Create(kind, Credential(kind));
                _providers[kind] = p;
                return p;
            }
        }

        /// <summary>账号/凭据变了：丢掉旧客户端，下次 <see cref="Provider"/> 重建。</summary>
        public void Invalidate(PanKind kind)
        {
            lock (_lock)
            {
                IPanProvider p;
                if (_providers.TryGetValue(kind, out p))
                {
                    try { p.Dispose(); } catch { }
                    _providers.Remove(kind);
                }
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                foreach (var kv in _providers)
                {
                    try { kv.Value.Dispose(); } catch { }
                }
                _providers.Clear();
            }
        }
    }
}
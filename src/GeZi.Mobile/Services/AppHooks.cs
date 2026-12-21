// GeZi —— 多网盘下载器 (Multi-cloud downloader)
// Copyright (C) 2026  Yi Yuan
// SPDX-License-Identifier: AGPL-3.0-or-later

using System;
using System.Threading.Tasks;
using GeZi.Core.Api;

namespace GeZi.Mobile.Services
{
    /// <summary>
    /// 平台能力的注入点（2026-12-21 第二轮）。
    /// <para>
    /// 界面层是 net8.0 的普通库，**不能**直接引用 Android 类型；而「内嵌网页登录」这种能力
    /// 只有平台层才有（Android 的 WebView + CookieManager）。所以这里用静态钩子：
    /// Android 头在 <c>MainActivity.OnCreate</c> 里（构造 Avalonia 之前）把实现挂上来，
    /// 界面层只判断「有没有挂」—— 没挂（例如在桌面调试界面）就把按钮藏掉，而不是点了报错。
    /// </para>
    /// </summary>
    public static class AppHooks
    {
        /// <summary>
        /// 打开内嵌网页登录，返回抓到的 Cookie + 页面存储；用户取消返回 null。
        /// 对应桌面端的 WebView2 登录窗口 —— 但手机上没人能按 F12，
        /// 所以这里必须把「登录态在哪」一次性抓全（见 <see cref="WebLoginResult"/>）。
        /// </summary>
        public static Func<PanKind, Task<WebLoginResult>> WebLogin { get; set; }

        public static bool HasWebLogin
        {
            get { return WebLogin != null; }
        }

        /// <summary>各网盘的网页登录入口（桌面端 WebView2 打开的也是这几个站）。</summary>
        public static string LoginUrlOf(PanKind kind)
        {
            switch (kind)
            {
                case PanKind.Uc: return "https://drive.uc.cn/";
                case PanKind.Aliyun: return "https://www.alipan.com/";
                case PanKind.Xunlei: return "https://pan.xunlei.com/";
                default: return "https://pan.quark.cn/";
            }
        }
    }
}

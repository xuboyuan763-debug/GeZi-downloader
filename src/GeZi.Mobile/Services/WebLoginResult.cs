// GeZi —— 多网盘下载器 (Multi-cloud downloader)
// Copyright (C) 2026  Yi Yuan
// SPDX-License-Identifier: AGPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.RegularExpressions;
using GeZi.Core.Api;

namespace GeZi.Mobile.Services
{
    /// <summary>
    /// 内嵌网页登录抓回来的原始材料（2026-12-21 第四轮）。
    /// <para>
    /// 手机上**没有 F12**，用户不可能自己去看请求头复制 Cookie —— 所以登录页必须把
    /// 「登录态到底在哪」这件事自己解决掉。抓三样东西：
    /// </para>
    /// <list type="number">
    /// <item><see cref="Cookie"/> —— <c>CookieManager.GetCookie()</c>，夸克/UC 的登录态就在这里；</item>
    /// <item><see cref="LocalStorage"/> / <see cref="SessionStorage"/> —— 阿里云盘网页版把
    /// token 存在 <c>localStorage</c> 而不是 Cookie（桌面端 WebView2 也是读存储，见
    /// <c>WebLoginWindow</c> 的可视化存储转储），迅雷部分字段同理；</item>
    /// <item><see cref="Url"/> —— 抓取时所在的地址，后面按域名判归属。</item>
    /// </list>
    /// </summary>
    public sealed class WebLoginResult
    {
        public string Cookie { get; set; } = "";
        public string LocalStorage { get; set; } = "";
        public string SessionStorage { get; set; } = "";
        public string Url { get; set; } = "";

        public bool IsEmpty
        {
            get
            {
                return string.IsNullOrWhiteSpace(Cookie)
                    && string.IsNullOrWhiteSpace(LocalStorage)
                    && string.IsNullOrWhiteSpace(SessionStorage);
            }
        }
    }

    /// <summary>
    /// 把「网页登录抓到的东西」翻译成各网盘档案要的字段。
    /// <para>
    /// 这一步是**必须**的：四家网盘的登录态根本不在同一个地方 ——
    /// 夸克/UC 在 Cookie（<c>__puus</c>），阿里在 localStorage 的 token（可能是 refresh，
    /// 也可能是约 2 小时的 access），迅雷是 <c>pan_token</c>（有时在 Cookie、有时在存储）
    /// 加上 <c>deviceid</c>。直接把整串 Cookie 塞进「阿里 refresh_token」字段，
    /// 校验必然失败，用户看到的又是一句「登录无效」，等于没做。
    /// </para>
    /// </summary>
    public static class LoginCredentialExtractor
    {
        /// <summary>抽出来的凭据 + 一句给人看的说明（写进日志与界面）。</summary>
        public sealed class Credential
        {
            public string Cookie { get; set; } = "";
            public string RefreshToken { get; set; } = "";
            public string AccessToken { get; set; } = "";
            public string PanToken { get; set; } = "";
            public string DeviceId { get; set; } = "";
            public string CaptchaToken { get; set; } = "";
            public string Note { get; set; } = "";

            public bool HasAny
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

        // refresh token 的形态：rt_ 开头 + 长串（阿里）；access token 常见 JWT（eyJ...）。
        private static readonly Regex RefreshTokenRx =
            new Regex(@"rt_[A-Za-z0-9_\-\.]{16,}", RegexOptions.Compiled);

        private static readonly Regex JwtRx =
            new Regex(@"eyJ[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}", RegexOptions.Compiled);

        private static readonly Regex DeviceIdRx =
            new Regex(@"deviceid=(div101\.[0-9a-fA-F]{32}|[0-9a-fA-F]{32})", RegexOptions.Compiled);

        /// <summary>在 localStorage / sessionStorage 的 JSON 里按候选键找值（值可能是字符串，也可能是 JSON 串）。</summary>
        public static Credential Extract(PanKind kind, WebLoginResult r)
        {
            var c = new Credential();
            if (r == null)
            {
                c.Note = "登录页没有返回任何数据";
                return c;
            }

            c.Cookie = NormalizeCookie(r.Cookie);

            string storage = (r.LocalStorage ?? "") + "\n" + (r.SessionStorage ?? "");

            switch (kind)
            {
                case PanKind.Quark:
                case PanKind.Uc:
                {
                    // 登录态在 Cookie 的 __puus / __pus 上。抓不到就明说，别让用户白等。
                    if (c.Cookie.IndexOf("__puus", StringComparison.OrdinalIgnoreCase) < 0
                        && c.Cookie.IndexOf("__pus", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        c.Note = "没在登录页里看到 __puus（可能还没点「登录」完成，或站点换了字段名）";
                    }
                    else
                    {
                        c.Note = "已从登录页取到 __puus";
                    }
                    break;
                }

                case PanKind.Aliyun:
                {
                    // 阿里的 token 在 localStorage：可能是 rt_…（refresh）或 JWT（access）。
                    string token = FindTokenInStorage(storage);
                    if (!string.IsNullOrEmpty(token))
                    {
                        if (token.StartsWith("rt_", StringComparison.Ordinal))
                            c.RefreshToken = token;
                        else
                            c.AccessToken = token;
                        c.Note = token.StartsWith("rt_", StringComparison.Ordinal)
                            ? "已从页面存储取到 refresh_token（可续期）"
                            : "已从页面存储取到 access_token（约 2 小时有效）";
                    }
                    else
                    {
                        c.Note = "页面存储里没找到 token（阿里网页版把 token 放在 localStorage，"
                               + "如果登录还没走完，请等页面显示自己的网盘再点完成）";
                    }
                    break;
                }

                case PanKind.Xunlei:
                {
                    c.PanToken = FindValueInStorage(storage, "pan_token", "pantoken", "token");
                    if (string.IsNullOrEmpty(c.PanToken))
                    {
                        // 有些版本把 pan_token 直接下在 Cookie 里。
                        c.PanToken = FindCookieValue(c.Cookie, "pan_token");
                    }

                    var m = DeviceIdRx.Match(c.Cookie ?? "");
                    if (m.Success)
                        c.DeviceId = m.Groups[1].Value;

                    c.Note = string.IsNullOrEmpty(c.PanToken)
                        ? "没找到 pan_token（迅雷网页版登录后 token 在存储里，请等页面变成自己的网盘再点完成）"
                        : "已取到 pan_token" + (string.IsNullOrEmpty(c.DeviceId) ? "" : " 与 deviceid");
                    break;
                }
            }

            return c;
        }

        /// <summary>Cookies 串规整：去掉换行、去重、保持 "k=v; k=v" 形态。</summary>
        private static string NormalizeCookie(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "";

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var parts = new List<string>();
            foreach (var piece in raw.Split(';'))
            {
                string t = piece.Trim();
                if (t.Length == 0)
                    continue;
                int eq = t.IndexOf('=');
                string key = eq > 0 ? t.Substring(0, eq) : t;
                if (!seen.Add(key))
                    continue;
                parts.Add(t);
            }
            return string.Join("; ", parts);
        }

        private static string FindCookieValue(string cookie, string key)
        {
            if (string.IsNullOrEmpty(cookie) || string.IsNullOrEmpty(key))
                return "";
            foreach (var piece in cookie.Split(';'))
            {
                string t = piece.Trim();
                int eq = t.IndexOf('=');
                if (eq <= 0)
                    continue;
                if (string.Equals(t.Substring(0, eq), key, StringComparison.OrdinalIgnoreCase))
                    return t.Substring(eq + 1).Trim();
            }
            return "";
        }

        /// <summary>
        /// 在存储 JSON 里找 token：先按已知键名精确找，再按形态（rt_… / JWT）兜底扫一遍。
        /// 之所以两层：阿里前端换过键名（token / _token / refresh_token / x-canary 里都出现过），
        /// 但 token 的**形态**没变。
        /// </summary>
        private static string FindTokenInStorage(string storage)
        {
            string direct = FindValueInStorage(storage, "refresh_token", "refreshToken", "token", "_token", "access_token");
            if (!string.IsNullOrEmpty(direct))
            {
                direct = UnwrapJsonString(direct);
                if (direct.StartsWith("rt_", StringComparison.Ordinal) || JwtRx.IsMatch(direct))
                    return direct;
                // 值是 JSON（例如 {"refresh_token":"rt_..."}）→ 从里面再抽
                var nested = RefreshTokenRx.Match(direct);
                if (nested.Success) return nested.Value;
            }

            if (string.IsNullOrEmpty(storage))
                return "";

            var rt = RefreshTokenRx.Match(storage);
            if (rt.Success)
                return rt.Value;

            var jwt = JwtRx.Match(storage);
            if (jwt.Success)
                return jwt.Value;

            return "";
        }

        private static string FindValueInStorage(string storage, params string[] keys)
        {
            if (string.IsNullOrWhiteSpace(storage))
                return "";

            // localStorage 的 JSON 是扁平的：{"key":"value"}；逐个键在原文里找 "key":"…"
            foreach (var key in keys)
            {
                var m = Regex.Match(storage,
                    "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"([^\"]{4,})\"",
                    RegexOptions.IgnoreCase);
                if (m.Success)
                    return m.Groups[1].Value;
            }
            return "";
        }

        /// <summary>值本身是 JSON 字符串时再解一层（JS 侧 JSON.stringify 会套两层）。</summary>
        private static string UnwrapJsonString(string value)
        {
            if (string.IsNullOrEmpty(value))
                return value;
            try
            {
                if (value[0] == '"')
                    return JsonSerializer.Deserialize<string>(value) ?? value;
            }
            catch { }
            return value;
        }
    }
}
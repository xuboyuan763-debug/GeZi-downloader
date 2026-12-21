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
using System.Text.Json;
using System.Threading.Tasks;
using Android.App;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Webkit;
using Android.Widget;
using GeZi.Mobile.Services;

namespace GeZi.Android
{
    /// <summary>
    /// 内嵌网页登录（WebView2 的 Android 对等物，2026-12-21 第二轮）。
    /// <para>
    /// 桌面端 UC / 阿里 / 迅雷没有可用的扫码登录接口，只能「内嵌浏览器打开登录页 → 读 Cookie」，
    /// 靠的是 Windows 上的 WebView2（Edge 内核）。Android 上对应的**系统能力**是
    /// <c>android.webkit.WebView</c>（Chromium 内核，系统统一升级，不需要随包带内核），
    /// 读 Cookie 的官方接口是 <c>CookieManager.GetCookie(url)</c> —— 这正是 WebView2 那套
    /// 「同一进程内共享 Cookie 容器」在 Android 上的等价物。
    /// </para>
    /// <para>
    /// 为什么单独开一个 Activity 而不是把 WebView 塞进 Avalonia 界面：
    /// Avalonia 没有内置 WebView 控件，硬嵌需要第三方控件 + 原生视图互操作；
    /// 而「全屏一个登录页 → 完成后回传 Cookie」本来就是移动端的标准做法（各大 App 都这样），
    /// 交互更简单，也不会让 WebView 与 Avalonia 的渲染循环互相拖累。
    /// </para>
    /// </summary>
    [Activity(
        Label = "登录网盘",
        Theme = "@style/GeZiTheme",
        Exported = false,
        ConfigurationChanges = ConfigChanges.Orientation
            | ConfigChanges.ScreenSize
            | ConfigChanges.SmallestScreenSize
            | ConfigChanges.ScreenLayout
            | ConfigChanges.UiMode
            | ConfigChanges.Density
            | ConfigChanges.KeyboardHidden)]
    public class LoginWebActivity : Activity
    {
        public const string ExtraUrl = "login_url";
        public const string ExtraTitle = "login_title";

        /// <summary>
        /// 等待结果的调用方（同一进程，不跨进程）。
        /// 用静态 TCS 而不是 StartActivityForResult：Avalonia 的 MainActivity 里没有干净的
        /// 结果回调时机，而且这条链只需要「拿到 Cookie 或取消」这一个结果。
        /// </summary>
        internal static TaskCompletionSource<WebLoginResult> Pending;

        private WebView _web;
        private string _url;
        private bool _finished;

        protected override void OnCreate(Bundle savedInstanceState)
        {
            base.OnCreate(savedInstanceState);
            _url = Intent != null ? Intent.GetStringExtra(ExtraUrl) : null;
            string title = Intent != null ? Intent.GetStringExtra(ExtraTitle) : null;
            if (string.IsNullOrEmpty(_url))
            {
                FinishWith(null);
                return;
            }

            // 顶部工具条 + WebView，全部代码构建（不再引 axml，减少一层资源依赖）。
            var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
            root.SetBackgroundColor(Color.ParseColor("#FF1A1D23"));

            var bar = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            bar.SetPadding(Dp(12), Dp(10), Dp(8), Dp(10));
            bar.SetBackgroundColor(Color.ParseColor("#FF1C1C1E"));

            var titleView = new TextView(this)
            {
                Text = string.IsNullOrEmpty(title) ? "登录网盘" : title,
                TextSize = 17f,
            };
            titleView.SetTextColor(Color.ParseColor("#FFE8EAF0"));
            var titleLp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);
            titleLp.Gravity = GravityFlags.CenterVertical;
            bar.AddView(titleView, titleLp);

            var cancel = new Button(this) { Text = "取消" };
            cancel.SetTextColor(Color.ParseColor("#FF0A84FF"));
            cancel.SetBackgroundColor(Color.Transparent);
            cancel.Click += (s, e) => FinishWith(null);
            bar.AddView(cancel);

            var done = new Button(this) { Text = "完成" };
            done.SetTextColor(Color.ParseColor("#FF0A84FF"));
            done.SetBackgroundColor(Color.Transparent);
            done.Click += async (s, e) => FinishWith(await CaptureAsync());
            bar.AddView(done);

            root.AddView(bar, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

            _web = new WebView(this);
            var settings = _web.Settings;
            settings.JavaScriptEnabled = true;
            settings.DomStorageEnabled = true;
            settings.DatabaseEnabled = true;
            settings.SetSupportZoom(true);
            settings.BuiltInZoomControls = true;
            settings.DisplayZoomControls = false;
            // 桌面 UA：网盘网页版在移动 UA 下会跳「请下载 App」，那条路拿不到可用的 Cookie。
            settings.UserAgentString = DesktopUserAgent;
            settings.LoadWithOverviewMode = true;
            settings.UseWideViewPort = true;

            _web.SetWebViewClient(new LoginWebViewClient(this));
            _web.SetWebChromeClient(new WebChromeClient());
            _web.LoadUrl(_url);

            root.AddView(_web, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, 0, 1f));

            SetContentView(root);
        }

        /// <summary>
        /// 桌面端 WebView2 用的就是桌面 UA，这里保持一致 —— 网盘的登录/风控逻辑按 UA 分叉，
        /// 换 UA 等于换一套「客户端」，Cookie 的形态也会跟着变。
        /// </summary>
        private const string DesktopUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) "
            + "Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0";

        private int Dp(int v)
        {
            return (int)(v * Resources.DisplayMetrics.Density);
        }

        /// <summary>
        /// 「完成」时把登录态一次抓全（2026-12-21 第四轮）。
        /// <para>
        /// 🚨 手机上**没有 F12**：用户没法自己看请求头复制 Cookie。
        /// 而四家网盘的登录态根本不在同一个地方 —— 夸克/UC 在 Cookie（__puus），
        /// 阿里云盘把 token 放在 localStorage，迅雷是 pan_token（可能在存储也可能在 Cookie）。
        /// 所以这里抓三份材料一起回传，由界面层的 LoginCredentialExtractor 按网盘翻译。
        /// </para>
        /// </summary>
        private async Task<WebLoginResult> CaptureAsync()
        {
            var r = new WebLoginResult
            {
                Cookie = CollectCookies(),
                Url = _web != null ? _web.Url : _url,
            };

            // Object.assign({}, storage) 把 Storage 摊成普通对象，JSON.stringify 才能带出全部键。
            r.LocalStorage = UnwrapJsString(await EvalAsync(
                "(function(){try{return JSON.stringify(Object.assign({}, window.localStorage));}"
                + "catch(e){return '';}})()"));
            r.SessionStorage = UnwrapJsString(await EvalAsync(
                "(function(){try{return JSON.stringify(Object.assign({}, window.sessionStorage));}"
                + "catch(e){return '';}})()"));

            return r;
        }

        /// <summary>
        /// 在页面里执行一段 JS 并等结果（1.5 秒超时）。
        /// EvaluateJavascript 的回调不保证一定回来（页面正在跳转时会丢），所以必须有超时，
        /// 否则点「完成」会像卡住一样。
        /// </summary>
        private Task<string> EvalAsync(string script)
        {
            var tcs = new TaskCompletionSource<string>();
            try
            {
                if (_web == null)
                    return Task.FromResult("");

                _web.EvaluateJavascript(script, new JsValueCallback(tcs));
            }
            catch
            {
                return Task.FromResult("");
            }

            return WaitWithTimeoutAsync(tcs.Task, 1500);
        }

        private static async Task<string> WaitWithTimeoutAsync(Task<string> task, int timeoutMs)
        {
            var done = await Task.WhenAny(task, Task.Delay(timeoutMs)).ConfigureAwait(false);
            return done == task && task.Status == TaskStatus.RanToCompletion ? task.Result : "";
        }

        /// <summary>EvaluateJavascript 回传的是「JSON 编码过的字符串」，要再解一层。</summary>
        private static string UnwrapJsString(string raw)
        {
            if (string.IsNullOrEmpty(raw) || raw == "null")
                return "";
            try
            {
                if (raw[0] == '"')
                    return JsonSerializer.Deserialize<string>(raw) ?? "";
            }
            catch { }
            return raw;
        }

        private sealed class JsValueCallback : Java.Lang.Object, IValueCallback
        {
            private readonly TaskCompletionSource<string> _tcs;

            public JsValueCallback(TaskCompletionSource<string> tcs)
            {
                _tcs = tcs;
            }

            public void OnReceiveValue(Java.Lang.Object value)
            {
                _tcs.TrySetResult(value != null ? value.ToString() : "");
            }
        }

        /// <summary>把 WebView 里当前站点的 Cookie 全部取出来（名字=值; 名字=值）。</summary>
        private string CollectCookies()
        {
            try
            {
                var cm = CookieManager.Instance;
                cm.Flush();

                string root = new Uri(_url).GetLeftPart(UriPartial.Authority);
                string cookies = cm.GetCookie(root);
                if (string.IsNullOrWhiteSpace(cookies))
                    cookies = cm.GetCookie(_url);

                return string.IsNullOrWhiteSpace(cookies) ? null : cookies;
            }
            catch
            {
                return null;
            }
        }

        private void FinishWith(WebLoginResult result)
        {
            if (_finished)
                return;
            _finished = true;

            var tcs = Pending;
            Pending = null;
            if (tcs != null)
                tcs.TrySetResult(result);

            Finish();
        }

        protected override void OnDestroy()
        {
            try
            {
                if (_web != null)
                {
                    _web.StopLoading();
                    _web.Destroy();
                    _web = null;
                }
            }
            catch { }

            // 用户按返回键离开：明确回传「取消」，否则调用方会一直等。
            if (!_finished)
            {
                _finished = true;
                var tcs = Pending;
                Pending = null;
                if (tcs != null)
                    tcs.TrySetResult(null);
            }

            base.OnDestroy();
        }

        /// <summary>站内跳转留在应用内（登录流程有多步跳转）。</summary>
        private sealed class LoginWebViewClient : WebViewClient
        {
            private readonly LoginWebActivity _owner;

            public LoginWebViewClient(LoginWebActivity owner)
            {
                _owner = owner;
            }

            public override bool ShouldOverrideUrlLoading(WebView view, IWebResourceRequest request)
            {
                // 一律在同一个 WebView 里打开：支付宝/微信之类的 App 跳转会被拦下来，
                // 但网盘登录本身不需要那些。
                return false;
            }
        }
    }
}
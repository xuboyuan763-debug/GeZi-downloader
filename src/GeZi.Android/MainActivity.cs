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
using System.IO;
using System.Threading.Tasks;
using Android.Util;
using GeZi.Core.Api;
using GeZi.Mobile.Services;
using GeZi.Providers.Shared;
using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Avalonia;
using Avalonia.Android;
using GeZi.Mobile;
using GeZi.Mobile.Services;

namespace GeZi.Android
{
    /// <summary>
    /// Android 唯一入口（对应桌面端的 <c>GeZi.App</c>）。
    /// <para>
    /// 职责只有三件：① 把两个根目录注入 <see cref="MobilePaths"/>；
    /// ② 把 Activity 生命周期交给 Avalonia；③ 申请「能写下载目录」的那条权限。
    /// 业务一律在 <see cref="GeZi.Mobile"/> 里，不写在 Activity 里。
    /// </para>
    /// </summary>
    [Activity(
        Label = "鸽子下载",
        // 🚨 必须是 AppCompat 主题（见 Resources/values/styles.xml 里的说明），
        //    换成平台主题会让 AppCompatActivity 在 onCreate 里直接抛异常 → 闪退。
        Theme = "@style/GeZiTheme",
        // Android 12+ 要求带 intent-filter 的 Activity 显式声明 exported，
        // 不写会在安装/启动阶段直接失败。
        Exported = true,
        Icon = "@drawable/icon",
        MainLauncher = true,
        // 🚨 平板适配（2026-12-21 第二轮）：**不能**锁竖屏。
        //    锁竖屏等于把平板当大号手机用 —— 横屏时整个界面被系统强制旋转，
        //    侧边栏 + 内容区那套布局根本没有机会生效。交给系统，按可用宽度自适应。
        ScreenOrientation = ScreenOrientation.Unspecified,
        ConfigurationChanges = ConfigChanges.Orientation
            | ConfigChanges.ScreenSize
            | ConfigChanges.SmallestScreenSize
            | ConfigChanges.ScreenLayout
            | ConfigChanges.LayoutDirection
            | ConfigChanges.UiMode
            | ConfigChanges.Density
            | ConfigChanges.KeyboardHidden)]
    public class MainActivity : AvaloniaMainActivity<App>
    {
        private const string Tag = "GeZi";

        protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
        {
            // base 里已经挂了 Android 后端与 Skia 渲染（Avalonia.Android 的默认实现）。
            // 这里**故意不再** .UseAndroid().UseSkia()：重复注册同一个平台后端没有收益，
            // 却多一个「启动早期就抛异常」的机会 —— 而启动期异常在手机上就等于闪退。
            Log.Info(Tag, "CustomizeAppBuilder");
            return base.CustomizeAppBuilder(builder);
        }

        protected override void OnCreate(Bundle savedInstanceState)
        {
            // 分阶段打点：万一还是闪退，logcat 里能立刻看出停在「路径注入」还是「Avalonia 初始化」。
            Log.Info(Tag, "OnCreate 进入");

            // ① 机密盒子（DPAPI → Android Keystore）。
            //    🚨 必须在 base.OnCreate（构造 Avalonia App → AccountVault 读档案）**之前**注入，
            //    否则首批档案会用兜底实现解密，表现是「升级后账号全掉线」。
            try
            {
                var cipher = new KeystoreSecretCipher();
                GeZi.Core.Support.SecretCipherHost.Current = cipher;
                Log.Info(Tag, "机密盒子=" + cipher.Describe + " 可用=" + cipher.IsAvailable);
            }
            catch (Exception ex)
            {
                Log.Warn(Tag, "Keystore 注入失败，退回内置 AES-GCM：" + ex.Message);
            }

            // ② 内嵌网页登录（WebView2 → 系统 WebView + CookieManager）。
            AppHooks.WebLogin = StartWebLoginAsync;
            // 🚨 必须在 base.OnCreate 之前注入：base 里会立刻构造 Avalonia App，
            //    AppBoot 紧接着就读 MobilePaths.Current 去加载设置和账号档案。
            //    顺序反了的话，账号会被读写到「当前工作目录」下的一个临时目录里
            //    —— 表现是「每次启动都要重新登录」，极难定位。
            MobilePaths.Current = new MobilePaths(
                FilesDir != null ? FilesDir.AbsolutePath : System.IO.Path.GetTempPath(),
                ResolveDownloadDir());

            Log.Info(Tag, "MobilePaths 注入完成：root=" + MobilePaths.Current.Root
                + " download=" + MobilePaths.Current.DownloadDir);

            base.OnCreate(savedInstanceState);
            Log.Info(Tag, "Avalonia 初始化返回");

            RequestWritePermission();
        }

        /// <summary>
        /// 选下载目录：
        /// <list type="number">
        /// <item>Android 11+ 拿到「所有文件访问」→ 用公共目录 <c>/storage/emulated/0/Download/GeZi</c>
        /// （文件管理器、其它播放器都能直接看到，这才是手机上正常的下载落点）。</item>
        /// <item>否则退回应用专属外部目录 <c>/storage/emulated/0/Android/data/cn.gezi.downloader/files/Download</c>
        /// —— 不需要任何权限，但只有本应用和「通过 USB 连电脑」能访问。</item>
        /// </list>
        /// <para>
        /// 这里**不**默认去要 MANAGE_EXTERNAL_STORAGE（那是一个需要用户单独去系统设置点开的授权，
        /// 上来就弹会让第一次使用变成一道墙）。用户可以事后在设置页里换目录（走 SAF，天然有权限）。
        /// </para>
        /// </summary>
        private string ResolveDownloadDir()
        {
            string publicDir = "/storage/emulated/0/Download/GeZi";
            try
            {
                // ⚠️ 必须用 OperatingSystem.IsAndroidVersionAtLeast 而不是比较 Build.VERSION.SdkInt：
                // 前者能被平台分析器（CA1416）识别成「版本守卫」，后者不能 ——
                // 用前者才不会在 CI 上把这条调用判成「可能在低版本上执行」。
                if (OperatingSystem.IsAndroidVersionAtLeast(30)
                    && global::Android.OS.Environment.IsExternalStorageManager)
                {
                    if (EnsureWritable(publicDir))
                        return publicDir;
                }
                else if (Build.VERSION.SdkInt < BuildVersionCodes.R)
                {
                    // Android 10 及以下：一次 WRITE_EXTERNAL_STORAGE 就能写公共目录。
                    if (EnsureWritable(publicDir))
                        return publicDir;
                }
            }
            catch
            {
                // 判断不了就退回应用专属目录，保底能用。
            }

            try
            {
                var external = GetExternalFilesDir(null);
                if (external != null)
                {
                    string fallback = Path.Combine(external.AbsolutePath, "Download");
                    Directory.CreateDirectory(fallback);
                    return fallback;
                }
            }
            catch { }

            string privateFallback = Path.Combine(FilesDir.AbsolutePath, "Download");
            Directory.CreateDirectory(privateFallback);
            return privateFallback;
        }

        private static bool EnsureWritable(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".gezi-write-probe");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Android 10 及以下要一次存储写权限（11+ 走上面的「所有文件访问」判断）。</summary>
        private void RequestWritePermission()
        {
            try
            {
                if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
                    return;

                if (CheckSelfPermission(global::Android.Manifest.Permission.WriteExternalStorage)
                    != global::Android.Content.PM.Permission.Granted)
                {
                    RequestPermissions(
                        new[] { global::Android.Manifest.Permission.WriteExternalStorage },
                        1001);
                }
            }
            catch
            {
                // 权限拿不到不影响启动：下载会落到应用专属目录。
            }
        }

        /// <summary>
        /// 打开系统 WebView 登录页，返回该网盘的 Cookie（用户取消返回 null）。
        /// 与桌面端「WebView2 登录窗口 → 读 Cookie」完全同构：同一个站、同一套 Cookie 语义。
        /// </summary>
        private Task<string> StartWebLoginAsync(PanKind kind)
        {
            try
            {
                var tcs = new TaskCompletionSource<string>();
                LoginWebActivity.Pending = tcs;

                var intent = new global::Android.Content.Intent(this, typeof(LoginWebActivity));
                intent.PutExtra(LoginWebActivity.ExtraUrl, AppHooks.LoginUrlOf(kind));
                intent.PutExtra(LoginWebActivity.ExtraTitle,
                    "登录 " + PanUrlParser.DisplayNameOf(kind));
                StartActivity(intent);
                return tcs.Task;
            }
            catch (Exception ex)
            {
                Log.Warn(Tag, "启动登录页失败：" + ex.Message);
                return Task.FromResult<string>(null);
            }
        }

        public override void OnRequestPermissionsResult(int requestCode,
            string[] permissions, global::Android.Content.PM.Permission[] grantResults)
        {
            base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
            if (requestCode != 1001)
                return;

            // 拿到了就重建一次路径（用户会看到下载目录变成公共 Downloads/GeZi）。
            try
            {
                if (grantResults != null && grantResults.Length > 0
                    && grantResults[0] == global::Android.Content.PM.Permission.Granted)
                {
                    MobilePaths.Current.DownloadDir = "/storage/emulated/0/Download/GeZi";
                }
            }
            catch { }
        }
    }
}
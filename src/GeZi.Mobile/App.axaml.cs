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
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using GeZi.Mobile.Services;
using GeZi.Mobile.ViewModels;
using GeZi.Mobile.Views;

namespace GeZi.Mobile
{
    /// <summary>
    /// Avalonia 应用入口（Android 用 <see cref="ISingleViewApplicationLifetime"/>，
    /// 桌面用经典窗口生命周期 —— 后者只为了在开发机上不接手机也能跑一遍界面）。
    /// </summary>
    public class App : Application
    {
        public override void Initialize()
        {
            AvaloniaXamlLoader.Load(this);
        }

        public override void OnFrameworkInitializationCompleted()
        {
            // 🚨 启动期**任何**异常都不许变成「闪退」：
            //    一层兜底界面（纯代码构建，不依赖 XAML 资源与视图模型）比直接消失有用得多 ——
            //    用户能截图，我们能据此定位。见 AppBoot.CreateFallback。
            try
            {
                var paths = Services.MobilePaths.Current;
                CrashLog.Install(paths);
                var shell = AppBoot.Create(paths);

                if (ApplicationLifetime is ISingleViewApplicationLifetime single)
                {
                    single.MainView = new MainView { DataContext = shell };
                }
                else if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                {
                    desktop.MainWindow = new Window
                    {
                        Title = "鸽子下载",
                        Width = 420,
                        Height = 880,
                        Content = new MainView { DataContext = shell },
                    };
                }
            }
            catch (Exception ex)
            {
                CrashLog.Write("Startup", ex);
                var fallback = AppBoot.CreateFallback(ex);

                if (ApplicationLifetime is ISingleViewApplicationLifetime single)
                {
                    single.MainView = fallback;
                }
                else if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                {
                    desktop.MainWindow = new Window { Title = "鸽子下载", Content = fallback };
                }
            }

            base.OnFrameworkInitializationCompleted();
        }
    }

    /// <summary>
    /// 一切对象的装配点（服务层 + 视图模型）。
    /// <para>
    /// ⚠️ 顺序有讲究：先用 <see cref="MobileSettings.Load"/> 把下载目录从设置里读回来
    /// （它会就地改 <see cref="MobilePaths.DownloadDir"/>），再建下载中心与视图模型 ——
    /// 否则设置页显示的是默认目录、下载却落到了别处。
    /// </para>
    /// <para>
    /// 🚨 每一步都单独兜住异常：手机上的启动环境比桌面脆（私有目录可能还没建好、
    /// 加密密钥文件可能读不出来、旧版本的档案可能是另一个平台写的）。
    /// 只要「能进到主界面」，用户就还有救 —— 让整块启动因为一行日志失败而闪退是最差的选择。
    /// </para>
    /// </summary>
    public static class AppBoot
    {
        public static ShellViewModel Create(MobilePaths paths)
        {
            MobileSettings settings = null;
            LogHub log = null;
            AccountVault vault = null;
            PanSession session = null;
            string startupError = "";

            try { settings = MobileSettings.Load(paths); }
            catch (Exception ex) { startupError += "读设置失败：" + ex.Message + "\n"; }

            if (settings == null)
                settings = new MobileSettings();

            try { log = new LogHub(paths); }
            catch (Exception ex) { startupError += "日志初始化失败（不影响下载）：" + ex.Message + "\n"; }

            if (log == null)
                log = new LogHub(MobilePaths.Current);

            try { GeZi.Core.Support.SecretProtector.DiagSink = msg => log.Warn(msg); }
            catch { }

            try { vault = new AccountVault(paths); }
            catch (Exception ex)
            {
                // 档案读不出来就当作「没登录」—— 这比启动失败好得多。
                startupError += "账号档案读取失败：" + ex.Message + "\n";
                try { vault = new AccountVault(paths); } catch { }
            }

            if (vault == null)
            {
                // 走到这里说明连档案仓都造不出来：给一个空仓顶住（构造里已 try/catch）。
                vault = new AccountVault(paths);
            }

            try { session = new PanSession(vault); }
            catch (Exception ex)
            {
                startupError += "网盘会话初始化失败：" + ex.Message + "\n";
                session = new PanSession(vault);
            }

            var shell = new ShellViewModel(paths, settings, vault, session, log);

            // 主题：跟随系统时交给 FluentTheme，用户选了就钉死。
            try
            {
                if (Application.Current != null)
                {
                    Application.Current.RequestedThemeVariant =
                        string.Equals(settings.Theme, "Light", StringComparison.OrdinalIgnoreCase)
                            ? ThemeVariant.Light
                            : string.Equals(settings.Theme, "Dark", StringComparison.OrdinalIgnoreCase)
                                ? ThemeVariant.Dark
                                : ThemeVariant.Default;
                }
            }
            catch { }

            // 上一次是不是崩溃退出的？把摘要带上界面（用户截图就能带回线索）。
            try
            {
                string last = CrashLog.ReadLast(paths);
                if (!string.IsNullOrEmpty(last))
                {
                    shell.StartupError = "上次启动异常（已记录到 crash.log）：\n" + last;
                    log.Warn("检测到上次启动异常，详见 crash.log");
                }
            }
            catch { }

            if (!string.IsNullOrEmpty(startupError))
            {
                shell.StartupError = (shell.StartupError + "\n" + startupError).Trim();
                log.Warn("启动期有降级项：" + startupError.Replace("\n", " "));
            }

            log.Info("启动完成：状态目录 " + paths.Root);
            log.Info("下载目录 " + paths.DownloadDir + "，分片并发 " + settings.Threads
                + "，同时下载 " + settings.ParallelFiles + " 个文件");
            return shell;
        }

        /// <summary>
        /// 启动彻底失败时的兜底界面：**纯代码构建**，不读 XAML、不碰视图模型。
        /// 目的只有一个：把异常文本摆到屏幕上（可截图、可复制），而不是黑屏闪退。
        /// </summary>
        public static Control CreateFallback(Exception ex)
        {
            var text = new TextBlock
            {
                Text = "鸽子下载启动失败\n\n" + (ex != null ? ex.ToString() : "未知错误")
                    + "\n\n请把这段文字截图反馈；完整栈也已写入应用私有目录的 crash.log。",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.Parse("#FFE8EAF0")),
                Margin = new Thickness(18),
            };

            var scroll = new ScrollViewer
            {
                Content = text,
                Background = new SolidColorBrush(Color.Parse("#FF1A1D23")),
            };

            return scroll;
        }
    }
}
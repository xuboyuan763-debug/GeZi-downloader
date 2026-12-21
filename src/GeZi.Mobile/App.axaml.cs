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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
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
            var shell = AppBoot.Create(Services.MobilePaths.Current);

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
    /// </summary>
    public static class AppBoot
    {
        public static ShellViewModel Create(MobilePaths paths)
        {
            var settings = MobileSettings.Load(paths);
            var log = new LogHub(paths);
            var vault = new AccountVault(paths);
            var session = new PanSession(vault);

            // Core 里没有日志设施，只留了回调（见 SecretProtector.DiagSink），接到这里来。
            GeZi.Core.Support.SecretProtector.DiagSink = msg => log.Warn(msg);

            var shell = new ShellViewModel(paths, settings, vault, session, log);

            // 主题：跟随系统时交给 FluentTheme 的 Default，用户选了就钉死。
            try
            {
                if (Application.Current != null)
                {
                    Application.Current.RequestedThemeVariant =
                        string.Equals(settings.Theme, "Light", System.StringComparison.OrdinalIgnoreCase)
                            ? ThemeVariant.Light
                            : string.Equals(settings.Theme, "Dark", System.StringComparison.OrdinalIgnoreCase)
                                ? ThemeVariant.Dark
                                : ThemeVariant.Default;
                }
            }
            catch { }

            log.Info("启动完成：状态目录 " + paths.Root);
            log.Info("下载目录 " + paths.DownloadDir + "，分片并发 " + settings.Threads
                + "，同时下载 " + settings.ParallelFiles + " 个文件");
            return shell;
        }
    }
}
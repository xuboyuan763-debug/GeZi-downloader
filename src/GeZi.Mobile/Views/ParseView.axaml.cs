// GeZi —— 多网盘下载器 (Multi-cloud downloader)
// Copyright (C) 2026  Yi Yuan
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using GeZi.Mobile.ViewModels;

namespace GeZi.Mobile.Views
{
    /// <summary>
    /// 解析页的交互补充。
    /// <para>
    /// 「进入目录」和「全选」放在代码后置里，而不是绑 Command：
    /// 这两个动作需要**当前行/整个列表**作为参数，而 Avalonia 的
    /// <c>$parent</c> 相对绑定在 DataTemplate 里既啰嗦又容易在重构时静默失效。
    /// 一行代码后置比一串相对绑定路径更不容易坏。
    /// </para>
    /// </summary>
    public partial class ParseView : UserControl
    {
        public ParseView()
        {
            InitializeComponent();
        }

        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }

        private async void OnEnterDir(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            var row = button != null ? button.DataContext as ShareRow : null;
            var vm = DataContext as ParseViewModel;
            if (row == null || vm == null)
                return;
            await vm.OpenRowAsync(row);
        }

        private void OnSelectAll(object sender, RoutedEventArgs e)
        {
            var vm = DataContext as ParseViewModel;
            if (vm == null)
                return;
            // 反向操作：已经全选就全不选（手机上「全选」按钮再点一次当「取消全选」用）。
            bool anyUnselected = vm.Items.Any(i => !i.IsDir && !i.IsSelected);
            foreach (var i in vm.Items)
            {
                if (!i.IsDir)
                    i.IsSelected = anyUnselected;
            }
        }
    }
}

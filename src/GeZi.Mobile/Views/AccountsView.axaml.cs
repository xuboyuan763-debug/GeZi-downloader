// GeZi —— 多网盘下载器 (Multi-cloud downloader)
// Copyright (C) 2026  Yi Yuan
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using GeZi.Mobile.ViewModels;

namespace GeZi.Mobile.Views
{
    /// <summary>账号页的交互：卡片里的三个按钮。</summary>
    public partial class AccountsView : UserControl
    {
        public AccountsView()
        {
            InitializeComponent();
        }

        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }

        private static PanAccountRow RowOf(object sender)
        {
            var control = sender as Control;
            return control != null ? control.DataContext as PanAccountRow : null;
        }

        private void OnSave(object sender, RoutedEventArgs e)
        {
            var vm = DataContext as AccountsViewModel;
            var row = RowOf(sender);
            if (vm != null && row != null && row.SaveCommand != null)
                row.SaveCommand.Execute(null);
        }

        private async void OnPaste(object sender, RoutedEventArgs e)
        {
            var vm = DataContext as AccountsViewModel;
            var row = RowOf(sender);
            if (vm != null && row != null)
                await vm.PasteIntoAsync(row);
        }

        private void OnWebLogin(object sender, RoutedEventArgs e)
        {
            var row = RowOf(sender);
            if (row != null && row.WebLoginCommand != null)
                row.WebLoginCommand.Execute(null);
        }

        private void OnLogout(object sender, RoutedEventArgs e)
        {
            var row = RowOf(sender);
            if (row != null && row.LogoutCommand != null)
                row.LogoutCommand.Execute(null);
        }
    }
}

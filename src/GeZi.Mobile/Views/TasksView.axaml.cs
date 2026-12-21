// GeZi —— 多网盘下载器 (Multi-cloud downloader)
// Copyright (C) 2026  Yi Yuan
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using GeZi.Mobile.Services;
using GeZi.Mobile.ViewModels;

namespace GeZi.Mobile.Views
{
    /// <summary>任务页：行级动作走代码后置（取当前行的 <see cref="MobileTask"/> 最直接）。</summary>
    public partial class TasksView : UserControl
    {
        public TasksView()
        {
            InitializeComponent();
        }

        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }

        private DownloadCenter Center
        {
            get
            {
                var shell = DataContext as ShellViewModel;
                return shell != null ? shell.Center : null;
            }
        }

        private static MobileTask RowOf(object sender)
        {
            var control = sender as Control;
            return control != null ? control.DataContext as MobileTask : null;
        }

        private void OnPause(object sender, RoutedEventArgs e)
        {
            var c = Center;
            if (c != null) c.Pause(RowOf(sender));
        }

        private void OnResume(object sender, RoutedEventArgs e)
        {
            var c = Center;
            if (c != null) c.Resume(RowOf(sender));
        }

        private void OnCancel(object sender, RoutedEventArgs e)
        {
            var c = Center;
            if (c != null) c.Cancel(RowOf(sender));
        }

        private void OnCancelAll(object sender, RoutedEventArgs e)
        {
            var c = Center;
            if (c != null) c.CancelAll();
        }

        private void OnClear(object sender, RoutedEventArgs e)
        {
            var c = Center;
            if (c != null) c.ClearFinished();
        }

        // ---- 平板右栏（选中任务详情）的三个按钮 ----

        private void OnDetailPause(object sender, RoutedEventArgs e)
        {
            var shell = DataContext as ShellViewModel;
            if (shell != null && shell.SelectedTask != null)
                shell.Center.Pause(shell.SelectedTask);
        }

        private void OnDetailResume(object sender, RoutedEventArgs e)
        {
            var shell = DataContext as ShellViewModel;
            if (shell != null && shell.SelectedTask != null)
                shell.Center.Resume(shell.SelectedTask);
        }

        private void OnDetailCancel(object sender, RoutedEventArgs e)
        {
            var shell = DataContext as ShellViewModel;
            if (shell != null && shell.SelectedTask != null)
                shell.Center.Cancel(shell.SelectedTask);
        }
    }
}

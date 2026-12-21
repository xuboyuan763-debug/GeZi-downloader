// GeZi —— 多网盘下载器 (Multi-cloud downloader)
// Copyright (C) 2026  Yi Yuan
// SPDX-License-Identifier: AGPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using GeZi.Mobile.ViewModels;

namespace GeZi.Mobile.Views
{
    /// <summary>
    /// 主壳（页签容器）。
    /// <para>
    /// 另外负责把**平台能力**注入视图模型：剪贴板读取、目录选择。
    /// 这两个都得从 <see cref="TopLevel"/> 拿（Android 上等于当前的 Activity），
    /// 所以只能在「已经挂到可视树」之后做，构造里拿不到。
    /// </para>
    /// </summary>
    public partial class MainView : UserControl
    {
        private bool _wired;

        public MainView()
        {
            InitializeComponent();
        }

        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }

        protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);

            // 只注入一次：切页签不会重建可视树，但重复挂树（比如窗口重建）会。
            if (_wired)
                return;

            var shell = DataContext as ShellViewModel;
            var top = TopLevel.GetTopLevel(this);
            if (shell == null || top == null)
                return;

            _wired = true;

            // 平板判定的唯一来源：可用宽度。首次挂树先推一次（否则首帧会按手机版式画一下再跳），
            // 之后跟着窗口尺寸变化走（平板横竖屏、分屏多任务都会触发）。
            shell.SetViewport(Bounds.Width);
            SizeChanged += (s2, e) => shell.SetViewport(e.NewSize.Width);

            shell.Parse.ClipboardReader = () => ReadClipboardAsync(top);
            shell.Accounts.ClipboardReader = () => ReadClipboardAsync(top);
            shell.SettingsVm.DirectoryPicker = () => PickFolderAsync(top);
            shell.Parse.QRCodePicker = () => PickImageFileAsync(top);
        }

        private static async Task<string> ReadClipboardAsync(TopLevel top)
        {
            try
            {
                var clipboard = top.Clipboard;
                if (clipboard == null)
                    return null;
                return await clipboard.GetTextAsync().ConfigureAwait(true);
            }
            catch
            {
                // Android 10+ 后台读剪贴板会被系统拒绝 —— 当作「没取到」，由界面提示用户。
                return null;
            }
        }

        /// <summary>
        /// 挑一张图片给二维码识别用。Android 上走系统相册/文件选择器（SAF），
        /// 拿到的 IStorageFile 用 TryGetLocalPath 折成本地路径 —— 识别本身在
        /// Providers.Qr.QrDecoder 里（SkiaSharp 解码 + ZXing 多轮尝试）。
        /// </summary>
        private static async Task<string> PickImageFileAsync(TopLevel top)
        {
            try
            {
                var provider = top.StorageProvider;
                if (provider == null || !provider.CanOpen)
                    return null;

                var files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "选择二维码图片",
                    AllowMultiple = false,
                    FileTypeFilter = new[]
                    {
                        new FilePickerFileType("图片")
                        {
                            Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.gif" },
                            MimeTypes = new[] { "image/*" },
                        },
                    },
                }).ConfigureAwait(true);

                if (files == null || files.Count == 0)
                    return null;

                return files[0].TryGetLocalPath();
            }
            catch
            {
                return null;
            }
        }

        private static async Task<string> PickFolderAsync(TopLevel top)
        {
            try
            {
                var provider = top.StorageProvider;
                if (provider == null || !provider.CanPickFolder)
                    return null;

                var folders = await provider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = "选择下载目录",
                    AllowMultiple = false,
                }).ConfigureAwait(true);

                if (folders == null || folders.Count == 0)
                    return null;

                return folders[0].TryGetLocalPath();
            }
            catch
            {
                return null;
            }
        }
    }
}
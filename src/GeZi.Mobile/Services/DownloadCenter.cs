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
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using GeZi.Core.Api;
using GeZi.Core.Models;
using GeZi.Core.Support;
using GeZi.DownloadEngine;
using GeZi.DownloadEngine.Models;
using GeZi.DownloadEngine.Storage;
using GeZi.Mobile.Services;
using GeZi.Providers;

namespace GeZi.Mobile.Services
{
    /// <summary>移动端任务状态（桌面端的 6 个状态在这里合并到 8 个，语义对齐）。</summary>
    public enum MobileTaskState
    {
        Queued = 0,
        Running = 1,
        Paused = 2,
        Done = 3,
        Failed = 4,
        Cancelled = 5,
    }

    /// <summary>
    /// 下载列表里的一行。
    /// <para>
    /// 桌面端的 <c>DownloadItem</c> 绑着「边下边播」「转存副本清理」等一堆 Windows 专属能力，
    /// 这里只留手机上真正有意义的：进度、速度、暂停/继续、取消、失败原因。
    /// </para>
    /// </summary>
    public sealed class MobileTask : ViewModels.ObservableObject
    {
        private double _percent;
        private long _done;
        private long _size;
        private double _speed;
        private MobileTaskState _state;
        private string _message = "";

        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public string Dest { get; set; } = "";
        public PanKind Kind { get; set; }

        /// <summary>引擎需要的字段（不在界面上直接绑）。</summary>
        public string Url { get; set; } = "";
        public DateTime UrlIssuedUtc { get; set; }
        public long? UrlExpiresUnix { get; set; }
        public string Md5 { get; set; }
        public string Sha1 { get; set; }
        public string Sha256 { get; set; }

        public PauseToken Pause { get; private set; } = new PauseToken();
        public CancellationTokenSource Cts { get; private set; }

        public long Size
        {
            get { return _size; }
            set { if (Set(ref _size, value)) { Raise("SizeText"); } }
        }

        public long Done
        {
            get { return _done; }
            set { if (Set(ref _done, value)) { Raise("DoneText"); } }
        }

        public double Percent
        {
            get { return _percent; }
            set { Set(ref _percent, value); }
        }

        public double Speed
        {
            get { return _speed; }
            set { if (Set(ref _speed, value)) { Raise("SpeedText"); } }
        }

        public MobileTaskState State
        {
            get { return _state; }
            set
            {
                if (Set(ref _state, value))
                {
                    Raise("StateText");
                    Raise("CanPause");
                    Raise("CanResume");
                    Raise("CanCancel");
                }
            }
        }

        public string Message
        {
            get { return _message; }
            set { Set(ref _message, value); }
        }

        public string SizeText { get { return Util.FormatSize(_size); } }
        public string DoneText { get { return Util.FormatSize(_done) + " / " + Util.FormatSize(_size); } }
        public string SpeedText { get { return _speed > 0 ? Util.FormatSize((long)_speed) + "/s" : ""; } }

        public string StateText
        {
            get
            {
                switch (_state)
                {
                    case MobileTaskState.Queued: return "排队中";
                    case MobileTaskState.Running: return "下载中";
                    case MobileTaskState.Paused: return "已暂停";
                    case MobileTaskState.Done: return "已完成";
                    case MobileTaskState.Failed: return "失败";
                    case MobileTaskState.Cancelled: return "已取消";
                    default: return "";
                }
            }
        }

        public bool CanPause { get { return _state == MobileTaskState.Running; } }
        public bool CanResume { get { return _state == MobileTaskState.Paused; } }
        public bool CanCancel
        {
            get
            {
                return _state == MobileTaskState.Running
                    || _state == MobileTaskState.Paused
                    || _state == MobileTaskState.Queued;
            }
        }

        internal CancellationToken BeginRun()
        {
            Cts = new CancellationTokenSource();
            Pause = new PauseToken();
            return Cts.Token;
        }

        internal void Abort()
        {
            try { if (Cts != null) Cts.Cancel(); } catch { }
        }
    }

    /// <summary>
    /// 移动端下载中心：队列 + 并发上限 + 暂停/取消。
    /// <para>
    /// 直接复用桌面端的 <see cref="FusionDownloader.DownloadAsync"/> —— 那 15k 行引擎
    /// （多连接分片、限速退避、链失效自愈、断点续传）一行没改就搬过来了，
    /// 这也是本次移植里"功能依赖"部分最省力的一处。
    /// </para>
    /// <para>
    /// 🚨 与桌面端的一处**有意差异**：不在这里调 <c>CleanupStoredAsync</c>（转存副本清理）。
    /// 手机上的下载经常被系统杀掉进程/切后台，清理时机不可靠；等下次进「账号」页时
    /// 由用户手动点「清理转存副本」更安全（宁可多占一点网盘，也不要误删用户文件）。
    /// </para>
    /// </summary>
    public sealed class DownloadCenter
    {
        private readonly AccountVault _vault;
        private readonly PanSession _session;
        private readonly MobilePaths _paths;
        private int _running;

        public ObservableCollection<MobileTask> Tasks { get; private set; }

        /// <summary>队列或状态有变化（平台层用它更新通知栏）。</summary>
        public event Action Changed;

        public DownloadCenter(AccountVault vault, PanSession session, MobilePaths paths)
        {
            _vault = vault;
            _session = session;
            _paths = paths;
            Tasks = new ObservableCollection<MobileTask>();
        }

        public MobileSettings Settings { get; set; }

        /// <summary>把一批已取到直链的文件加入队列。</summary>
        public void Enqueue(System.Collections.Generic.IEnumerable<DownloadLink> links,
            PanKind kind, bool fromShare)
        {
            if (links == null)
                return;

            foreach (var link in links)
            {
                if (link == null || string.IsNullOrWhiteSpace(link.DownloadUrl))
                    continue;

                string dir = _paths.DownloadDir;
                try { Directory.CreateDirectory(dir); }
                catch { }

                string safeName = PathUtil.SanitizeFileName(link.Name);
                if (string.IsNullOrWhiteSpace(safeName))
                    safeName = "未命名_" + DateTime.Now.ToString("HHmmss");

                string dest;
                try { dest = PathUtil.UniquePath(Path.Combine(dir, safeName)); }
                catch { dest = Path.Combine(dir, safeName); }

                var task = new MobileTask
                {
                    Name = link.Name ?? safeName,
                    Dest = dest,
                    Url = link.DownloadUrl,
                    UrlIssuedUtc = DateTime.UtcNow,
                    UrlExpiresUnix = LinkQuality.ExpiresUnix(link.DownloadUrl),
                    Size = link.Size,
                    Md5 = link.Md5,
                    Sha1 = link.Sha1,
                    Sha256 = link.Sha256,
                    Kind = kind,
                    State = MobileTaskState.Queued,
                    Message = fromShare ? "免转存直链" : "网盘直链",
                };

                Dispatcher.UIThread.Post(() => Tasks.Add(task));
                StartTask(task);
            }

            Notify();
        }

        private void StartTask(MobileTask task)
        {
            Task.Run(() => RunAsync(task));
        }

        private async Task RunAsync(MobileTask task)
        {
            // 并发闸：手机内存/发热受限，同时只跑 Settings.ParallelFiles 个文件。
            while (true)
            {
                int limit = Math.Max(1, Settings != null ? Settings.ParallelFiles : 2);
                if (Interlocked.CompareExchange(ref _running, 0, 0) < limit)
                    break;
                await Task.Delay(300).ConfigureAwait(false);
            }

            Interlocked.Increment(ref _running);
            var cancel = task.BeginRun();
            try
            {
                string cookie = CookieFor(task.Kind);
                var profile = PanClientProfile.For(task.Kind);
                int threads = Settings != null ? Settings.Threads : 32;

                var job = new DownloadJob
                {
                    Name = task.Name,
                    Url = task.Url,
                    Dest = task.Dest,
                    UrlIssuedUtc = task.UrlIssuedUtc,
                    UrlExpiresUnix = task.UrlExpiresUnix,
                    Cookie = cookie,
                    Referer = profile.Referer,
                    UserAgent = profile.DownloadUserAgent,
                    Origin = profile.Origin,
                    UseOpenSsl = false,   // Android 上没有 Windows 那条通道；UC 走托管 TLS（见 README）
                    UseH2 = H2Switch.Enabled,
                    Threads = threads,
                    MaxParallelCount = threads,
                    MaxTotalSpeedBytes = Settings != null ? Settings.MaxTotalSpeedBytes : 0,
                    PanKind = (int)task.Kind,
                    StrictVerify = Settings != null && Settings.StrictVerify,
                    Md5 = task.Md5,
                    Sha1 = task.Sha1,
                    Sha256 = task.Sha256,
                    PartsRoot = _paths.PartsDir,
                };

                SetState(task, MobileTaskState.Running);

                var progress = new Progress<DownloadProgress>(p =>
                {
                    if (p == null) return;
                    Dispatcher.UIThread.Post(() =>
                    {
                        task.Size = p.Total > 0 ? p.Total : task.Size;
                        task.Done = p.Done;
                        task.Percent = p.Percent;
                        task.Speed = p.DisplaySpeed > 0 ? p.DisplaySpeed : p.Speed;
                    });
                });

                var result = await FusionDownloader.DownloadAsync(
                    job, threads, progress, cancel, task.Pause,
                    StorageMode.Shared, 0, task.Md5, task.Sha1, task.Sha256).ConfigureAwait(false);

                if (result != null && result.Ok)
                {
                    SetState(task, MobileTaskState.Done, "已完成：" + task.Dest);
                    Dispatcher.UIThread.Post(() => { task.Percent = 100; task.Speed = 0; });
                }
                else if (cancel.IsCancellationRequested)
                {
                    SetState(task, MobileTaskState.Cancelled, "已取消");
                }
                else
                {
                    SetState(task, MobileTaskState.Failed, result != null ? result.Message : "下载失败");
                }
            }
            catch (OperationCanceledException)
            {
                SetState(task, MobileTaskState.Cancelled, "已取消");
            }
            catch (Exception ex)
            {
                SetState(task, MobileTaskState.Failed, "下载出错：" + ex.Message);
            }
            finally
            {
                Interlocked.Decrement(ref _running);
                Notify();
            }
        }

        private string CookieFor(PanKind kind)
        {
            var a = _vault.Get(kind);
            switch (kind)
            {
                case PanKind.Quark:
                case PanKind.Uc:
                    return a.Cookie ?? "";
                default:
                    // 阿里/迅雷的直链是签名 URL，不带别家 Cookie（理由同桌面端：不把登录态发给别家 CDN）
                    return "";
            }
        }

        public void Pause(MobileTask task)
        {
            if (task == null) return;
            task.Pause.Pause();
            task.State = MobileTaskState.Paused;
            Notify();
        }

        public void Resume(MobileTask task)
        {
            if (task == null) return;
            task.Pause.Resume();
            task.State = MobileTaskState.Running;
            Notify();
        }

        public void Cancel(MobileTask task)
        {
            if (task == null) return;
            task.Abort();
            task.Pause.Resume();   // 从暂停里也要能取消，否则会一直等着
            Notify();
        }

        public void CancelAll()
        {
            foreach (var t in Tasks)
            {
                if (t.CanCancel)
                    Cancel(t);
            }
        }

        public void ClearFinished()
        {
            for (int i = Tasks.Count - 1; i >= 0; i--)
            {
                var s = Tasks[i].State;
                if (s == MobileTaskState.Done || s == MobileTaskState.Failed || s == MobileTaskState.Cancelled)
                    Tasks.RemoveAt(i);
            }
            Notify();
        }

        private static void SetState(MobileTask task, MobileTaskState state, string message = null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                task.State = state;
                if (message != null)
                    task.Message = message;
                if (state != MobileTaskState.Running)
                    task.Speed = 0;
            });
        }

        private void Notify()
        {
            try { Changed?.Invoke(); } catch { }
        }
    }

    /// <summary>字节/速度的显示格式（和桌面端的写法保持一致：1024 进制、两位小数）。</summary>
    public static class Util
    {
        public static string FormatSize(long bytes)
        {
            if (bytes <= 0) return "0 B";
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double v = bytes;
            int i = 0;
            while (v >= 1024 && i < units.Length - 1)
            {
                v /= 1024;
                i++;
            }
            return i == 0 ? ((long)v) + " " + units[i] : v.ToString("0.00") + " " + units[i];
        }
    }
}
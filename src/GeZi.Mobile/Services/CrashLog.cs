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
using System.Text;
using System.Threading.Tasks;

namespace GeZi.Mobile.Services
{
    /// <summary>
    /// 崩溃落盘（2026-12-21 新增）。
    /// <para>
    /// 🚨 为什么需要它：Android 上一个未捕获异常就是「闪退」，进程直接消失，
    /// 用户能提供的信息只有「一点开就没了」—— 没有堆栈就没有办法修。
    /// 这里把三处兜底都挂上，把栈写进应用私有目录的 <c>crash.log</c>：
    /// </para>
    /// <list type="number">
    /// <item><see cref="AppDomain.UnhandledException"/> —— 主线程/后台线程未捕获异常</item>
    /// <item><see cref="TaskScheduler.UnobservedTaskException"/> —— 被吞掉的 Task 异常</item>
    /// <item>启动路径自己的 try/catch（见 <c>AppBoot</c>）—— 启动期异常</item>
    /// </list>
    /// <para>
    /// 下一次启动时 <see cref="ReadLast"/> 会把上次的崩溃摘要显示在界面顶部，
    /// 用户截图就能把原因带回来，不需要 adb logcat。
    /// </para>
    /// </summary>
    public static class CrashLog
    {
        private const int MaxKeep = 8 * 1024 * 4;   // 单份日志上限 32KB（只留最近几次）
        private static bool _installed;
        private static MobilePaths _paths;

        public static void Install(MobilePaths paths)
        {
            _paths = paths;
            if (_installed)
                return;
            _installed = true;

            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                Write("AppDomain", e.ExceptionObject as Exception);
            };

            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                Write("UnobservedTask", e.Exception);
                e.SetObserved();
            };
        }

        public static void Write(string where, Exception ex)
        {
            if (ex == null)
                return;

            try
            {
                string line = "==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                    + " [" + where + "] " + Environment.Version + Environment.NewLine
                    + ex.ToString() + Environment.NewLine + Environment.NewLine;

                var paths = _paths ?? MobilePaths.Current;
                string file = Path.Combine(paths.Root, "crash.log");

                // 只留最近一份、且不无限增长：超过上限就整体重置，另存一份 .1。
                var fi = new FileInfo(file);
                if (fi.Exists && fi.Length > MaxKeep)
                {
                    string bak = file + ".1";
                    if (File.Exists(bak))
                        File.Delete(bak);
                    File.Move(file, bak);
                }

                File.AppendAllText(file, line, Encoding.UTF8);
            }
            catch
            {
                // 连崩溃日志都写不出来时只能认了 —— 不允许在这里再抛。
            }
        }

        /// <summary>上次运行的崩溃摘要（没有则空串）。给界面顶部那条提示用。</summary>
        public static string ReadLast(MobilePaths paths)
        {
            try
            {
                string file = Path.Combine(paths.Root, "crash.log");
                if (!File.Exists(file))
                    return "";

                string text = File.ReadAllText(file, Encoding.UTF8);
                if (text.Length > 1200)
                    text = text.Substring(text.Length - 1200);

                int idx = text.LastIndexOf("====", StringComparison.Ordinal);
                string last = idx >= 0 ? text.Substring(idx) : text;

                // 只取第一行（时间 + 位置）和异常标题行，界面放不下整份栈。
                var lines = last.Split('\n');
                var sb = new StringBuilder();
                for (int i = 0; i < lines.Length && sb.Length < 320; i++)
                {
                    string l = lines[i].Trim();
                    if (l.Length == 0)
                        continue;
                    sb.Append(l);
                    if (i > 3 && l.Contains("---"))
                        break;
                    sb.Append('\n');
                }
                return sb.ToString().Trim();
            }
            catch
            {
                return "";
            }
        }

        public static void Clear(MobilePaths paths)
        {
            try
            {
                string file = Path.Combine(paths.Root, "crash.log");
                if (File.Exists(file))
                    File.Delete(file);
            }
            catch { }
        }
    }
}
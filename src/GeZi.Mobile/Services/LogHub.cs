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
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace GeZi.Mobile.Services
{
    /// <summary>
    /// 移动端日志（对应桌面端右下角日志区 + GeZi.log）。
    /// <para>
    /// 三件事：环形缓冲（给「日志」页看最近 300 条）、文件追加（排障用）、事件（灵动岛提示）。
    /// 手机上线上的日志必须**有上限**：桌面端可以滚几万行，Android 上无界集合会一直涨内存。
    /// </para>
    /// </summary>
    public sealed class LogHub
    {
        private const int MaxEntries = 300;

        private readonly MobilePaths _paths;
        private readonly List<string> _entries = new List<string>();
        private readonly object _lock = new object();

        public LogHub(MobilePaths paths)
        {
            _paths = paths;
        }

        /// <summary>新日志（可能来自任意线程）。</summary>
        public event Action<string> Appended;

        public IReadOnlyList<string> Entries
        {
            get
            {
                lock (_lock)
                {
                    return new List<string>(_entries);
                }
            }
        }

        public void Info(string message)
        {
            Write("信息", message);
        }

        public void Warn(string message)
        {
            Write("警告", message);
        }

        public void Error(string message)
        {
            Write("错误", message);
        }

        private void Write(string level, string message)
        {
            if (message == null)
                return;

            string line = DateTime.Now.ToString("MM-dd HH:mm:ss") + " [" + level + "] " + message;

            lock (_lock)
            {
                _entries.Add(line);
                if (_entries.Count > MaxEntries)
                    _entries.RemoveRange(0, _entries.Count - MaxEntries);
            }

            try
            {
                // 日志文件本身也要有上限：超过 2MB 就滚一份 .1（手机上不做无限追加）。
                var fi = new FileInfo(_paths.LogFile);
                if (fi.Exists && fi.Length > 2L * 1024 * 1024)
                {
                    string bak = _paths.LogFile + ".1";
                    if (File.Exists(bak))
                        File.Delete(bak);
                    File.Move(_paths.LogFile, bak);
                }
                File.AppendAllText(_paths.LogFile, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // 写日志失败不能影响业务（与桌面端 FileLog 的处理一致）。
            }

            try
            {
                var h = Appended;
                if (h != null)
                    h(line);
            }
            catch { }
        }
    }
}
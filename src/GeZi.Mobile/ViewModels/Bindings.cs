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
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows.Input;

namespace GeZi.Mobile.ViewModels
{
    /// <summary>
    /// 极简 MVVM 基类。
    /// <para>
    /// 桌面端用 WPF 自带绑定 + 手写 INotifyPropertyChanged；Android 端用 Avalonia 的反射绑定，
    /// 同样只需要属性变更通知。**故意不引 CommunityToolkit.Mvvm**：这个仓库的纪律是
    /// 「第三方依赖越少越好，能离线构建」，一个 60 行的基类不值得换一个包。
    /// </para>
    /// </summary>
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void Raise(string name)
        {
            var h = PropertyChanged;
            if (h != null)
                h(this, new PropertyChangedEventArgs(name));
        }

        /// <summary>值变了才通知；返回是否真的变了（调用方据此决定要不要连带刷新派生属性）。</summary>
        protected bool Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string name = null)
        {
            if (Equals(field, value))
                return false;
            field = value;
            Raise(name);
            return true;
        }
    }

    /// <summary>同步命令。</summary>
    public sealed class RelayCommand : ICommand
    {
        private readonly Action _run;
        private readonly Func<bool> _can;

        public RelayCommand(Action run, Func<bool> can = null)
        {
            _run = run;
            _can = can;
        }

        public event EventHandler CanExecuteChanged;

        public bool CanExecute(object parameter)
        {
            return _can == null || _can();
        }

        public void Execute(object parameter)
        {
            _run();
        }

        public void RaiseCanExecuteChanged()
        {
            var h = CanExecuteChanged;
            if (h != null)
                h(this, EventArgs.Empty);
        }
    }

    /// <summary>带参数的命令（页签切换、列表行操作这类需要知道「点了哪一个」的场合）。</summary>
    public sealed class RelayCommand<T> : ICommand
    {
        private readonly Action<T> _run;
        private readonly Func<T, bool> _can;

        public RelayCommand(Action<T> run, Func<T, bool> can = null)
        {
            _run = run;
            _can = can;
        }

        public event EventHandler CanExecuteChanged;

        public bool CanExecute(object parameter)
        {
            if (_can == null)
                return true;
            return _can(Convert(parameter));
        }

        public void Execute(object parameter)
        {
            _run(Convert(parameter));
        }

        private static T Convert(object parameter)
        {
            if (parameter is T)
                return (T)parameter;
            try
            {
                return (T)System.Convert.ChangeType(parameter, typeof(T));
            }
            catch
            {
                return default(T);
            }
        }

        public void RaiseCanExecuteChanged()
        {
            var h = CanExecuteChanged;
            if (h != null)
                h(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// 异步命令：执行期间自动禁用自己（防连点），异常统一交给 <paramref name="onError"/>，
    /// 绝不把未观察的 Task 异常丢到 UI 线程外。
    /// </summary>
    public sealed class AsyncCommand : ICommand
    {
        private readonly Func<Task> _run;
        private readonly Func<bool> _can;
        private readonly Action<Exception> _onError;
        private bool _busy;

        public AsyncCommand(Func<Task> run, Func<bool> can = null, Action<Exception> onError = null)
        {
            _run = run;
            _can = can;
            _onError = onError;
        }

        public event EventHandler CanExecuteChanged;

        public bool IsBusy { get { return _busy; } }

        public bool CanExecute(object parameter)
        {
            if (_busy)
                return false;
            return _can == null || _can();
        }

        public async void Execute(object parameter)
        {
            if (!CanExecute(parameter))
                return;

            _busy = true;
            RaiseCanExecuteChanged();
            try
            {
                await _run().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                if (_onError != null)
                    _onError(ex);
            }
            finally
            {
                _busy = false;
                RaiseCanExecuteChanged();
            }
        }

        public void RaiseCanExecuteChanged()
        {
            var h = CanExecuteChanged;
            if (h != null)
                h(this, EventArgs.Empty);
        }
    }
}
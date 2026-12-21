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

namespace GeZi.Core.Support
{
    /// <summary>
    /// 平台级「机密盒子」。（2026-12-21 第二轮：DPAPI 的 Android 平替）
    /// <para>
    /// 桌面端这件事由 Windows DPAPI 干（作用域 CurrentUser，密钥由系统托管）。
    /// Android 上的**官方对等物不是「自己用随机文件当密钥」，而是 Android Keystore**：
    /// 密钥由 TEE/StrongBox 保管、不可导出、随应用卸载销毁，加解密走
    /// <c>Cipher("AES/GCM/NoPadding")</c>。密码箱的强度直接取决于「密钥能不能被应用读出来」——
    /// 文件里存一份密钥，等于把锁和钥匙放同一个抽屉。
    /// </para>
    /// <para>
    /// 所以这里把「加解密」抽象成接口，由平台层注入实现（见 <see cref="SecretCipherHost"/>）：
    /// Android → Keystore；Windows → DPAPI（在 SecretProtector 里）；其余平台 → 内置 AES-GCM 兜底。
    /// </para>
    /// </summary>
    public interface ISecretCipher
    {
        /// <summary>这个实现是否可用（例如设备没有 Keystore 时返回 false，由上层退回兜底实现）。</summary>
        bool IsAvailable { get; }

        /// <summary>给诊断页看的一句话（"Android Keystore(AES/GCM)" 之类）。</summary>
        string Describe { get; }

        /// <summary>加密。失败抛异常（调用方必须 fail-closed，绝不落明文）。</summary>
        byte[] Encrypt(byte[] plain);

        /// <summary>解密。解不开返回 null（调用方按「未登录」处理，不抛）。</summary>
        byte[] Decrypt(byte[] stored);
    }

    /// <summary>
    /// 平台机密盒子的注入点。
    /// <para>
    /// 🚨 注入必须发生在**任何账号档案被读写之前**：<c>AccountVault</c> 构造时就会解密已有档案。
    /// Android 侧在 <c>MainActivity.OnCreate</c> 里、构造 Avalonia App 之前完成注入。
    /// </para>
    /// </summary>
    public static class SecretCipherHost
    {
        private static ISecretCipher _current;

        /// <summary>当前平台实现（null = 用 SecretProtector 内置的兜底实现）。</summary>
        public static ISecretCipher Current
        {
            get { return _current; }
            set { _current = value; }
        }

        public static string Describe
        {
            get
            {
                try
                {
                    var c = _current;
                    return c != null && c.IsAvailable ? c.Describe : "内置 AES-GCM（文件密钥）";
                }
                catch
                {
                    return "未知";
                }
            }
        }
    }
}
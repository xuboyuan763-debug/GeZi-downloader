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
using GeZi.Core.Support;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;

namespace GeZi.Android
{
    /// <summary>
    /// DPAPI 的 Android 对等物：**Android Keystore + AES-256-GCM**。
    /// <para>
    /// 桌面端把 Cookie 交给 Windows DPAPI（密钥由系统托管、作用域当前用户）。
    /// Android 上的等价物不是「自己在文件里放一把随机密钥」（那等于把锁和钥匙放同一个抽屉），
    /// 而是 Android Keystore：
    /// </para>
    /// <list type="bullet">
    /// <item>密钥生成在 Keystore 里，默认不可导出（TEE/StrongBox 支持时密钥材料根本不出安全硬件）；</item>
    /// <item>加解密通过 <c>Cipher("AES/GCM/NoPadding")</c> 在系统侧完成，应用只拿到密文；</item>
    /// <item>密钥随应用卸载/设备重置销毁 —— 与 DPAPI 的「换机器解不开」语义一致。</item>
    /// </list>
    /// <para>
    /// 存储格式：<c>iv(12) || ciphertext+tag</c>，外层仍是 <c>enc:v1:</c> + base64
    /// （由 <see cref="SecretProtector"/> 负责，这里只处理字节）。
    /// </para>
    /// <para>
    /// ⚠️ 若设备不支持 AES-256（极老的低端机），<see cref="IsAvailable"/> 会返回 false，
    /// 上层自动退回 <c>SecretProtector</c> 内置的 AES-GCM（文件密钥）—— 功能不丢，只是弱一档。
    /// </para>
    /// </summary>
    public sealed class KeystoreSecretCipher : ISecretCipher
    {
        private const string KeyStoreName = "AndroidKeyStore";
        private const string Alias = "gezi.secret.v1";
        private const string Transformation = "AES/GCM/NoPadding";
        private const int TagBits = 128;
        private const int IvBytes = 12;

        private static readonly object Gate = new object();
        private static bool _probed;
        private static bool _available;
        private static string _probeError = "";

        public string Describe
        {
            get { return "Android Keystore (AES-256-GCM, alias=" + Alias + ")"; }
        }

        public bool IsAvailable
        {
            get
            {
                lock (Gate)
                {
                    if (!_probed)
                    {
                        _available = Probe(out _probeError);
                        _probed = true;
                    }
                    return _available;
                }
            }
        }

        private bool Probe(out string error)
        {
            error = "";
            try
            {
                var ks = global::Java.Security.KeyStore.GetInstance(KeyStoreName);
                ks.Load(null);
                if (!ks.ContainsAlias(Alias))
                {
                    // 第一次运行：把密钥造出来。只在生成阶段检查一次；之后只读。
                    using (var gen = KeyGenerator.GetInstance("AES", KeyStoreName))
                    {
                        var builder = new global::Android.Security.Keystore.KeyGenParameterSpec.Builder(
                            Alias, (global::Android.Security.Keystore.KeyStorePurpose)3 /* Encrypt|Decrypt */);
                        builder.SetBlockModes(new[] { "GCM" });
                        builder.SetEncryptionPaddings(new[] { "NONE" });
                        builder.SetKeySize(256);
                        gen.Init(builder.Build());
                        gen.GenerateKey();
                    }
                }

                // 真用一次，确认这个 Keystore 真的能跑 GCM（有些定制 ROM 会在这里抛）。
                byte[] probe = EncryptRaw(new byte[] { 1, 2, 3 });
                return probe != null && probe.Length > IvBytes;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public byte[] Encrypt(byte[] plain)
        {
            var packed = EncryptRaw(plain);
            if (packed == null)
                throw new SecretProtector.SecretProtectionException(
                    "Android Keystore 加密失败（密钥不可用），已拒绝保存明文", null);
            return packed;
        }

        public byte[] Decrypt(byte[] stored)
        {
            try
            {
                if (stored == null || stored.Length <= IvBytes)
                    return null;

                var iv = new byte[IvBytes];
                Array.Copy(stored, 0, iv, 0, IvBytes);
                var cipherText = new byte[stored.Length - IvBytes];
                Array.Copy(stored, IvBytes, cipherText, 0, cipherText.Length);

                var key = LoadKey();
                if (key == null)
                    return null;

                using (var cipher = Cipher.GetInstance(Transformation))
                {
                    // 2 = DECRYPT_MODE。用 (CipherMode)2 而不是枚举成员名：
                    // Xamarin 绑定里这个枚举叫 CipherMode，成员名跨版本改过，
                    // 而 JDK 的常量值（ENCRYPT_MODE=1 / DECRYPT_MODE=2）永远不变。
                    cipher.Init((CipherMode)2, key, new GCMParameterSpec(TagBits, iv));
                    return cipher.DoFinal(cipherText);
                }
            }
            catch
            {
                // 解不开（密钥被清、设备重置、数据损坏）→ 返回 null，由上层按「未登录」处理。
                return null;
            }
        }

        private byte[] EncryptRaw(byte[] plain)
        {
            try
            {
                var key = LoadKey();
                if (key == null)
                    return null;

                using (var cipher = Cipher.GetInstance(Transformation))
                {
                    cipher.Init((CipherMode)1, key);
                    var body = cipher.DoFinal(plain ?? Array.Empty<byte>());
                    var iv = cipher.GetIV();
                    if (iv == null || iv.Length == 0)
                        return null;

                    var packed = new byte[iv.Length + body.Length];
                    Array.Copy(iv, 0, packed, 0, iv.Length);
                    Array.Copy(body, 0, packed, iv.Length, body.Length);
                    return packed;
                }
            }
            catch
            {
                return null;
            }
        }

        private Java.Security.IKey LoadKey()
        {
            try
            {
                var ks = global::Java.Security.KeyStore.GetInstance(KeyStoreName);
                ks.Load(null);
                // KeyStore.GetKey 的静态类型是 Java.Security.IKey（SecretKey 的父接口）。
                return ks.GetKey(Alias, null) as Java.Security.IKey;
            }
            catch
            {
                return null;
            }
        }
    }
}
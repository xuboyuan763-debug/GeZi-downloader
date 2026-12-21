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

#if !NETFRAMEWORK
using System;
using System.Numerics;
using System.Security.Cryptography;

namespace GeZi.Providers.Aliyun
{
    /// <summary>
    /// 阿里云盘设备签名 —— **Android / net8.0 的纯托管 secp256k1 ECDSA**。
    /// <para>
    /// 为什么要写这一份（而不是继续用 <c>ECDsaCng</c> 或框架的 <c>ECDsa</c>）：
    /// </para>
    /// <list type="number">
    /// <item><c>ECDsaCng</c> 是 Windows CNG 的包装类，net8.0 里根本没有这个类型；</item>
    /// <item>net8.0 的 <c>System.Security.Cryptography.ECDsa</c> 在非 Windows 上走 OpenSSL，
    ///       secp256k1 的密钥导入/签名在不同 Android 系统自带的 OpenSSL 版本上表现不一致
    ///       （部分版本直接拒绝该曲线），把它放到线上等于赌设备；</item>
    /// <item>签名只做一次（每次「创建设备会话」），纯托管实现的性能完全够用，
    ///       而确定性由自检（<see cref="AliyunSignature.SelfCheck"/>）保证。</item>
    /// </list>
    /// <para>
    /// 本文件只提供两个私有方法，公开 API（<c>Sign</c> / <c>DerivePublicKeyHex</c> /
    /// <c>NewPrivateKeyHex</c> / <c>SelfCheck</c>）与 net48 完全一致；
    /// 曲线常量、点运算、模逆、字节序转换全部复用 AliyunSignature.cs 里已有的实现，
    /// 所以两条分支的数学基础是同一份代码，不存在「两套实现各自漂移」的风险。
    /// </para>
    /// </summary>
    public static partial class AliyunSignature
    {
        /// <summary>
        /// 用私钥对**摘要**做 secp256k1 ECDSA，返回 r‖s（各 32 字节大端）。
        /// <para>
        /// 算法（与 RFC 6979 的普通 ECDSA 一致，只是 k 用 CSPRNG 随机取，不做确定性派生）：
        /// k ∈ [1, n-1]；R = k·G；r = R.x mod n；s = k⁻¹·(z + r·d) mod n。
        /// </para>
        /// <para>
        /// ⚠️ 这里**故意不做 low-s 归一化**：归一化放在 <c>Sign</c> 里与 net48 相同的公共段做，
        /// 因为 recovery id 必须按最终的 s 计算，两处都改容易改出不一致。
        /// </para>
        /// <para>
        /// z 的取值：摘要正好 32 字节（256 bit）= 曲线阶的位长，所以直接把摘要当大端整数用，
        /// 与 CNG 的 SignHash（把摘要原样当 e）完全一致。
        /// </para>
        /// </summary>
        private static byte[] SignHashManaged(BigInteger d, byte[] digest)
        {
            BigInteger z = ToBigInteger(digest, 0, digest.Length);
            var kBuf = new byte[32];

            using (var rng = RandomNumberGenerator.Create())
            {
                while (true)
                {
                    rng.GetBytes(kBuf);
                    BigInteger k = ToBigInteger(kBuf, 0, kBuf.Length);
                    // k 必须落在 [1, n-1]：取到边界值直接重来（概率可忽略，但不能漏）。
                    if (k.Sign <= 0 || k >= N)
                        continue;

                    Point rPoint = Multiply(k, BasePoint());
                    if (rPoint.IsInfinity)
                        continue;

                    BigInteger r = Mod(rPoint.X, N);
                    if (r.IsZero)
                        continue;

                    BigInteger s = Mod(ModInverse(k, N) * Mod(z + r * d, N), N);
                    if (s.IsZero)
                        continue;

                    var raw = new byte[64];
                    Array.Copy(ToBigEndian(r, 32), 0, raw, 0, 32);
                    Array.Copy(ToBigEndian(s, 32), 0, raw, 32, 32);
                    return raw;
                }
            }
        }

        /// <summary>
        /// 标准 ECDSA 验签（纯托管），只给自检用。
        /// <para>
        /// w = s⁻¹ mod n；u1 = e·w；u2 = r·w；R = u1·G + u2·Q；判定 <c>R.x ≡ r (mod n)</c>。
        /// 与 <c>ECDsaCng.VerifyHash</c> 的语义相同；r/s 越界、R 为无穷远都直接判失败。
        /// </para>
        /// <para>
        /// ⚠️ 签名可能被 low-s 归一化过（s → n−s），这里**不做**任何 s 方向的假设：
        /// 验签公式对 (r, n−s) 依然成立（等价于对签名点取负，R.x 不变），
        /// 所以归一化过的签名照样能验过。
        /// </para>
        /// </summary>
        private static bool VerifyHashManaged(byte[] pubX, byte[] pubY, byte[] digest,
            BigInteger r, BigInteger s)
        {
            if (r.Sign <= 0 || r >= N || s.Sign <= 0 || s >= N)
                return false;

            var q = new Point
            {
                X = ToBigInteger(pubX, 0, pubX.Length),
                Y = ToBigInteger(pubY, 0, pubY.Length),
            };
            if (q.IsInfinity)
                return false;

            BigInteger e = ToBigInteger(digest, 0, digest.Length);
            BigInteger w = ModInverse(s, N);
            BigInteger u1 = Mod(e * w, N);
            BigInteger u2 = Mod(r * w, N);

            Point point = Add(Multiply(u1, BasePoint()), Multiply(u2, q));
            if (point.IsInfinity)
                return false;

            return Mod(point.X, N) == Mod(r, N);
        }
    }
}
#endif
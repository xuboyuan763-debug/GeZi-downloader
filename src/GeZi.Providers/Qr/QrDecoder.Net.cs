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
using System.IO;
using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace GeZi.Providers.Qr
{
    /// <summary>
    /// <see cref="QrDecoder"/> 的 Android / net8.0 实现：图片解码换成 SkiaSharp，解码仍交给 ZXing。
    /// <para>
    /// 为什么不能直接复用 net48 那份：它整条链路都建立在 <c>System.Drawing.Bitmap</c> 上
    /// （GDI+ 的 Graphics/LockBits/ColorMatrix）。net8 里 System.Drawing.Common 自 6.0 起
    /// **只支持 Windows**，Android 上一调用就 PlatformNotSupportedException。
    /// </para>
    /// <para>
    /// 等价实现的分工：
    /// </para>
    /// <list type="number">
    /// <item><b>读图</b>：<c>SKBitmap.Decode</c>（png/jpg/bmp/gif/webp 都能读，与 GDI+ 覆盖面相当）；</item>
    /// <item><b>缩放</b>：画到 BGRA8888 里顺便完成「超大图等比缩小」和「放大 2×」；</item>
    /// <item><b>灰度/对比度/二值化/反色/裁剪</b>：改在单通道 <see cref="Gray"/> 上做 ——
    ///       二维码解码只要亮度，没必要像 net48 那样每步都复制一张 32bpp 位图（也更省内存）；</item>
    /// <item><b>解码</b>：<c>RGBLuminanceSource(gray, w, h, Gray8)</c> + <c>BarcodeReaderGeneric</c>，
    ///       码制限制仍是 QR_CODE + CODE_128（<c>Formats</c>），六轮尝试顺序与 net48 完全一致。</item>
    /// </list>
    /// <para>
    /// 公开 API 的差异只有一条：net48 的 <c>Decode(Bitmap)</c> 在 net8 不存在（没有 Bitmap 这种类型），
    /// 换成 <c>Decode(SKBitmap)</c>。解出来的结果仍是同一个 <see cref="QrDecoder.Result"/>，
    /// 字段（Ok/Text/Format/Error/Attempt）与语义不变。
    /// </para>
    /// </summary>
    public static partial class QrDecoder
    {
        /// <summary>
        /// 从图片文件解码。读整个文件再解码（不是 SKBitmap.Decode(path)）——
        /// 这样本方法返回时文件句柄已经释放，用户可能马上要删/移这张图。
        /// </summary>
        public static Result DecodeFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return Fail("路径为空");
            if (!File.Exists(path))
                return Fail("文件不存在：" + path);

            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(path);
            }
            catch (Exception ex)
            {
                return Fail("图片读取失败：" + ex.Message);
            }

            return DecodeBytes(bytes);
        }

        /// <summary>
        /// 从内存字节解码（贴剪贴板图片、拍照结果、分享进来的图片都走这里，没有路径）。
        /// </summary>
        public static Result DecodeBytes(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
                return Fail("图片数据为空");

            SKBitmap bitmap;
            try
            {
                bitmap = SKBitmap.Decode(bytes);
            }
            catch (Exception ex)
            {
                return Fail("图片读取失败：" + ex.Message);
            }

            if (bitmap == null)
                return Fail("图片解析失败：不支持的图片格式");

            using (bitmap)
            {
                return Decode(bitmap);
            }
        }

        /// <summary>从已解码的位图解码（net48 的 <c>Decode(Bitmap)</c> 在 net8 的对等物）。</summary>
        public static Result Decode(SKBitmap source)
        {
            if (source == null || source.Width <= 0 || source.Height <= 0)
                return Fail("图片无效");

            try
            {
                using (var work = Normalize(source))
                {
                    Gray gray = ToGray(work);

                    // ---- 第 1 轮：原图 ----
                    var r = TryDecode(gray, "原图");
                    if (r != null) return r;

                    // ---- 第 2 轮：放大 ----
                    var up = Resize(gray, gray.Width * UpscaleFactor, gray.Height * UpscaleFactor);
                    r = TryDecode(up, "放大 " + UpscaleFactor + "×");
                    if (r != null) return r;

                    // ---- 第 3 轮：灰度增强对比 ----
                    var enhanced = Contrast(gray);
                    r = TryDecode(enhanced, "灰度增强");
                    if (r != null) return r;

                    // ---- 第 4 轮：二值化（Otsu 阈值，与 net48 同一个判定函数） ----
                    var bw = Binarize(enhanced);
                    r = TryDecode(bw, "二值化");
                    if (r != null) return r;

                    // ---- 第 5 轮：反转色（深色主题截图里的"反色二维码"） ----
                    var inverted = Invert(gray);
                    r = TryDecode(inverted, "反色");
                    if (r != null) return r;

                    // ---- 第 6 轮：中央裁剪（码只占画面一小块） ----
                    foreach (int keepPct in new[] { 80, 60, 40 })
                    {
                        var crop = CenterCrop(gray, keepPct);
                        if (crop == null) continue;
                        r = TryDecode(crop, "中央裁剪 " + keepPct + "%");
                        if (r != null) return r;
                    }
                }

                return Fail("没识别到二维码。试试换一张更清晰、二维码更完整的图。");
            }
            catch (Exception ex)
            {
                return Fail("解码出错：" + ex.GetType().Name + " " + ex.Message);
            }
        }

        // ---------------- 内部实现（SkiaSharp + 单通道灰度） ----------------

        /// <summary>单通道灰度图（每行 <see cref="Width"/> 字节，无 padding）。</summary>
        private sealed class Gray
        {
            public int Width;
            public int Height;
            public byte[] Data;
        }

        /// <summary>
        /// 归一化：超大图等比缩小（MaxSide / MaxPixels 两个约束与 net48 相同），
        /// 同时统一成 BGRA8888 并垫白底 —— 透明 PNG 不垫白底的话，
        /// 叠到黑底上算出来的亮度会把二维码的"白"读成黑，直接解不出来。
        /// </summary>
        private static SKBitmap Normalize(SKBitmap src)
        {
            int w = src.Width, h = src.Height;

            double scale = 1.0;
            if (w > MaxSide || h > MaxSide)
                scale = Math.Min((double)MaxSide / w, (double)MaxSide / h);
            if ((long)(w * scale) * (long)(h * scale) > MaxPixels)
                scale = Math.Sqrt((double)MaxPixels / ((long)w * h));

            int tw = Math.Max(1, (int)(w * scale));
            int th = Math.Max(1, (int)(h * scale));

            var info = new SKImageInfo(tw, th, SKColorType.Bgra8888, SKAlphaType.Unpremul);
            var dst = new SKBitmap(info);
            using (var canvas = new SKCanvas(dst))
            using (var paint = new SKPaint { FilterQuality = SKFilterQuality.High })
            {
                canvas.Clear(SKColors.White);
                canvas.DrawBitmap(src, new SKRect(0, 0, tw, th), paint);
            }
            return dst;
        }

        /// <summary>
        /// BGRA8888 → 灰度。权重用 BT.601（0.299/0.587/0.114），
        /// 与 net48 那条 ColorMatrix 的系数一致 —— 同一张图在两个目标上得到的灰度值只差舍入。
        /// <para>
        /// 用 <c>GetPixelSpan()</c> 而不是 <c>Pixels</c>：后者会额外分配 width*height*4 的
        /// SKColor[]（4000×4000 就是 64 MB），Android 上没必要为一次亮度计算付出这个峰值。
        /// 注意行跨度按 <c>RowBytes</c> 走，不能假设等于 Width*4。
        /// </para>
        /// </summary>
        private static Gray ToGray(SKBitmap bmp)
        {
            var g = new Gray
            {
                Width = bmp.Width,
                Height = bmp.Height,
                Data = new byte[bmp.Width * bmp.Height],
            };

            var pixels = bmp.GetPixelSpan();
            int rowBytes = bmp.RowBytes;
            int i = 0;
            for (int y = 0; y < bmp.Height; y++)
            {
                int row = y * rowBytes;
                for (int x = 0; x < bmp.Width; x++, i++)
                {
                    int o = row + x * 4;          // Bgra8888：B,G,R,A
                    int b = pixels[o], gr = pixels[o + 1], r = pixels[o + 2];
                    g.Data[i] = (byte)((r * 77 + gr * 150 + b * 29) >> 8);
                }
            }
            return g;
        }

        /// <summary>
        /// 双线性放大。net48 那份用 GDI+ 的 HighQualityBicubic；这里用双线性是因为
        /// 二维码放大只需要"模块别糊成一团"，双线性在灰度上足够，且比三次插值省一半计算。
        /// </summary>
        private static Gray Resize(Gray src, int w, int h)
        {
            var dst = new Gray { Width = w, Height = h, Data = new byte[w * h] };
            double sx = (double)src.Width / w;
            double sy = (double)src.Height / h;

            for (int y = 0; y < h; y++)
            {
                double fy = (y + 0.5) * sy - 0.5;
                int y0 = (int)Math.Floor(fy);
                double ty = fy - y0;
                int y1 = Math.Min(src.Height - 1, Math.Max(0, y0 + 1));
                y0 = Math.Min(src.Height - 1, Math.Max(0, y0));

                int drow = y * w;
                for (int x = 0; x < w; x++)
                {
                    double fx = (x + 0.5) * sx - 0.5;
                    int x0 = (int)Math.Floor(fx);
                    double tx = fx - x0;
                    int x1 = Math.Min(src.Width - 1, Math.Max(0, x0 + 1));
                    x0 = Math.Min(src.Width - 1, Math.Max(0, x0));

                    int p00 = src.Data[y0 * src.Width + x0];
                    int p10 = src.Data[y0 * src.Width + x1];
                    int p01 = src.Data[y1 * src.Width + x0];
                    int p11 = src.Data[y1 * src.Width + x1];

                    double top = p00 + (p10 - p00) * tx;
                    double bottom = p01 + (p11 - p01) * tx;
                    dst.Data[drow + x] = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(top + (bottom - top) * ty)));
                }
            }
            return dst;
        }

        /// <summary>
        /// 对比度增强：围绕 128 拉开 1.6 倍（与 net48 的 ColorMatrix 同一个系数，
        /// 那个值当时是拿扫描件/截图实测选出来的）。
        /// </summary>
        private static Gray Contrast(Gray src)
        {
            const double c = 1.6;
            var dst = new Gray { Width = src.Width, Height = src.Height, Data = new byte[src.Data.Length] };
            for (int i = 0; i < src.Data.Length; i++)
            {
                double v = 128.0 + (src.Data[i] - 128.0) * c;
                dst.Data[i] = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(v)));
            }
            return dst;
        }

        /// <summary>Otsu 大津法二值化（阈值计算复用 net48 那个 <c>OtsuThreshold</c>，同一份判定）。</summary>
        private static Gray Binarize(Gray gray)
        {
            var hist = new int[256];
            for (int i = 0; i < gray.Data.Length; i++) hist[gray.Data[i]]++;

            int threshold = OtsuThreshold(hist, gray.Data.Length);

            var dst = new Gray { Width = gray.Width, Height = gray.Height, Data = new byte[gray.Data.Length] };
            for (int i = 0; i < gray.Data.Length; i++)
                dst.Data[i] = gray.Data[i] >= threshold ? (byte)255 : (byte)0;
            return dst;
        }

        /// <summary>灰度反转（处理"反色二维码"）。</summary>
        private static Gray Invert(Gray src)
        {
            var dst = new Gray { Width = src.Width, Height = src.Height, Data = new byte[src.Data.Length] };
            for (int i = 0; i < src.Data.Length; i++)
                dst.Data[i] = (byte)(255 - src.Data[i]);
            return dst;
        }

        /// <summary>按百分比取中央区域（<paramref name="keepPct"/> = 保留边长百分比）。</summary>
        private static Gray CenterCrop(Gray src, int keepPct)
        {
            int cw = src.Width * keepPct / 100;
            int ch = src.Height * keepPct / 100;
            if (cw < 32 || ch < 32) return null;             // 太小没意义
            if (cw >= src.Width && ch >= src.Height) return null;

            int x0 = (src.Width - cw) / 2;
            int y0 = (src.Height - ch) / 2;

            var dst = new Gray { Width = cw, Height = ch, Data = new byte[cw * ch] };
            for (int y = 0; y < ch; y++)
                Array.Copy(src.Data, (y0 + y) * src.Width + x0, dst.Data, y * cw, cw);
            return dst;
        }

        /// <summary>
        /// 单次解码尝试；失败返回 null（不抛异常，避免噪声图打断整条链）。
        /// 用 <c>RGBLuminanceSource</c> 直接把灰度字节交给 ZXing，省掉"位图 → ZXing 内部亮度源"
        /// 那一层转换；<c>BarcodeReaderGeneric</c> 是不依赖 System.Drawing 的跨平台读取器。
        /// </summary>
        private static Result TryDecode(Gray gray, string attempt)
        {
            try
            {
                var reader = new BarcodeReaderGeneric
                {
                    // 只认需要的码制：范围越窄，误识别概率越低、速度越快
                    Options = new DecodingOptions
                    {
                        PossibleFormats = Formats,
                        // 二维码在照片里常有倾斜；开这两项让定位图形更易被找到
                        TryHarder = true,
                        TryInverted = false,   // 反色我们自己单独做一轮（更可控）
                    },
                    AutoRotate = true,
                };

                var source = new RGBLuminanceSource(gray.Data, gray.Width, gray.Height,
                    RGBLuminanceSource.BitmapFormat.Gray8);

                var res = reader.Decode(source);
                if (res == null || string.IsNullOrEmpty(res.Text)) return null;

                return new Result
                {
                    Ok = true,
                    Text = res.Text,
                    Format = res.BarcodeFormat.ToString(),
                    Attempt = attempt,
                };
            }
            catch
            {
                return null;
            }
        }
    }
}
#endif
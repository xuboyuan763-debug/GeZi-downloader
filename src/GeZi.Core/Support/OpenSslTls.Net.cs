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
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;

namespace GeZi.Core.Support
{
    /// <summary>
    /// <c>OpenSslTls</c> 的 net8.0 实现（Android 移植新增）。
    /// <para>
    /// 桌面端那份是「P/Invoke 固化的 OpenSSL 3.5.7」—— 存在的唯一理由是
    /// <c>pan.quark.cn</c> / <c>pc-api.uc.cn</c> 的前置 ALB 按 TLS ClientHello 的
    /// supported_groups 扩展大小过滤（阈值约 1600 字节），Windows SChannel 握手达不到。
    /// Android 上加载不了 x64 的 Windows DLL，那条通道整份不编译（见 OpenSslTls.cs 的
    /// <c>#if NETFRAMEWORK</c>）。
    /// </para>
    /// <para>
    /// 这里用托管 <see cref="SocketsHttpHandler"/> 顶替同一个公开契约：
    /// 同样的 <c>Response</c> / <c>StreamResult</c> / <c>OpenChunkStream</c> 形状，
    /// 同样的调用点（UC 的 API 与 CDN 分片）不改一行。
    /// </para>
    /// <para>
    /// ⚠️ <b>这是移植里唯一一处「行为可能不同、且必须在真机验证」的地方</b>：
    /// Android 的 .NET TLS 栈走的是 BoringSSL（不是 Windows SChannel），
    /// ClientHello 形状不同 —— 有可能正好通过了那道过滤，也可能被 RST。
    /// 代码层面已经把两条路都留着：失败时上层会拿到 HTTP 层错误并给出真实原因，
    /// 不会静默当成「链接失效」。
    /// </para>
    /// </summary>
    public static class OpenSslTls
    {
        /// <summary>托管通道永远可用（只要运行时在）。</summary>
        public static bool IsAvailable
        {
            get { return true; }
        }

        /// <summary>给诊断页看的通道标识。</summary>
        public static string VersionString
        {
            get { return "SslStream(托管/" + Environment.Version + ")"; }
        }

        /// <summary>托管通道没有探测失败这一说。</summary>
        public static string ProbeError
        {
            get { return ""; }
        }

        /// <summary>单次响应体上限（与桌面端一致：超过就标记 Truncated，绝不无声截断）。</summary>
        private const int MaxResponseBytes = 32 * 1024 * 1024;

        private static readonly HttpClient Client = CreateClient();

        private static HttpClient CreateClient()
        {
            var handler = new SocketsHttpHandler
            {
                // 不解压：调用方按原始载荷处理（与桌面端通道行为一致）。
                AutomaticDecompression = DecompressionMethods.None,
                UseCookies = false,
                AllowAutoRedirect = false,
                ConnectTimeout = TimeSpan.FromSeconds(20),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),

                // 🚨 TLS 参数**显式**给全，不吃运行时默认值：
                //   · ALPN 只谈 http/1.1 —— 桌面端那条 OpenSSL 通道本来就是 h1，
                //     混进 h2 会让「同一条链在两端行为不同」，排查时无从对照；
                //   · 禁止重协商（网盘 API 不需要，且它是历史攻击面）；
                //   · 吊销检查关掉：桌面 OpenSSL 通道也只做链验证，两端保持一致。
                SslOptions = new SslClientAuthenticationOptions
                {
                    ApplicationProtocols = new List<SslApplicationProtocol> { SslApplicationProtocol.Http11 },
                    AllowRenegotiation = false,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                },
            };
            var client = new HttpClient(handler);
            // 单请求超时由每个调用点的 CancellationToken 控制，别让 HttpClient 整体掐断长传输。
            client.Timeout = Timeout.InfiniteTimeSpan;
            return client;
        }

        /// <summary>
        /// TLS 通道自检（2026-12-21 新增）：对目标主机做一次真实的握手，把协商结果交回来。
        /// <para>
        /// 为什么需要：桌面端必须走 OpenSSL 3.5.7，是因为 <c>pan.quark.cn</c> / <c>pc-api.uc.cn</c>
        /// 的 ALB 按 ClientHello 的 supported_groups 大小过滤（阈值约 1600 字节）。
        /// Android 的 .NET 用系统 TLS 栈（BoringSSL/Conscrypt），ClientHello 形状完全不同 ——
        /// **能不能过那道过滤，只有真机握手才知道**。这里把「协议版本 / 密码套件 / ALPN」报出来，
        /// 让用户（或日志）能一眼看出这台设备谈成了什么，而不是靠猜。
        /// </para>
        /// </summary>
        public static string Probe(string host, int port = 443)
        {
            if (string.IsNullOrEmpty(host))
                return "主机名为空";

            try
            {
                using (var tcp = new TcpClient())
                {
                    var task = tcp.ConnectAsync(host, port);
                    if (!task.Wait(15000))
                        return "连接超时（15s）";

                    using (var ssl = new SslStream(tcp.GetStream(), false))
                    {
                        ssl.AuthenticateAsClient(new SslClientAuthenticationOptions
                        {
                            TargetHost = host,
                            ApplicationProtocols = new List<SslApplicationProtocol> { SslApplicationProtocol.Http11 },
                            AllowRenegotiation = false,
                            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                        });

                        string alpn = ssl.NegotiatedApplicationProtocol == SslApplicationProtocol.Http11
                            ? "http/1.1"
                            : ssl.NegotiatedApplicationProtocol.ToString();

                        var cert = ssl.RemoteCertificate as X509Certificate2;
                        return host + " → " + ssl.SslProtocol
                            + "，套件 " + ssl.NegotiatedCipherSuite
                            + "，ALPN " + alpn
                            + "，证书 " + (cert != null ? cert.GetNameInfo(X509NameType.SimpleName, false) : "?");
                    }
                }
            }
            catch (Exception ex)
            {
                var inner = ex is AggregateException && ex.InnerException != null ? ex.InnerException : ex;
                return host + " 握手失败：" + inner.Message;
            }
        }

        // ---------------- 响应类型（与桌面端逐字段对齐） ----------------

        /// <summary>一次请求的结果。</summary>
        public sealed class Response
        {
            /// <summary>HTTP 状态码（-1 = 没拿到响应）。</summary>
            public int StatusCode = -1;

            /// <summary>完整响应头原文（含多行 <c>Set-Cookie</c>）。</summary>
            public string RawHeaders = "";

            /// <summary>响应体（已按 Content-Length / chunked 处理）。</summary>
            public string Body = "";

            /// <summary>从响应头里解析出的所有 Set-Cookie（只取名字=值，不含属性）。</summary>
            public readonly List<KeyValuePair<string, string>> Cookies =
                new List<KeyValuePair<string, string>>();

            /// <summary>响应体是否可能被截断（读满上限仍未结束）。</summary>
            public bool Truncated;

            public bool Ok { get { return StatusCode >= 200 && StatusCode < 400; } }
        }

        /// <summary>「边读边写」的结果。</summary>
        public sealed class StreamResult
        {
            public int StatusCode = -1;
            public string RawHeaders = "";
            public long ContentLength = -1;
            public long ContentRangeStart = -1;
            public long ContentRangeTotal = -1;
            public long Written;
            public bool Truncated;
        }

        /// <summary>分片流：由调用方决定读多少、何时停。</summary>
        public sealed class OpenChunkStream : Stream
        {
            private readonly Stream _inner;
            private readonly HttpResponseMessage _response;
            private long _remaining;
            private long _read;
            private bool _disposed;

            internal OpenChunkStream(HttpResponseMessage response, Stream inner,
                long rangeStart, long rangeTotal, string etag, string lastModified, long expected)
            {
                _response = response;
                _inner = inner;
                StatusCode = (int)response.StatusCode;
                RawHeaders = BuildRawHeaders(response);
                ContentRangeStart = rangeStart;
                ContentRangeTotal = rangeTotal;
                ETag = etag;
                LastModified = lastModified;
                _remaining = expected > 0 ? expected : -1;
            }

            public int StatusCode { get; private set; }
            public string RawHeaders { get; private set; }
            public long ContentRangeStart { get; private set; }
            public long ContentRangeTotal { get; private set; }
            public string ETag { get; private set; }
            public string LastModified { get; private set; }

            /// <summary>已经吐出的字节数（看门狗用它判「有没有进展」）。</summary>
            public long BytesRead { get { return _read; } }

            public override bool CanRead { get { return !_disposed; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }

            public override long Position
            {
                get { throw new NotSupportedException(); }
                set { throw new NotSupportedException(); }
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (buffer == null) throw new ArgumentNullException("buffer");
                if (count == 0) return 0;
                if (_disposed) throw new ObjectDisposedException("OpenChunkStream");
                if (_remaining == 0) return 0;

                int want = count;
                if (_remaining > 0 && want > _remaining)
                    want = (int)_remaining;

                int n = _inner.Read(buffer, offset, want);
                if (n > 0)
                {
                    _read += n;
                    if (_remaining > 0) _remaining -= n;
                }
                return n;
            }

            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }

            protected override void Dispose(bool disposing)
            {
                if (!_disposed)
                {
                    _disposed = true;
                    if (disposing)
                    {
                        try { _inner.Dispose(); } catch { }
                        try { _response.Dispose(); } catch { }
                    }
                }
                base.Dispose(disposing);
            }
        }

        // ---------------- 请求 ----------------

        public static Response Get(string host, string pathAndQuery,
            IDictionary<string, string> headers = null, int timeoutMs = 20000)
        {
            return Send(host, "GET", pathAndQuery, headers, null, timeoutMs);
        }

        public static Response Post(string host, string pathAndQuery,
            IDictionary<string, string> headers = null, string jsonBody = null,
            int timeoutMs = 20000)
        {
            return Send(host, "POST", pathAndQuery, headers, jsonBody ?? "", timeoutMs);
        }

        /// <summary>发一次请求（内容整包读回内存）。</summary>
        public static Response Send(string host, string method, string pathAndQuery,
            IDictionary<string, string> headers, string body, int timeoutMs)
        {
            if (string.IsNullOrEmpty(host)) throw new ArgumentNullException("host");
            if (string.IsNullOrEmpty(method)) method = "GET";
            if (string.IsNullOrEmpty(pathAndQuery)) pathAndQuery = "/";
            if (!pathAndQuery.StartsWith("/")) pathAndQuery = "/" + pathAndQuery;

            var result = new Response();
            using (var cts = new CancellationTokenSource(timeoutMs > 0 ? timeoutMs : 20000))
            {
                using (var req = BuildRequest(host, method, pathAndQuery, headers, body))
                {
                    try
                    {
                        using (var resp = Client.Send(req, HttpCompletionOption.ResponseHeadersRead, cts.Token))
                        {
                            result.StatusCode = (int)resp.StatusCode;
                            result.RawHeaders = BuildRawHeaders(resp);
                            CollectCookies(resp, result.Cookies);

                            using (var s = resp.Content.ReadAsStream(cts.Token))
                            using (var ms = new MemoryStream())
                            {
                                byte[] buf = new byte[65536];
                                int n;
                                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                                {
                                    ms.Write(buf, 0, n);
                                    if (ms.Length >= MaxResponseBytes)
                                    {
                                        result.Truncated = true;
                                        break;
                                    }
                                }
                                result.Body = Encoding.UTF8.GetString(ms.ToArray());
                            }
                        }
                    }
                    catch (OperationCanceledException ex)
                    {
                        throw new IOException("请求超时（" + timeoutMs + " ms）", ex);
                    }
                }
            }
            return result;
        }

        /// <summary>边读边写的分片下载（UC 的 CDN 分片走这条）。</summary>
        public static StreamResult DownloadTo(string host, string pathAndQuery,
            IDictionary<string, string> headers, long maxBytes, Stream output,
            int timeoutMs, int readTimeoutMs = 0)
        {
            if (string.IsNullOrEmpty(host)) throw new ArgumentNullException("host");
            if (output == null) throw new ArgumentNullException("output");
            if (maxBytes < 0) maxBytes = 0;

            var result = new StreamResult();
            using (var cts = new CancellationTokenSource(timeoutMs > 0 ? timeoutMs : 20000))
            using (var req = BuildRequest(host, "GET", pathAndQuery, headers, null))
            using (var resp = Client.Send(req, HttpCompletionOption.ResponseHeadersRead, cts.Token))
            {
                result.StatusCode = (int)resp.StatusCode;
                result.RawHeaders = BuildRawHeaders(resp);
                result.ContentLength = resp.Content.Headers.ContentLength ?? -1;
                ParseContentRange(resp, result);

                using (var s = resp.Content.ReadAsStream(cts.Token))
                {
                    byte[] buf = new byte[65536];
                    while (result.Written < maxBytes)
                    {
                        int want = (int)Math.Min(buf.Length, maxBytes - result.Written);
                        int n = s.Read(buf, 0, want);
                        if (n <= 0)
                            break;
                        output.Write(buf, 0, n);
                        result.Written += n;
                    }
                }
            }
            return result;
        }

        /// <summary>交出一个分片 Stream（引擎自己控制读的节奏）。</summary>
        public static OpenChunkStream OpenChunk(string host, string pathAndQuery,
            IDictionary<string, string> headers, int timeoutMs, int readTimeoutMs = 0,
            long expectedBytes = 0)
        {
            var cts = new CancellationTokenSource(timeoutMs > 0 ? timeoutMs : 20000);
            HttpResponseMessage resp = null;
            Stream stream = null;
            try
            {
                var req = BuildRequest(host, "GET", pathAndQuery, headers, null);
                resp = Client.Send(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                stream = resp.Content.ReadAsStream(cts.Token);

                long rangeStart = -1, rangeTotal = -1;
                var cr = resp.Content.Headers.ContentRange;
                if (cr != null)
                {
                    if (cr.From.HasValue) rangeStart = cr.From.Value;
                    if (cr.Length.HasValue) rangeTotal = cr.Length.Value;
                }
                string etag = resp.Headers.ETag != null ? resp.Headers.ETag.Tag : null;
                string lastMod = resp.Content.Headers.LastModified.HasValue
                    ? resp.Content.Headers.LastModified.Value.ToString("R", CultureInfo.InvariantCulture)
                    : null;

                var chunk = new OpenChunkStream(resp, stream, rangeStart, rangeTotal, etag, lastMod, expectedBytes);
                resp = null;   // 所有权交给 chunk
                stream = null;
                return chunk;
            }
            finally
            {
                if (stream != null) { try { stream.Dispose(); } catch { } }
                if (resp != null) { try { resp.Dispose(); } catch { } }
                cts.Dispose();
            }
        }

        // ---------------- 内部 ----------------

        private static HttpRequestMessage BuildRequest(string host, string method,
            string pathAndQuery, IDictionary<string, string> headers, string body)
        {
            var req = new HttpRequestMessage(new HttpMethod(method ?? "GET"),
                "https://" + host + pathAndQuery);

            if (body != null)
                req.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));

            if (headers != null)
            {
                foreach (var kv in headers)
                {
                    if (string.IsNullOrEmpty(kv.Key))
                        continue;

                    // Host / Content-Length / Connection 由 handler 自己管，硬塞会被拒。
                    if (string.Equals(kv.Key, "Host", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(kv.Key, "Content-Length", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(kv.Key, "Connection", StringComparison.OrdinalIgnoreCase))
                        continue;

                    bool added = req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                    if (!added && req.Content != null)
                        req.Content.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                }
            }

            return req;
        }

        private static string BuildRawHeaders(HttpResponseMessage resp)
        {
            var sb = new StringBuilder(512);
            sb.Append("HTTP/").Append(resp.Version).Append(' ').Append((int)resp.StatusCode)
              .Append(' ').Append(resp.ReasonPhrase ?? "").Append("\r\n");

            foreach (var h in resp.Headers)
                foreach (var v in h.Value)
                    sb.Append(h.Key).Append(": ").Append(v).Append("\r\n");

            if (resp.Content != null)
                foreach (var h in resp.Content.Headers)
                    foreach (var v in h.Value)
                        sb.Append(h.Key).Append(": ").Append(v).Append("\r\n");

            return sb.ToString();
        }

        private static void CollectCookies(HttpResponseMessage resp,
            List<KeyValuePair<string, string>> sink)
        {
            IEnumerable<string> values;
            if (!resp.Headers.TryGetValues("Set-Cookie", out values))
                return;

            foreach (var raw in values)
            {
                if (string.IsNullOrEmpty(raw))
                    continue;
                int semi = raw.IndexOf(';');
                string pair = semi >= 0 ? raw.Substring(0, semi) : raw;
                int eq = pair.IndexOf('=');
                if (eq <= 0)
                    continue;
                sink.Add(new KeyValuePair<string, string>(
                    pair.Substring(0, eq).Trim(), pair.Substring(eq + 1).Trim()));
            }
        }

        private static void ParseContentRange(HttpResponseMessage resp, StreamResult result)
        {
            var cr = resp.Content.Headers.ContentRange;
            if (cr == null)
                return;
            if (cr.From.HasValue)
                result.ContentRangeStart = cr.From.Value;
            if (cr.Length.HasValue)
                result.ContentRangeTotal = cr.Length.Value;
        }
    }
}

#endif
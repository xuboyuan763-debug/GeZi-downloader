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
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

#if NETFRAMEWORK
using System.Web.Script.Serialization;
#else
using System.Text.Json;
#endif

namespace GeZi.Core.Api
{
    /// <summary>
    /// JSON 解析/序列化的**唯一**实现点（Android 移植新增）。
    /// <para>
    /// 桌面端（net48）用框架自带的 <c>JavaScriptSerializer</c>；Android 端（net8.0）
    /// 用 <c>System.Text.Json</c>。两边的产物形状必须完全一致，否则上层
    /// <see cref="PanJson"/> 的"宽容取值"会在 Android 上静默拿到 null：
    /// </para>
    /// <list type="bullet">
    /// <item>对象 → <c>Dictionary&lt;string, object&gt;</c>（不区分大小写，见下）</item>
    /// <item>数组 → <c>object[]</c>（不是 <c>List&lt;object&gt;</c> —— <see cref="PanJson.AsArray"/> 只认数组）</item>
    /// <item>整数 → <c>long</c>；小数 → <c>double</c>；字符串/布尔/null 原样</item>
    /// </list>
    /// <para>
    /// ⚠️ 字典用 <see cref="StringComparer.Ordinal"/>：网盘接口的字段名大小写是固定的，
    /// 曾经出现过用忽略大小写比较把 <c>file_name</c> 和 <c>FileName</c> 混在一起的隐患，
    /// 这里显式钉死区分大小写，行为和 <c>JavaScriptSerializer</c> 一致。
    /// </para>
    /// </summary>
    public static class JsonBridge
    {
        /// <summary>解析成 <c>Dictionary&lt;string, object&gt;</c> / <c>object[]</c> / 基本类型。失败返回 null。</summary>
        public static object Deserialize(string json)
        {
            if (string.IsNullOrEmpty(json))
                return null;
            try
            {
#if NETFRAMEWORK
                return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json);
#else
                using (var doc = JsonDocument.Parse(json, new JsonDocumentOptions
                {
                    MaxDepth = 256,
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                }))
                {
                    return FromElement(doc.RootElement);
                }
#endif
            }
            catch
            {
                // 与 net48 行为一致：解析失败不抛，返回 null 由上层判空。
                return null;
            }
        }

        /// <summary>把 <c>Dictionary&lt;string, object&gt;</c> / <c>object[]</c> / 基本类型写回 JSON 文本。</summary>
        public static string Serialize(object o)
        {
#if NETFRAMEWORK
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(o);
#else
            var sb = new StringBuilder(256);
            Write(sb, o);
            return sb.ToString();
#endif
        }

#if !NETFRAMEWORK
        private static object FromElement(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                {
                    var d = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (var p in e.EnumerateObject())
                        d[p.Name] = FromElement(p.Value);
                    return d;
                }
                case JsonValueKind.Array:
                {
                    var items = new List<object>();
                    foreach (var it in e.EnumerateArray())
                        items.Add(FromElement(it));
                    return items.ToArray();
                }
                case JsonValueKind.String:
                    return e.GetString();
                case JsonValueKind.True:
                    return true;
                case JsonValueKind.False:
                    return false;
                case JsonValueKind.Number:
                {
                    long l;
                    if (e.TryGetInt64(out l))
                        return l;
                    double dbl;
                    if (e.TryGetDouble(out dbl))
                        return dbl;
                    // 超出 double 范围的大整数：保留原文，由 AsLong/AsString 走字符串解析。
                    return e.GetRawText();
                }
                default:
                    return null;
            }
        }

        private static void Write(StringBuilder sb, object o)
        {
            if (o == null)
            {
                sb.Append("null");
                return;
            }

            var s = o as string;
            if (s != null)
            {
                WriteString(sb, s);
                return;
            }

            if (o is bool)
            {
                sb.Append(((bool)o) ? "true" : "false");
                return;
            }

            if (o is int || o is long || o is short || o is byte)
            {
                sb.Append(Convert.ToString(o, CultureInfo.InvariantCulture));
                return;
            }

            if (o is double || o is float || o is decimal)
            {
                double d = Convert.ToDouble(o, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d))
                    sb.Append("null");
                else
                    sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }

            var dict = o as IDictionary<string, object>;
            if (dict != null)
            {
                sb.Append('{');
                bool first = true;
                foreach (var kv in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(sb, kv.Key);
                    sb.Append(':');
                    Write(sb, kv.Value);
                }
                sb.Append('}');
                return;
            }

            var arr = o as IEnumerable;
            if (arr != null)
            {
                sb.Append('[');
                bool first = true;
                foreach (var it in arr)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    Write(sb, it);
                }
                sb.Append(']');
                return;
            }

            // 兜底：未知类型当字符串写，绝不把异常抛给调用方。
            WriteString(sb, Convert.ToString(o, CultureInfo.InvariantCulture));
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20)
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
#endif
    }
}
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace CadTranslate.Core
{
    public static class HttpHelpers
    {
        static HttpHelpers()
        {
            // 允许 TLS1.2（.NET Framework 4.7 以下默认可能只开启 SSL3/TLS1.0）
            try
            {
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; // Tls12
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288; // Tls13（若系统不支持会被忽略/可能异常，包在 try 里）
                ServicePointManager.Expect100Continue = false;
            }
            catch { }
            try { ServicePointManager.DefaultConnectionLimit = 64; } catch { }
        }

        public static string Send(string method, string url, IDictionary<string, string> headers, string body, int timeoutSeconds)
        {
            if (string.IsNullOrWhiteSpace(url)) throw new TranslateException("API 地址为空");
            HttpWebRequest req;
            try
            {
                var u = new Uri(url);
                req = (HttpWebRequest)WebRequest.Create(u);
            }
            catch (Exception ex)
            {
                throw new TranslateException("API 地址格式错误：" + url + " （" + ex.Message + "）", ex);
            }
            req.Method = method ?? "GET";
            req.Timeout = Math.Max(3000, timeoutSeconds * 1000);
            req.ReadWriteTimeout = Math.Max(5000, timeoutSeconds * 1000);
            req.AllowAutoRedirect = true;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            req.KeepAlive = true;
            var hasUa = false;
            if (headers != null)
            {
                foreach (var kv in headers)
                {
                    if (string.IsNullOrEmpty(kv.Key)) continue;
                    var k = kv.Key.Trim();
                    if (k.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) { req.ContentType = kv.Value; continue; }
                    if (k.Equals("Accept", StringComparison.OrdinalIgnoreCase)) { req.Accept = kv.Value; continue; }
                    if (k.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)) { req.UserAgent = kv.Value; hasUa = true; continue; }
                    if (k.Equals("Host", StringComparison.OrdinalIgnoreCase)) continue;
                    req.Headers[k] = kv.Value ?? "";
                }
            }
            if (!hasUa) req.UserAgent = "CadTranslate/1.0";
            try
            {
                if (body != null)
                {
                    var bytes = Encoding.UTF8.GetBytes(body);
                    using (var s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
                }
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var rs = resp.GetResponseStream())
                using (var sr = new StreamReader(rs, Encoding.UTF8))
                {
                    return sr.ReadToEnd();
                }
            }
            catch (WebException wex)
            {
                string detail = wex.Message;
                try
                {
                    if (wex.Response != null)
                    {
                        using (var er = (HttpWebResponse)wex.Response)
                        using (var rs = er.GetResponseStream())
                        using (var sr = new StreamReader(rs, Encoding.UTF8))
                        {
                            var t = sr.ReadToEnd();
                            if (!string.IsNullOrEmpty(t)) detail = "HTTP " + (int)er.StatusCode + " " + Trim(t, 500);
                        }
                    }
                    else if (wex.Status == WebExceptionStatus.Timeout)
                    {
                        detail = "请求超时（" + timeoutSeconds + " 秒）。可在服务设置中增大超时时间或检查网络/代理。";
                    }
                }
                catch { }
                throw new TranslateException(detail, wex);
            }
            catch (Exception ex)
            {
                throw new TranslateException(ex.Message, ex);
            }
        }

        private static string Trim(string s, int n)
        {
            if (s == null) return "";
            s = s.Replace("\r", " ").Replace("\n", " ");
            return s.Length > n ? s.Substring(0, n) + "..." : s;
        }

        public static void ApplyHeaderLines(IDictionary<string, string> headers, string lines)
        {
            if (string.IsNullOrWhiteSpace(lines)) return;
            foreach (var raw in lines.Replace("\r", "").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int i = line.IndexOfAny(new[] { ':', '：' });
                if (i <= 0) continue;
                var k = line.Substring(0, i).Trim();
                var v = line.Substring(i + 1).Trim();
                headers[k] = v;
            }
        }

        public static string BuildFormUrlEncoded(IDictionary<string, string> data)
        {
            return string.Join("&", data.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value ?? "")));
        }
    }

    /// <summary>简单 JSON 字符串数组的解析，用于批量翻译返回。</summary>
    public static class BatchJson
    {
        /// <summary>解析 ["a","b"] 或 {"0":"a"} 或 {"translations":[...]} 。失败返回 null。</summary>
        public static List<string> ParseStringArray(string s, int expected)
        {
            if (s == null) return null;
            s = s.Trim();
            if (s.Length == 0) return null;
            // 去掉围栏
            var cleaned = s;
            int fence = cleaned.IndexOf("```", StringComparison.Ordinal);
            if (fence >= 0)
            {
                int nl = cleaned.IndexOf('\n', fence + 3);
                int end = cleaned.IndexOf("```", fence + 3);
                if (nl > 0 && end > nl) cleaned = cleaned.Substring(nl + 1, end - nl - 1).Trim();
                else
                {
                    // 没有换行（例如 ```json[...]```），跳过语言标记
                    var rest = cleaned.Substring(fence + 3).TrimStart();
                    int lb = rest.IndexOf('['); int lb2 = rest.IndexOf('{');
                    int first = lb >= 0 && (lb2 < 0 || lb < lb2) ? lb : lb2;
                    if (first > 0) rest = rest.Substring(first);
                    int e2 = rest.LastIndexOf("```", StringComparison.Ordinal);
                    if (e2 >= 0) rest = rest.Substring(0, e2);
                    cleaned = rest.Trim();
                }
            }
            // 去掉思考段
            int t1 = cleaned.LastIndexOf("</think>", StringComparison.OrdinalIgnoreCase);
            if (t1 >= 0) cleaned = cleaned.Substring(t1 + "</think>".Length).Trim();
            object obj;
            try { obj = Json.Deserialize(cleaned); } catch { obj = null; }
            if (obj == null)
            {
                // 尝试截取第一个 [ 到最后一个 ]
                int a = cleaned.IndexOf('[');
                int b = cleaned.LastIndexOf(']');
                if (a >= 0 && b > a)
                {
                    try { obj = Json.Deserialize(cleaned.Substring(a, b - a + 1)); } catch { obj = null; }
                }
                if (obj == null) return null;
            }
            var list = obj as System.Collections.IList;
            if (list != null && !(obj is string))
            {
                if (expected == 0 && list.Count == 0) return new List<string>();
                var res = new List<string>();
                foreach (var it in list)
                {
                    if (it == null) { res.Add(null); continue; }
                    var d = it as Dictionary<string, object>;
                    if (d != null)
                    {
                        string v = null;
                        object tmp;
                        foreach (var key in new[] { "t", "text", "translation", "译文", "value" })
                            if (d.TryGetValue(key, out tmp)) { v = Json.ScalarToString(tmp); break; }
                        res.Add(v);
                    }
                    else if (it is System.Collections.IDictionary)
                    {
                        res.Add(null);
                    }
                    else res.Add(Json.ScalarToString(it));
                }
                return res;
            }
            return null;
        }
    }
}

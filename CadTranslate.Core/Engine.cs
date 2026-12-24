using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace CadTranslate.Core
{
    /// <summary>一处图纸文字的翻译工作项：原文 -> 译文。标签用于标识回填目标。</summary>
    public class TranslateItem
    {
        public string Tag;
        public string Source;
        public string Translation;
        public string Error;
        public bool FromCache;
        public string Core;          // 翻译后的核心文本（不含前缀/后缀）
        public string Prefix;
        public string Suffix;
        public string Kind; // single / batch
    }

    public class TranslateOptions
    {
        public string SourceLanguage = "auto";
        public string TargetLanguage = "zh-CN";
        public int BatchSize = 25;
        public int BatchMaxChars = 6000;
        public int Concurrency = 2;
        public int MaxRetries = 2;
        public bool UseCache = true;
        public bool UseGlossary = true;
        /// <summary>允许合并为批量的大模型调用（LLM）。</summary>
        public bool AllowBatchLlm = true;
        /// <summary>允许机器翻译类按编号合并（前提是设置里开启，且服务不是 LLM）。</summary>
        public bool AllowBatchMt = false;
        public int ShortTextLength = 60;
    }

    public class TranslateProgress
    {
        public int Done;
        public int Total;
        public int Failed;
        public string Message;
        public string CurrentText;
    }

    /// <summary>翻译缓存（内存 + 文件持久化）。</summary>
    public class TranslationCache
    {
        private readonly Dictionary<string, string> _map = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly object _lock = new object();
        private bool _dirty;
        public bool Loaded { get; private set; }

        public static string MakeKey(string providerType, string model, string text, string target)
        {
            return providerType + "|" + (model ?? "") + "|" + LanguagePair(target) + "|" + text;
        }

        private static string LanguagePair(string target) { return target ?? ""; }

        public void Load()
        {
            if (Loaded) return;
            Loaded = true;
            try
            {
                var path = SettingsStore.CachePath;
                if (!System.IO.File.Exists(path)) return;
                var data = SettingsStore.LoadJson<CacheFile>(path);
                if (data == null || data.Items == null) return;
                lock (_lock)
                {
                    foreach (var kv in data.Items) _map[kv.Key] = kv.Value;
                }
            }
            catch { }
        }

        public bool TryGet(string key, out string value)
        {
            lock (_lock) return _map.TryGetValue(key, out value);
        }

        public void Set(string key, string value)
        {
            if (key == null) return;
            lock (_lock)
            {
                _map[key] = value ?? "";
                _dirty = true;
            }
        }

        public void Save()
        {
            if (!_dirty) return;
            try
            {
                CacheFile data;
                lock (_lock)
                {
                    data = new CacheFile { Items = new Dictionary<string, string>(_map) };
                    _dirty = false;
                }
                // 限制大小，最多保留最近 20000 条
                if (data.Items.Count > 20000)
                {
                    var drop = data.Items.Keys.Take(data.Items.Count - 20000).ToList();
                    foreach (var k in drop) data.Items.Remove(k);
                }
                SettingsStore.SaveJson(SettingsStore.CachePath, data);
            }
            catch { }
        }

        public void Clear()
        {
            lock (_lock) { _map.Clear(); _dirty = true; }
        }
    }

    public class CacheFile
    {
        public Dictionary<string, string> Items = new Dictionary<string, string>();
    }

    /// <summary>编号分段编解码：把多条短文本合并成 “[[0]]文本[[1]]文本” 发机器翻译，再拆开。</summary>
    public static class NumberedTextCodec
    {
        public static string Encode(IList<string> parts)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < parts.Count; i++)
            {
                if (i > 0) sb.Append('\n');
                sb.Append("[[").Append(i).Append("]]").Append(Clean(parts[i]));
            }
            return sb.ToString();
        }

        private static string Clean(string s)
        {
            return (s ?? "").Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
        }

        public static List<string> Decode(string combined, int expected)
        {
            if (combined == null) return null;
            // 允许分隔符周围出现空格
            var matches = Regex.Matches(combined, @"\[\[\s*(\d+)\s*\]\]");
            if (matches.Count == 0) return null;
            var result = new string[expected];
            for (int i = 0; i < matches.Count; i++)
            {
                int idx;
                if (!int.TryParse(matches[i].Groups[1].Value, out idx)) continue;
                if (idx < 0 || idx >= expected) continue;
                int start = matches[i].Index + matches[i].Length;
                int end = (i + 1 < matches.Count) ? matches[i + 1].Index : combined.Length;
                var val = combined.Substring(start, end - start).Trim();
                result[idx] = val;
            }
            bool complete = true;
            for (int i = 0; i < expected; i++) if (result[i] == null) { complete = false; break; }
            return complete ? result.ToList() : null;
        }
    }

    /// <summary>翻译调度：去重、缓存、单条/批量、重试、并发。</summary>
    public class TranslationEngine
    {
        private readonly ServiceConfig _service;
        private readonly AppSettings _settings;
        private readonly TranslateOptions _options;
        private readonly ITranslateClient _client;
        private readonly bool _isLlm;
        private readonly TranslationCache _cache;
        private readonly Action<TranslateProgress> _progress;

        public TranslationEngine(ServiceConfig service, AppSettings settings, TranslateOptions options, TranslationCache cache, Action<TranslateProgress> progress)
        {
            _service = service;
            _settings = settings;
            _options = options ?? new TranslateOptions();
            _cache = cache;
            _progress = progress;
            _client = ClientFactory.Create(service, settings);
            _isLlm = ProviderTypes.IsLlm(service.Type);
        }

        public void Run(List<TranslateItem> items, CancellationToken ct)
        {
            if (items == null || items.Count == 0) return;
            _cache.Load();

            // 1) 结构预处理、缓存命中
            foreach (var it in items)
            {
                if (it.Source == null) continue;
                string core;
                Prepare(it, out core);
                if (string.IsNullOrWhiteSpace(it.Source)) continue;
                string hit;
                if (_options.UseCache && _cache.TryGet(MakeCacheKey(it.Source), out hit) && hit != null && !IsSuspectTranslation(it.Source, hit))
                {
                    it.Core = hit;
                    it.Translation = it.Prefix + hit + it.Suffix;
                    it.FromCache = true;
                }
            }
            var pending = new List<TranslateItem>();
            var distinct = new Dictionary<string, TranslateItem>(StringComparer.Ordinal);
            var duplicates = new List<KeyValuePair<TranslateItem, TranslateItem>>();
            foreach (var it in items)
            {
                if (it.Source == null || it.Translation != null) continue;
                if (string.IsNullOrWhiteSpace(it.Source)) continue;
                TranslateItem canonical;
                if (distinct.TryGetValue(it.Source, out canonical)) { duplicates.Add(new KeyValuePair<TranslateItem, TranslateItem>(it, canonical)); continue; }
                distinct[it.Source] = it;
                pending.Add(it);
            }

            int total = pending.Count;
            int done = 0, failed = 0;
            Report(done, total, failed, "开始翻译，共 " + total + " 条不同原文", null);

            // 2) 短文本（无换行、长度不超过阈值）按批量翻译规则发送；长文本/多行逐条并发
            var shortItems = pending.Where(x => IsShortForBatch(x.Source)).ToList();
            var longItems = pending.Where(x => !IsShortForBatch(x.Source)).ToList();
            bool useBatch = (shortItems.Count >= 2) && ((_isLlm && _options.AllowBatchLlm) || (!_isLlm && _options.AllowBatchMt));
            if (useBatch)
                RunBatch(shortItems, ref done, total, ref failed, ct);

            // 3) 逐条并发：长文本 + 未批量/被后续回退的短文本
            var rest = new List<TranslateItem>(longItems.Concat(useBatch ? Enumerable.Empty<TranslateItem>() : shortItems));
            // 批量中失败但未被标记的（理论上都已处理）
            if (rest.Count > 0) RunSingleConcurrent(rest, ref done, total, ref failed, ct);

            foreach (var kv in duplicates)
            {
                kv.Key.Translation = kv.Value.Translation;
                kv.Key.Core = kv.Value.Core;
                kv.Key.FromCache = kv.Value.FromCache;
                kv.Key.Error = kv.Value.Error;
            }
            _cache.Save();
        }

        private void RunBatch(List<TranslateItem> shortItems, ref int done, int total, ref int failed, CancellationToken ct)
        {
            foreach (var chunk in ChunkItems(shortItems, Math.Max(1, _options.BatchSize), Math.Max(200, _options.BatchMaxChars)))
            {
                if (ct.IsCancellationRequested) break;
                var texts = chunk.Select(x => x.Source).ToList();
                List<string> results = null;
                Exception lastError = null;
                for (int attempt = 0; attempt <= Math.Max(0, _options.MaxRetries); attempt++)
                {
                    if (ct.IsCancellationRequested) break;
                    try
                    {
                        if (_isLlm) results = ((IBatchLlmClient)_client).TranslateBatch(texts, _options.SourceLanguage, _options.TargetLanguage);
                        else
                        {
                            var decoded = TranslateNumbered(texts, ct);
                            if (decoded == null) throw new TranslateException("编号分段翻译失败");
                            results = decoded;
                        }
                        if (results != null && results.Count == texts.Count) { lastError = null; break; }
                        lastError = new TranslateException("返回条数不一致");
                    }
                    catch (Exception ex) { lastError = ex; results = null; }
                    if (ct.IsCancellationRequested) break;
                    if (attempt < _options.MaxRetries) Thread.Sleep(400 * (attempt + 1));
                }
                if (results != null && results.Count == texts.Count)
                {
                    for (int i = 0; i < chunk.Count; i++)
                    {
                        var it = chunk[i];
                        it.Core = results[i];
                        it.Translation = it.Prefix + results[i] + it.Suffix;
                        it.FromCache = false;
                        if (_options.UseCache && results[i] != null && !IsSuspectTranslation(it.Source, results[i])) _cache.Set(MakeCacheKey(it.Source), results[i]);
                        done++;
                    }
                    Report(done, total, failed, "批量翻译成功（" + chunk.Count + " 条）", null);
                }
                else
                {
                    if (ct.IsCancellationRequested) break;
                    Report(done, total, failed, "批量翻译失败，改为逐条重试：" + (lastError != null ? lastError.Message : "未知错误"), null);
                    RunSingleConcurrent(chunk, ref done, total, ref failed, ct);
                }
            }
        }

        private List<string> TranslateNumbered(List<string> texts, CancellationToken ct)
        {
            var encoded = NumberedTextCodec.Encode(texts);
            var combined = TranslateWithRetry(encoded, ct);
            return NumberedTextCodec.Decode(combined, texts.Count);
        }

        private void RunSingleConcurrent(List<TranslateItem> queueItems, ref int done, int total, ref int failed, CancellationToken ct)
        {
            var queue = new Queue<TranslateItem>(queueItems);
            int localDone = 0, localFailed = 0;
            int workerCount = Math.Min(Math.Max(1, _options.Concurrency), Math.Max(1, queue.Count));
            using (var workersDone = new CountdownEvent(workerCount))
            {
                for (int w = 0; w < workerCount; w++)
                {
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try
                        {
                            while (!ct.IsCancellationRequested)
                            {
                                TranslateItem cur = null;
                                lock (queue) { if (queue.Count > 0) cur = queue.Dequeue(); }
                                if (cur == null) break;
                                try
                                {
                                    var tr = TranslateWithRetry(cur.Source, ct);
                                    cur.Core = tr;
                                    cur.Translation = cur.Prefix + tr + cur.Suffix;
                                    cur.FromCache = false;
                                    if (_options.UseCache && tr != null && !IsSuspectTranslation(cur.Source, tr)) _cache.Set(MakeCacheKey(cur.Source), tr);
                                }
                                catch (Exception ex)
                                {
                                    cur.Error = ex.Message;
                                    Interlocked.Increment(ref localFailed);
                                }
                                finally
                                {
                                    var d = Interlocked.Increment(ref localDone);
                                    Report(d, total, localFailed, cur.Error != null ? "翻译失败：" + cur.Error : "已翻译", cur.Source);
                                }
                            }
                        }
                        finally { workersDone.Signal(); }
                    });
                }
                workersDone.Wait();
            }
            done += localDone;
            failed += localFailed;
        }

        private bool IsShortForBatch(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            if (s.Length > Math.Max(1, _options.ShortTextLength)) return false;
            if (s.IndexOf('\n') >= 0 || s.IndexOf('\r') >= 0) return false;
            return true;
        }

        private IEnumerable<List<TranslateItem>> ChunkItems(List<TranslateItem> items, int maxCount, int maxChars)
        {
            var cur = new List<TranslateItem>();
            int chars = 0;
            foreach (var it in items)
            {
                int len = it.Source.Length + 16;
                if (cur.Count >= maxCount || (cur.Count > 0 && chars + len > maxChars))
                {
                    yield return cur;
                    cur = new List<TranslateItem>();
                    chars = 0;
                }
                cur.Add(it);
                chars += len;
            }
            if (cur.Count > 0) yield return cur;
        }

        private string MakeCacheKey(string source)
        {
            var model = _service.Type == ProviderTypes.OpenAiCompatible || _service.Type == ProviderTypes.Anthropic ? _service.Model : _service.Type;
            return TranslationCache.MakeKey(_service.Type, model, source, _options.TargetLanguage);
        }

        /// <summary>判断一条译文是否“可疑”（与原文相同、明显异常），用于避免缓存被模型的“原样复制”污染。</summary>
        public static bool IsSuspectTranslation(string source, string translation)
        {
            if (source == null || translation == null) return false;
            var s = source.Trim();
            var t = translation.Trim();
            if (s.Length == 0 || t.Length == 0) return false;
            if (string.Equals(s, t, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>对含首尾空白/换行的原文，用“前缀保护符”保留首尾空白结构，翻译后剥离。</summary>
        private static void Prepare(TranslateItem it, out string core)
        {
            var src = it.Source ?? "";
            if (it.Prefix == null)
            {
                // 前导换行/空白和尾随换行/空白结构保留
                int a = 0;
                while (a < src.Length && (src[a] == '\n' || src[a] == '\r')) a++;
                int b = src.Length;
                while (b > a && (src[b - 1] == '\n' || src[b - 1] == '\r')) b--;
                it.Prefix = src.Substring(0, a);
                it.Suffix = src.Substring(b);
                var mid = src.Substring(a, b - a);
                var lead = mid.Length - mid.TrimStart(' ', '\t').Length;
                var trail = mid.Length - mid.TrimEnd(' ', '\t').Length;
                if (lead > 0) it.Prefix += mid.Substring(0, lead);
                if (trail > 0) it.Suffix = mid.Substring(mid.Length - trail) + it.Suffix;
                it.Source = (lead + trail < mid.Length) ? mid.Substring(lead, mid.Length - lead - trail) : "";
            }
            core = it.Source;
        }

        private static string Finish(TranslateItem it, string translation)
        {
            return translation;
        }

        private string TranslateWithRetry(string text, CancellationToken ct)
        {
            Exception last = null;
            int attempts = Math.Max(0, _options.MaxRetries) + 1;
            for (int i = 0; i < attempts; i++)
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    var r = _client.Translate(text, _options.SourceLanguage, _options.TargetLanguage);
                    if (r == null) throw new TranslateException("接口返回空译文");
                    return r.Trim();
                }
                catch (Exception ex)
                {
                    last = ex;
                    if (ct.IsCancellationRequested) break;
                    if (i < attempts - 1) Thread.Sleep(300 * (i + 1));
                }
            }
            throw last ?? new TranslateException("翻译已取消");
        }

        private void Report(int done, int total, int failed, string message, string current)
        {
            if (_progress == null) return;
            try { _progress(new TranslateProgress { Done = done, Total = total, Failed = failed, Message = message, CurrentText = current }); }
            catch { }
        }
    }

    /// <summary>翻译前的文本筛选与术语表预处理。</summary>
    public static class TextFilter
    {
        private static readonly Regex ChineseRegex = new Regex(@"[\u4e00-\u9fff]", RegexOptions.Compiled);
        private static readonly Regex MeaningfulRegex = new Regex(@"[A-Za-z\u00C0-\u024F\u0400-\u04FF\u3040-\u30FF\uAC00-\uD7AF]", RegexOptions.Compiled);
        private static readonly Regex DigitsOnly = new Regex(@"^[\s\d\.,+\-*/=<>()%:;#'""~\\|&^_$#@!?\[\]{}]+$", RegexOptions.Compiled);

        public static bool ContainsChinese(string s)
        {
            return !string.IsNullOrEmpty(s) && ChineseRegex.IsMatch(s);
        }

        public static bool HasTranslatableChars(string s)
        {
            return !string.IsNullOrEmpty(s) && MeaningfulRegex.IsMatch(s);
        }

        public static bool IsNumericOrSymbolOnly(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return true;
            return DigitsOnly.IsMatch(s.Replace("\u00A0", " "));
        }

        /// <summary>按设置过滤文本；返回 true 表示需要翻译。</summary>
        public static bool ShouldTranslate(string s, AppSettings settings)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            var t = s.Trim();
            if (t.Length == 0) return false;
            if (settings.SkipNumeric && (IsNumericOrSymbolOnly(t) || !HasTranslatableChars(t))) return false;
            if (settings.SkipChinese && ContainsChinese(t)) return false;
            return true;
        }
    }
}

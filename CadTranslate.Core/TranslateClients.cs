using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace CadTranslate.Core
{
    public class TranslateException : Exception
    {
        public TranslateException(string message, Exception inner = null) : base(message, inner) { }
    }

    public interface ITranslateClient
    {
        /// <summary>翻译一段文本（可能包含换行）。</summary>
        string Translate(string text, string sourceLang, string targetLang);
        /// <summary>测试连接：发送“你好”，返回模型返回的文本。</summary>
        string TestConnection();
        /// <summary>获取模型列表（可选）。</summary>
        List<string> ListModels();
    }

    /// <summary>
    /// 支持“批量 JSON 数组”一次翻译多条的大模型客户端（OpenAI 兼容 / Anthropic / 自定义模板）。
    /// 其他（机器翻译类）走 NumberedTextCodec 的编号分段合并。
    /// </summary>
    public interface IBatchLlmClient : ITranslateClient
    {
        /// <summary>把一组文本作为 JSON 数组一次性交给模型，期望返回同长度数组。失败时抛出异常或返回 null。</summary>
        List<string> TranslateBatch(IList<string> texts, string sourceLang, string targetLang);
    }

    public static class Languages
    {
        private static readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            {"auto","自动检测"},{"zh","中文"},{"zh-CN","简体中文"},{"zh-TW","繁体中文"},{"zh-Hans","简体中文"},{"zh-Hant","繁体中文"},
            {"en","英语"},{"en-US","英语"},{"en-GB","英语"},{"ja","日语"},{"ko","韩语"},{"ru","俄语"},{"de","德语"},{"de-DE","德语"},
            {"fr","法语"},{"fr-FR","法语"},{"es","西班牙语"},{"pt","葡萄牙语"},{"pt-BR","葡萄牙语"},{"it","意大利语"},{"ar","阿拉伯语"},
            {"nl","荷兰语"},{"pl","波兰语"},{"tr","土耳其语"},{"vi","越南语"},{"th","泰语"},{"id","印尼语"},{"cs","捷克语"},{"sv","瑞典语"},
            {"da","丹麦语"},{"fi","芬兰语"},{"no","挪威语"},{"hu","匈牙利语"},{"el","希腊语"},{"he","希伯来语"},{"uk","乌克兰语"},{"ro","罗马尼亚语"}
        };

        public static string NameOf(string code)
        {
            if (string.IsNullOrEmpty(code)) return "";
            string n;
            if (Names.TryGetValue(code, out n)) return n;
            return code;
        }

        public static string DeepLCode(string code)
        {
            code = (code ?? "").ToUpperInvariant();
            if (code.StartsWith("EN")) return "EN";
            if (code.StartsWith("PT")) return "PT-BR";
            if (code.StartsWith("ZH")) return code.Contains("TW") || code.Contains("HANT") ? "ZH-HANT" : "ZH-HANS";
            if (code == "AUTO") return "";
            int i = code.IndexOf('-');
            return i > 0 ? code.Substring(0, i) : code;
        }

        public static string BaiduCode(string code)
        {
            code = (code ?? "").ToLowerInvariant();
            if (code.StartsWith("zh-tw") || code.Contains("hant")) return "cht";
            if (code.StartsWith("zh")) return "zh";
            if (code.StartsWith("en")) return "en";
            if (code == "auto") return "auto";
            int i = code.IndexOf('-');
            return i > 0 ? code.Substring(0, i) : code;
        }

        public static string GoogleCode(string code)
        {
            code = (code ?? "").ToLowerInvariant();
            if (code == "zh-cn" || code == "zh-hans") return "zh-CN";
            if (code == "zh-tw" || code == "zh-hant") return "zh-TW";
            if (code == "en-us" || code == "en-gb") return "en";
            if (code == "auto") return "auto";
            return code;
        }

        public static string NormalizeGoogleResult(string code)
        {
            if (string.IsNullOrEmpty(code)) return "zh-CN";
            if (code.StartsWith("zh-CN", StringComparison.OrdinalIgnoreCase) || code.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase)) return "zh-CN";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "zh-CN";
            if (code.StartsWith("en", StringComparison.OrdinalIgnoreCase)) return "en";
            return code;
        }
    }

    public static class PromptRenderer
    {
        public static string Render(string template, string source, string target, string content)
        {
            if (template == null) template = "";
            return template
                .Replace("$sourceLang", source ?? "")
                .Replace("$source", source ?? "")
                .Replace("$targetLang", target ?? "")
                .Replace("$target", target ?? "")
                .Replace("$content", content ?? "");
        }

        public static string LanguageName(string code, IDictionary<string, string> overrides = null)
        {
            if (overrides != null)
            {
                string v;
                if (overrides.TryGetValue(code, out v)) return v;
            }
            return Languages.NameOf(code);
        }
    }

    /// <summary>OpenAI 兼容 Chat Completions 客户端（DeepSeek / Qwen / Kimi / 智谱 / MiniMax / 硅基流动 / OpenRouter / Ollama / vLLM 等）。</summary>
    public class OpenAiCompatibleClient : ITranslateClient, IBatchLlmClient
    {
        private readonly ServiceConfig _cfg;
        private readonly AppSettings _settings;
        private readonly Dictionary<string, string> _languageMap;

        public OpenAiCompatibleClient(ServiceConfig cfg, AppSettings settings)
        {
            _cfg = cfg;
            _settings = settings;
            _systemTemplate = string.IsNullOrWhiteSpace(cfg.SystemPrompt) ? (settings.PromptTemplate ?? AppSettings.DefaultSystemPrompt) : cfg.SystemPrompt;
            _userTemplate = string.IsNullOrWhiteSpace(cfg.SystemPrompt) && !string.IsNullOrWhiteSpace(cfg.UserPrompt) ? cfg.UserPrompt : null;
            _languageMap = ParseMap(cfg.LanguageMapJson);
            _glossaryText = settings.SendGlossaryToLlm ? BuildGlossaryText(settings.Glossary) : "";
        }

        private readonly string _systemTemplate;
        private readonly string _userTemplate;
        private readonly string _glossaryText;

        public static string BuildGlossaryText(IEnumerable<DictionaryEntry> glossary)
        {
            if (glossary == null) return "";
            var sb = new StringBuilder();
            foreach (var e in glossary.Where(x => !string.IsNullOrWhiteSpace(x.Source) && !string.IsNullOrWhiteSpace(x.Target)).Take(120))
                sb.Append(e.Source.Trim()).Append(" = ").Append(e.Target.Trim()).Append('\n');
            return sb.ToString();
        }

        private string RenderSystem(string sourceName, string targetName)
        {
            var t = (string.IsNullOrEmpty(_systemTemplate) ? AppSettings.DefaultSystemPrompt : _systemTemplate);
            return PromptRenderer.Render(t, sourceName, targetName, "");
        }

        private string RenderUser(string content, string sourceName, string targetName)
        {
            if (_userTemplate != null)
                return PromptRenderer.Render(_userTemplate, sourceName, targetName, content);
            var sb = new StringBuilder();
            // 保持简短、指令在前、原文放在最后（兼容讯飞 Spark Lite 等轻量模型；过长/中文系统提示词可能被原样复制）
            sb.Append("Translate the CAD drawing text below into ").Append(targetName).Append(". Output only the translation. Keep line breaks.\n");
            if (_glossaryText.Length > 0) sb.Append("Glossary (use these terms):\n").Append(_glossaryText);
            sb.Append("Text:\n").Append(content);
            return sb.ToString();
        }

        public List<string> TranslateBatch(IList<string> texts, string sourceLang, string targetLang)
        {
            if (texts == null || texts.Count == 0) return new List<string>();
            var sourceName = PromptRenderer.LanguageName(sourceLang ?? _settings.SourceLanguage, _languageMap);
            var targetName = PromptRenderer.LanguageName(targetLang ?? _settings.TargetLanguage, _languageMap);
            var sb = new StringBuilder();
            sb.Append("Translate every string in the JSON array below into ").Append(targetName).Append(". ");
            sb.Append("Return ONLY a JSON array of the same length (JSON format like [\"translation1\",\"translation2\"]), same order, no explanations, no numbering, no markdown.\n");
            if (_glossaryText.Length > 0) sb.Append("Glossary (use these terms):\n").Append(_glossaryText);
            sb.Append("Input array:\n").Append(Json.Serialize(texts.ToList()));
            var json = Json.Serialize(BuildBody(sb.ToString(), RenderSystem(sourceName, targetName)));
            var resp = HttpHelpers.Send("POST", Endpoint, BuildHeaders(), json, _cfg.TimeoutSeconds);
            var content = ExtractContent(resp);
            var arr = BatchJson.ParseStringArray(content, texts.Count);
            if (arr == null || arr.Count != texts.Count)
                throw new TranslateException("模型返回的批量译文不是长度一致的 JSON 数组（期望 " + texts.Count + " 条，实际解析失败）。返回片段：" + Shorten(content));
            return arr;
        }

        private static Dictionary<string, string> ParseMap(string json)
        {
            try { return Json.DeserializeObject(json)?.ToDictionary(k => k.Key, v => Json.ScalarToString(v.Value)); }
            catch { return null; }
        }

        public string Endpoint
        {
            get
            {
                var b = (_cfg.BaseUrl ?? "").Trim();
                if (b.Length == 0) throw new TranslateException("未填写 API 地址 BaseUrl");
                var path = string.IsNullOrWhiteSpace(_cfg.ApiPath) ? "chat/completions" : _cfg.ApiPath.Trim();
                if (b.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return b;
                if (b.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ||
                    b.EndsWith("/v1/", StringComparison.OrdinalIgnoreCase) ||
                    b.EndsWith("/v2", StringComparison.OrdinalIgnoreCase) ||
                    b.EndsWith("/v3", StringComparison.OrdinalIgnoreCase) ||
                    b.EndsWith("/v4", StringComparison.OrdinalIgnoreCase))
                    return b.TrimEnd('/') + "/" + path.TrimStart('/');
                if (b.EndsWith("/v1beta", StringComparison.OrdinalIgnoreCase) || b.EndsWith("/compatible-mode/v1", StringComparison.OrdinalIgnoreCase))
                    return b.TrimEnd('/') + "/" + path.TrimStart('/');
                return b.TrimEnd('/') + "/v1/" + path.TrimStart('/');
            }
        }

        public string ModelsEndpoint
        {
            get
            {
                var ep = Endpoint;
                if (ep.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
                    return ep.Substring(0, ep.Length - "/chat/completions".Length) + "/models";
                return _cfg.BaseUrl.TrimEnd('/') + "/v1/models";
            }
        }

        private Dictionary<string, object> BuildBody(string userContent, string systemPrompt)
        {
            var body = new Dictionary<string, object>();
            body["model"] = _cfg.Model;
            var msgs = new List<object>();
            msgs.Add(new Dictionary<string, object> { { "role", "system" }, { "content", systemPrompt } });
            msgs.Add(new Dictionary<string, object> { { "role", "user" }, { "content", userContent } });
            body["messages"] = msgs;
            body["temperature"] = _cfg.Temperature;
            body["stream"] = false;
            if (!string.IsNullOrWhiteSpace(_cfg.ExtraBody))
            {
                var extra = Json.DeserializeObject(_cfg.ExtraBody);
                if (extra != null)
                {
                    foreach (var kv in extra)
                    {
                        if (kv.Key == "messages" || kv.Key == "contents" || kv.Key == "input") continue;
                        body[kv.Key] = kv.Value;
                    }
                }
            }
            return body;
        }

        private Dictionary<string, string> BuildHeaders()
        {
            var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            h["Content-Type"] = "application/json";
            h["Accept"] = "application/json";
            if (!string.IsNullOrWhiteSpace(_cfg.ApiKey)) h["Authorization"] = "Bearer " + _cfg.ApiKey.Trim();
            HttpHelpers.ApplyHeaderLines(h, _cfg.ExtraHeaders);
            h["Content-Type"] = "application/json";
            if (!string.IsNullOrWhiteSpace(_cfg.ApiKey) && h.ContainsKey("Authorization") && h["Authorization"].StartsWith("Bearer "))
                h["Authorization"] = "Bearer " + _cfg.ApiKey.Trim();
            return h;
        }

        public string Translate(string text, string sourceLang, string targetLang)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var sourceName = PromptRenderer.LanguageName(sourceLang ?? _settings.SourceLanguage, _languageMap);
            var targetName = PromptRenderer.LanguageName(targetLang ?? _settings.TargetLanguage, _languageMap);
            var json = Json.Serialize(BuildBody(RenderUser(text, sourceName, targetName), RenderSystem(sourceName, targetName)));
            var resp = HttpHelpers.Send("POST", Endpoint, BuildHeaders(), json, _cfg.TimeoutSeconds);
            return ExtractContent(resp);
        }

        public static string ExtractContent(string resp)
        {
            var obj = Json.DeserializeObject(resp);
            var content = Json.GetPath(obj, "choices.0.message.content");
            if (content == null)
            {
                // 兼容部分兼容网关： choices[0].text / output_text
                content = Json.GetPath(obj, "choices.0.text") ?? Json.GetPath(obj, "output_text");
            }
            if (content == null)
            {
                var err = Json.GetPath(obj, "error.message") ?? Json.GetPath(obj, "message") ?? Json.GetPath(obj, "error");
                throw new TranslateException("接口返回中没有译文：" + (err != null ? Json.ScalarToString(err) ?? Json.Serialize(err) : Shorten(resp)));
            }
            var s = content as string;
            if (s == null)
            {
                var list = content as System.Collections.IList;
                if (list != null)
                {
                    var sb = new StringBuilder();
                    foreach (var part in list)
                    {
                        var d = part as Dictionary<string, object>;
                        if (d != null && d.ContainsKey("text")) sb.Append(Json.ScalarToString(d["text"]) ?? "");
                    }
                    s = sb.ToString();
                }
                else s = Json.ScalarToString(content) ?? "";
            }
            return CleanLlmOutput(s);
        }

        public static string CleanLlmOutput(string s)
        {
            if (s == null) return "";
            s = s.Trim();
            // 去掉 ```json ... ``` 代码块围栏
            var m = Regex.Match(s, @"^```[a-zA-Z]*\s*\n?([\s\S]*?)\n?```\s*$");
            if (m.Success) s = m.Groups[1].Value.Trim();
            // 去掉推理模型的 <think> 段
            s = Regex.Replace(s, @"<think>[\s\S]*?</think>", "", RegexOptions.IgnoreCase).Trim();
            return s;
        }

        private static string Shorten(string s)
        {
            if (s == null) return "";
            s = s.Replace("\r", " ").Replace("\n", " ");
            return s.Length > 300 ? s.Substring(0, 300) + "..." : s;
        }

        public string TestConnection()
        {
            var body = BuildBody("你好", "");
            var json = Json.Serialize(body);
            var resp = HttpHelpers.Send("POST", Endpoint, BuildHeaders(), json, _cfg.TimeoutSeconds);
            return ExtractContent(resp);
        }

        public List<string> ListModels()
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["Accept"] = "application/json";
            if (!string.IsNullOrWhiteSpace(_cfg.ApiKey)) headers["Authorization"] = "Bearer " + _cfg.ApiKey.Trim();
            HttpHelpers.ApplyHeaderLines(headers, _cfg.ExtraHeaders);
            var resp = HttpHelpers.Send("GET", ModelsEndpoint, headers, null, _cfg.TimeoutSeconds);
            var obj = Json.DeserializeObject(resp);
            var list = new List<string>();
            var data = Json.GetPath(obj, "data") as System.Collections.IList;
            if (data != null)
            {
                foreach (var it in data)
                {
                    var d = it as Dictionary<string, object>;
                    if (d != null && d.ContainsKey("id")) list.Add(Json.ScalarToString(d["id"]));
                }
            }
            if (list.Count == 0)
            {
                var models = Json.GetPath(obj, "models") as System.Collections.IList;
                if (models != null)
                {
                    foreach (var it in models)
                    {
                        var d = it as Dictionary<string, object>;
                        if (d != null) list.Add(Json.ScalarToString(d.ContainsKey("id") ? d["id"] : d.ContainsKey("name") ? d["name"] : null));
                    }
                }
            }
            return list.Where(x => !string.IsNullOrEmpty(x)).Distinct().OrderBy(x => x).ToList();
        }
    }

    /// <summary>Anthropic Claude Messages API 客户端。</summary>
    public class AnthropicClient : ITranslateClient, IBatchLlmClient
    {
        private readonly ServiceConfig _cfg;
        private readonly AppSettings _settings;

        public AnthropicClient(ServiceConfig cfg, AppSettings settings) { _cfg = cfg; _settings = settings; }

        private string Endpoint
        {
            get
            {
                var b = (_cfg.BaseUrl ?? "").Trim().TrimEnd('/');
                if (b.EndsWith("/v1/messages", StringComparison.OrdinalIgnoreCase)) return b;
                if (b.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) return b + "/messages";
                return b + "/v1/messages";
            }
        }

        private string RenderSystem(string sourceLang, string targetLang)
        {
            var tpl = string.IsNullOrWhiteSpace(_cfg.SystemPrompt) ? (_settings.PromptTemplate ?? AppSettings.DefaultSystemPrompt) : _cfg.SystemPrompt;
            return PromptRenderer.Render(tpl, PromptRenderer.LanguageName(sourceLang), PromptRenderer.LanguageName(targetLang), "");
        }

        public string Translate(string text, string sourceLang, string targetLang)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var sb = new StringBuilder();
            sb.Append("把下面的 CAD 图纸文字翻译为 ").Append(PromptRenderer.LanguageName(targetLang)).Append("，只输出译文；保持换行，不要解释。\n<待翻译>\n");
            sb.Append(text).Append("\n</待翻译>");
            return Send(sb.ToString(), RenderSystem(sourceLang, targetLang));
        }

        public List<string> TranslateBatch(IList<string> texts, string sourceLang, string targetLang)
        {
            if (texts == null || texts.Count == 0) return new List<string>();
            var sb = new StringBuilder();
            sb.Append("把下面的 JSON 字符串数组中的每一条 CAD 图纸文字翻译为 ").Append(PromptRenderer.LanguageName(targetLang)).Append("。\n");
            sb.Append("只返回一个长度相同的 JSON 字符串数组（例如 [\"译文1\",\"译文2\"]），不要任何解释或 Markdown 代码块，顺序与输入一一对应。\n");
            sb.Append("输入数组：\n").Append(Json.Serialize(texts.ToList()));
            var content = Send(sb.ToString(), RenderSystem(sourceLang, targetLang));
            var arr = BatchJson.ParseStringArray(content, texts.Count);
            if (arr == null || arr.Count != texts.Count)
                throw new TranslateException("模型返回的批量译文不是长度一致的 JSON 数组。返回片段：" + (content.Length > 200 ? content.Substring(0, 200) : content));
            return arr;
        }

        public string TestConnection()
        {
            return Send("你好", RenderSystem(_settings.SourceLanguage, _settings.TargetLanguage));
        }

        private string Send(string userContent, string systemPrompt)
        {
            var body = new Dictionary<string, object>
            {
                {"model", _cfg.Model},
                {"max_tokens", 4096},
                {"temperature", _cfg.Temperature},
                {"system", systemPrompt},
                {"messages", new List<object>{ new Dictionary<string,object>{{"role","user"},{"content",userContent}} }}
            };
            var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                {"Content-Type","application/json"},
                {"anthropic-version","2023-06-01"}
            };
            if (!string.IsNullOrWhiteSpace(_cfg.ApiKey)) h["x-api-key"] = _cfg.ApiKey.Trim();
            HttpHelpers.ApplyHeaderLines(h, _cfg.ExtraHeaders);
            var resp = HttpHelpers.Send("POST", Endpoint, h, Json.Serialize(body), _cfg.TimeoutSeconds);
            var obj = Json.DeserializeObject(resp);
            var content = Json.GetPath(obj, "content") as System.Collections.IList;
            if (content != null)
            {
                var sb = new StringBuilder();
                foreach (var it in content)
                {
                    var d = it as Dictionary<string, object>;
                    if (d != null && Json.ScalarToString(d.ContainsKey("type") ? d["type"] : null) == "text") sb.Append(Json.ScalarToString(d["text"]));
                }
                if (sb.Length > 0) return OpenAiCompatibleClient.CleanLlmOutput(sb.ToString());
            }
            var err = Json.GetPath(obj, "error.message");
            throw new TranslateException("Claude 接口返回中没有译文：" + (err != null ? Json.ScalarToString(err) : resp));
        }

        public List<string> ListModels()
        {
            var b = (_cfg.BaseUrl ?? "").Trim().TrimEnd('/');
            if (b.EndsWith("/v1/messages", StringComparison.OrdinalIgnoreCase)) b = b.Substring(0, b.Length - "/v1/messages".Length);
            var url = (b.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? b : b + "/v1") + "/models?limit=1000";
            var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { {"Accept","application/json"}, {"anthropic-version","2023-06-01"} };
            if (!string.IsNullOrWhiteSpace(_cfg.ApiKey)) h["x-api-key"] = _cfg.ApiKey.Trim();
            HttpHelpers.ApplyHeaderLines(h, _cfg.ExtraHeaders);
            var resp = HttpHelpers.Send("GET", url, h, null, _cfg.TimeoutSeconds);
            var obj = Json.DeserializeObject(resp);
            var list = new List<string>();
            var data = Json.GetPath(obj, "data") as System.Collections.IList;
            if (data != null)
            {
                foreach (var it in data)
                {
                    var d = it as Dictionary<string, object>;
                    if (d != null && d.ContainsKey("id")) list.Add(Json.ScalarToString(d["id"]));
                }
            }
            return list;
        }
    }

    /// <summary>DeepL v2 客户端。</summary>
    public class DeepLClient : ITranslateClient
    {
        private readonly ServiceConfig _cfg;
        public DeepLClient(ServiceConfig cfg) { _cfg = cfg; }

        private string Endpoint
        {
            get
            {
                var b = (_cfg.BaseUrl ?? "").Trim();
                if (b.Length == 0) b = _cfg.DeepLFree ? "https://api-free.deepl.com/v2/translate" : "https://api.deepl.com/v2/translate";
                if (!b.EndsWith("/translate", StringComparison.OrdinalIgnoreCase)) b = b.TrimEnd('/') + "/translate";
                return b;
            }
        }

        private string AuthKey
        {
            get
            {
                var k = (_cfg.ApiKey ?? "").Trim();
                if (k.EndsWith(":fx", StringComparison.OrdinalIgnoreCase)) return k + ":fx";
                return k;
            }
        }

        public string Translate(string text, string sourceLang, string targetLang)
        {
            var body = new Dictionary<string, object>();
            body["text"] = new List<string> { text };
            var tgt = Languages.DeepLCode(targetLang);
            if (!string.IsNullOrEmpty(tgt)) body["target_lang"] = tgt;
            var src = Languages.DeepLCode(sourceLang);
            if (!string.IsNullOrEmpty(src) && src != "AUTO") body["source_lang"] = src;
            body["preserve_formatting"] = true;
            var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { {"Content-Type","application/json"} };
            if (!string.IsNullOrWhiteSpace(_cfg.ApiKey))
            {
                var key = _cfg.ApiKey.Trim();
                h["Authorization"] = key.StartsWith("DeepL-Auth-Key", StringComparison.OrdinalIgnoreCase) ? key : "DeepL-Auth-Key " + key;
            }
            HttpHelpers.ApplyHeaderLines(h, _cfg.ExtraHeaders);
            var resp = HttpHelpers.Send("POST", Endpoint, h, Json.Serialize(body), _cfg.TimeoutSeconds);
            var obj = Json.DeserializeObject(resp);
            var list = Json.GetPath(obj, "translations") as System.Collections.IList;
            if (list != null && list.Count > 0)
            {
                var d = list[0] as Dictionary<string, object>;
                if (d != null && d.ContainsKey("text")) return Json.ScalarToString(d["text"]);
            }
            var msg = Json.GetPath(obj, "message");
            throw new TranslateException("DeepL 返回中没有译文：" + (msg != null ? Json.ScalarToString(msg) : resp));
        }

        public string TestConnection() { return Translate("Hello", "en", "zh-CN"); }
        public List<string> ListModels() { return new List<string>(); }
    }

    /// <summary>Google Cloud Translation v2 客户端。</summary>
    public class GoogleCloudClient : ITranslateClient
    {
        private readonly ServiceConfig _cfg;
        public GoogleCloudClient(ServiceConfig cfg) { _cfg = cfg; }

        private string Endpoint
        {
            get
            {
                var b = (_cfg.BaseUrl ?? "").Trim();
                if (b.Length == 0) b = "https://translation.googleapis.com/language/translate/v2";
                if (!b.Contains("/translate/v2")) b = b.TrimEnd('/') + "/language/translate/v2";
                return b;
            }
        }

        public string Translate(string text, string sourceLang, string targetLang)
        {
            var body = new Dictionary<string, object>
            {
                {"q", text},
                {"target", Languages.GoogleCode(targetLang)},
                {"format", "text"}
            };
            var src = Languages.GoogleCode(sourceLang);
            if (!string.IsNullOrEmpty(src) && src != "auto") body["source"] = src;
            var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { {"Content-Type","application/json"} };
            HttpHelpers.ApplyHeaderLines(h, _cfg.ExtraHeaders);
            var url = Endpoint + "?key=" + Uri.EscapeDataString((_cfg.ApiKey ?? "").Trim());
            var resp = HttpHelpers.Send("POST", url, h, Json.Serialize(body), _cfg.TimeoutSeconds);
            var obj = Json.DeserializeObject(resp);
            var list = Json.GetPath(obj, "data.translations") as System.Collections.IList;
            if (list != null && list.Count > 0)
            {
                var d = list[0] as Dictionary<string, object>;
                if (d != null && d.ContainsKey("translatedText"))
                {
                    var t = Json.ScalarToString(d["translatedText"]) ?? "";
                    return System.Net.WebUtility.HtmlDecode(t);
                }
            }
            var msg = Json.GetPath(obj, "error.message");
            throw new TranslateException("Google 返回中没有译文：" + (msg != null ? Json.ScalarToString(msg) : resp));
        }

        public string TestConnection() { return Translate("Hello", "en", "zh-CN"); }
        public List<string> ListModels() { return new List<string>(); }
    }

    /// <summary>百度翻译开放平台 通用文本翻译。</summary>
    public class BaiduClient : ITranslateClient
    {
        private readonly ServiceConfig _cfg;
        public BaiduClient(ServiceConfig cfg) { _cfg = cfg; }

        private string Endpoint
        {
            get
            {
                var b = (_cfg.BaseUrl ?? "").Trim();
                if (b.Length == 0) b = "https://fanyi-api.baidu.com/api/trans/vip/translate";
                if (!b.Contains("/translate")) b = b.TrimEnd('/') + "/api/trans/vip/translate";
                return b;
            }
        }

        public string Translate(string text, string sourceLang, string targetLang)
        {
            var q = text;
            var salt = DateTime.Now.ToString("yyyyMMddHHmmss") + new Random().Next(1000, 9999).ToString(CultureInfo.InvariantCulture);
            var appid = (_cfg.AppId ?? "").Trim();
            var key = (_cfg.ApiKey ?? "").Trim();
            var sign = Md5Hex(appid + q + salt + key);
            var src = Languages.BaiduCode(sourceLang);
            var body = new Dictionary<string, string>
            {
                {"q", q}, {"from", src}, {"to", Languages.BaiduCode(targetLang)},
                {"appid", appid}, {"salt", salt}, {"sign", sign}
            };
            var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { {"Content-Type","application/x-www-form-urlencoded"} };
            HttpHelpers.ApplyHeaderLines(h, _cfg.ExtraHeaders);
            var resp = HttpHelpers.Send("POST", Endpoint, h, HttpHelpers.BuildFormUrlEncoded(body), _cfg.TimeoutSeconds);
            var obj = Json.DeserializeObject(resp);
            var err = Json.GetPath(obj, "error_code");
            if (err != null && Json.ScalarToString(err) != "52000")
                throw new TranslateException("百度翻译错误 " + Json.ScalarToString(err) + "：" + Json.ScalarToString(Json.GetPath(obj, "error_msg")));
            var list = Json.GetPath(obj, "trans_result") as System.Collections.IList;
            if (list == null || list.Count == 0) throw new TranslateException("百度翻译返回中没有译文：" + resp);
            var sb = new StringBuilder();
            foreach (var it in list)
            {
                var d = it as Dictionary<string, object>;
                if (d != null && d.ContainsKey("dst")) { if (sb.Length > 0) sb.Append('\n'); sb.Append(Json.ScalarToString(d["dst"])); }
            }
            return sb.ToString();
        }

        public static string Md5Hex(string s)
        {
            using (var md5 = System.Security.Cryptography.MD5.Create())
            {
                var bytes = md5.ComputeHash(Encoding.UTF8.GetBytes(s));
                var sb = new StringBuilder();
                foreach (var b in bytes) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        public string TestConnection() { return Translate("Hello", "en", "zh-CN"); }
        public List<string> ListModels() { return new List<string>(); }
    }

    /// <summary>LibreTranslate / Argos 自建接口。</summary>
    public class LibreTranslateClient : ITranslateClient
    {
        private readonly ServiceConfig _cfg;
        public LibreTranslateClient(ServiceConfig cfg) { _cfg = cfg; }

        private string Endpoint
        {
            get
            {
                var b = (_cfg.BaseUrl ?? "").Trim();
                if (b.Length == 0) b = "http://127.0.0.1:5000/translate";
                if (!b.EndsWith("/translate", StringComparison.OrdinalIgnoreCase)) b = b.TrimEnd('/') + "/translate";
                return b;
            }
        }

        public string Translate(string text, string sourceLang, string targetLang)
        {
            var body = new Dictionary<string, object>
            {
                {"q", text}, {"source", string.IsNullOrEmpty(sourceLang) ? "auto" : sourceLang},
                {"target", Languages.GoogleCode(targetLang)}, {"format", "text"}
            };
            if (!string.IsNullOrWhiteSpace(_cfg.ApiKey)) body["api_key"] = _cfg.ApiKey.Trim();
            var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { {"Content-Type","application/json"} };
            HttpHelpers.ApplyHeaderLines(h, _cfg.ExtraHeaders);
            var resp = HttpHelpers.Send("POST", Endpoint, h, Json.Serialize(body), _cfg.TimeoutSeconds);
            var obj = Json.DeserializeObject(resp);
            if (obj != null && obj.ContainsKey("translatedText")) return Json.ScalarToString(obj["translatedText"]);
            var msg = Json.GetPath(obj, "error");
            throw new TranslateException("LibreTranslate 返回中没有译文：" + (msg != null ? Json.ScalarToString(msg) : resp));
        }

        public string TestConnection() { return Translate("Hello", "en", "zh-CN"); }
        public List<string> ListModels() { return new List<string>(); }
    }

    /// <summary>
    /// 自定义模板服务：自由填写 URL、方法、请求头、请求体模板与响应字段路径。
    /// 变量：$source $target $sourceLang $targetLang $content $apiKey (JSON 转义) 以及 $contentRaw $text (原文不转义) 。
    /// </summary>
    public class CustomTemplateClient : ITranslateClient, IBatchLlmClient
    {
        private readonly ServiceConfig _cfg;
        private string sourceLang = "auto";
        private string targetLang = "zh-CN";
        public CustomTemplateClient(ServiceConfig cfg) { _cfg = cfg; }

        public List<string> TranslateBatch(IList<string> texts, string sourceLang, string targetLang)
        {
            sourceLang0 = sourceLang ?? "auto";
            targetLang0 = targetLang ?? "zh-CN";
            if (texts == null || texts.Count == 0) return new List<string>();
            var input = Json.Serialize(texts.ToList());
            var contentJson = Json.Serialize(input);
            var body = (_cfg.RequestBody ?? "")
                .Replace("$contentJson", contentJson)
                .Replace("$content", input)
                .Replace("$text", input)
                .Replace("$source", sourceLang ?? "")
                .Replace("$target", targetLang ?? "")
                .Replace("$model", _cfg.Model ?? "")
                .Replace("$sourceLang", Languages.GoogleCode(sourceLang))
                .Replace("$targetLang", Languages.GoogleCode(targetLang))
                .Replace("$apiKey", _cfg.ApiKey ?? "");
            var method = string.IsNullOrWhiteSpace(_cfg.HttpMethod) ? "POST" : _cfg.HttpMethod.ToUpperInvariant();
            var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (method == "POST") h["Content-Type"] = "application/json";
            HttpHelpers.ApplyHeaderLines(h, (_cfg.RequestHeaders ?? "")
                .Replace("$apiKey", _cfg.ApiKey ?? "")
                .Replace("$sourceLang", Languages.GoogleCode(sourceLang))
                .Replace("$targetLang", Languages.GoogleCode(targetLang))
                .Replace("$model", _cfg.Model ?? ""));
            HttpHelpers.ApplyHeaderLines(h, (_cfg.ExtraHeaders ?? "").Replace("$model", _cfg.Model ?? ""));
            var resp = HttpHelpers.Send(method, Url, h, method == "GET" ? null : body, _cfg.TimeoutSeconds);
            string raw;
            if (string.IsNullOrWhiteSpace(_cfg.ResponsePath)) raw = resp;
            else
            {
                object parsed;
                try { parsed = Json.Deserialize(resp); }
                catch { parsed = null; }
                if (parsed == null) throw new TranslateException("响应不是合法 JSON：" + resp);
                raw = Json.ScalarToString(Json.GetPath(parsed, _cfg.ResponsePath));
                if (raw == null)
                {
                    var inner = Json.GetPath(parsed, _cfg.ResponsePath) as System.Collections.IList;
                    if (inner != null) raw = Json.Serialize(inner);
                }
            }
            var arr = BatchJson.ParseStringArray(raw, texts.Count);
            if (arr == null || arr.Count != texts.Count)
                throw new TranslateException("自定义模板返回的批量译文不是长度一致的 JSON 数组。返回片段：" + (raw != null && raw.Length > 200 ? raw.Substring(0, 200) : raw));
            return arr;
        }

        private string Url
        {
            get
            {
                var b = (_cfg.BaseUrl ?? "").Trim();
                if (b.Length == 0) throw new TranslateException("自定义模板未填写 API 地址");
                return b
                    .Replace("$source", Uri.EscapeDataString(Languages.GoogleCode(sourceLang0)))
                    .Replace("$target", Uri.EscapeDataString(Languages.GoogleCode(targetLang0)))
                    .Replace("$model", Uri.EscapeDataString(_cfg.Model ?? ""))
                    .Replace("$apiKey", Uri.EscapeDataString(_cfg.ApiKey ?? ""));
            }
        }

        private string sourceLang0 = "auto";
        private string targetLang0 = "zh-CN";

        public string Translate(string text, string sourceLang, string targetLang)
        {
            sourceLang0 = sourceLang ?? "auto";
            targetLang0 = targetLang ?? "zh-CN";
            var contentJson = Json.Serialize(text);
            var contentJsonNoQuotes = contentJson.Substring(1, contentJson.Length - 2);
            string body = (_cfg.RequestBody ?? "")
                .Replace("$contentJson", contentJson)
                .Replace("$content", contentJsonNoQuotes)
                .Replace("$text", contentJsonNoQuotes)
                .Replace("$source", sourceLang ?? "")
                .Replace("$target", targetLang ?? "")
                .Replace("$model", _cfg.Model ?? "")
                .Replace("$sourceLang", Languages.GoogleCode(sourceLang))
                .Replace("$targetLang", Languages.GoogleCode(targetLang))
                .Replace("$apiKey", _cfg.ApiKey ?? "");
            var method = string.IsNullOrWhiteSpace(_cfg.HttpMethod) ? "POST" : _cfg.HttpMethod.ToUpperInvariant();
            var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (method == "POST") h["Content-Type"] = "application/json";
            HttpHelpers.ApplyHeaderLines(h, (_cfg.RequestHeaders ?? "")
                .Replace("$apiKey", _cfg.ApiKey ?? "")
                .Replace("$sourceLang", Languages.GoogleCode(sourceLang))
                .Replace("$targetLang", Languages.GoogleCode(targetLang))
                .Replace("$model", _cfg.Model ?? ""));
            HttpHelpers.ApplyHeaderLines(h, (_cfg.ExtraHeaders ?? "").Replace("$model", _cfg.Model ?? ""));
            var resp = HttpHelpers.Send(method, Url, h, method == "GET" ? null : body, _cfg.TimeoutSeconds);
            if (string.IsNullOrWhiteSpace(_cfg.ResponsePath))
            {
                // 自动识别
                try
                {
                    var root = Json.DeserializeObject(resp);
                    var candidates = new[]
                    {
                        "data.translations.0.translatedText","translations.0.text","translatedText","translation",
                        "data.translations.0.text","result","data.result","data.0.dst","translation.0.translatedText","text"
                    };
                    foreach (var c in candidates)
                    {
                        var v = Json.GetPath(root, c);
                        var s = Json.ScalarToString(v);
                        if (!string.IsNullOrEmpty(s)) return s;
                    }
                }
                catch { }
                return resp;
            }
            object parsed;
            try { parsed = Json.Deserialize(resp); }
            catch { parsed = null; }
            if (parsed == null) throw new TranslateException("响应不是合法 JSON：" + resp);
            var val = Json.GetPath(parsed, _cfg.ResponsePath);
            var str = Json.ScalarToString(val);
            if (str == null) throw new TranslateException("响应路径 " + _cfg.ResponsePath + " 未找到文本。响应片段：" + resp);
            return str;
        }

        public string TestConnection() { return Translate("Hello", "en", "zh-CN"); }

        public List<string> ListModels()
        {
            var url = (_cfg.ModelListUrl ?? "").Trim();
            if (url.Length == 0) return new List<string>();
            url = url.Replace("$apiKey", Uri.EscapeDataString(_cfg.ApiKey ?? ""))
                     .Replace("$model", Uri.EscapeDataString(_cfg.Model ?? ""))
                     .Replace("$sourceLang", Uri.EscapeDataString(Languages.GoogleCode(sourceLang0)))
                     .Replace("$targetLang", Uri.EscapeDataString(Languages.GoogleCode(targetLang0)));
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "Accept", "application/json" } };
            if (!string.IsNullOrWhiteSpace(_cfg.ApiKey)) headers["Authorization"] = "Bearer " + _cfg.ApiKey.Trim();
            HttpHelpers.ApplyHeaderLines(headers, (_cfg.RequestHeaders ?? "").Replace("$apiKey", _cfg.ApiKey ?? "").Replace("$model", _cfg.Model ?? "").Replace("$sourceLang", Languages.GoogleCode(sourceLang0)).Replace("$targetLang", Languages.GoogleCode(targetLang0)));
            HttpHelpers.ApplyHeaderLines(headers, (_cfg.ExtraHeaders ?? "").Replace("$model", _cfg.Model ?? ""));
            var response = HttpHelpers.Send("GET", url, headers, null, _cfg.TimeoutSeconds);
            object parsed;
            try { parsed = Json.Deserialize(response); }
            catch (Exception ex) { throw new TranslateException("模型列表响应不是合法 JSON：" + ex.Message, ex); }
            var candidates = Json.GetPath(parsed, "data") as System.Collections.IList ??
                             Json.GetPath(parsed, "models") as System.Collections.IList ??
                             Json.GetPath(parsed, "items") as System.Collections.IList;
            if (candidates == null) return new List<string>();
            return candidates.Cast<object>().Select(item =>
            {
                if (item is string) return (string)item;
                return Json.ScalarToString(Json.GetPath(item, "id")) ??
                       Json.ScalarToString(Json.GetPath(item, "name")) ??
                       Json.ScalarToString(Json.GetPath(item, "model"));
            }).Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name).ToList();
        }
    }

    /// <summary>
    /// 免费 Google 翻译（网页免费接口）：GET https://translate.googleapis.com/translate_a/single?client=gtx&dt=t&dj=1...
    /// 无需 API Key；属于非官方接口，可能被限流。
    /// </summary>
        /// <summary>
    /// 免费 Google 翻译（网页免费接口）：GET .../translate_a/single?client=gtx&dt=t&dj=1...
    /// 无需 API Key；属于非官方接口，可能被限流（429 时自动切换备用端点重试）。
    /// </summary>
    public class GoogleFreeClient : ITranslateClient
    {
        private readonly ServiceConfig _cfg;
        public GoogleFreeClient(ServiceConfig cfg) { _cfg = cfg; }

        private static readonly string[] DefaultHosts = { "translate.googleapis.com", "translate.google.com" };

        private string BaseUrl
        {
            get
            {
                var b = (_cfg.BaseUrl ?? "").Trim();
                return b.Length == 0 ? "" : b.TrimEnd('/');
            }
        }

        public string Translate(string text, string sourceLang, string targetLang)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var hosts = new List<string>();
            if (BaseUrl.Length > 0) hosts.Add(BaseUrl);
            foreach (var h in DefaultHosts) hosts.Add("https://" + h + "/translate_a/single");
            // 客户端备用端点（不同 UA/接口族，偶发 429 时更稳）
            hosts.Add("https://clients5.google.com/translate_a/t");

            Exception last = null;
            for (int attempt = 0; attempt < hosts.Count; attempt++)
            {
                var host = hosts[attempt];
                try
                {
                    if (host.IndexOf("clients5", StringComparison.OrdinalIgnoreCase) >= 0)
                        return TranslateClients5(host, text, sourceLang, targetLang);
                    return TranslateGtx(host, text, sourceLang, targetLang);
                }
                catch (Exception ex)
                {
                    last = ex;
                    System.Threading.Thread.Sleep(350 * (attempt + 1));
                }
            }
            throw new TranslateException("Google 免费翻译失败（已尝试 " + hosts.Count + " 个端点，接口可能被限流）：" + (last != null ? last.Message : ""));
        }

        private string TranslateGtx(string baseUrl, string text, string sourceLang, string targetLang)
        {
            var sl = string.IsNullOrEmpty(sourceLang) || sourceLang == "auto" ? "auto" : Languages.GoogleCode(sourceLang).ToLowerInvariant();
            var tl = Languages.GoogleCode(targetLang).ToLowerInvariant();
            var url = baseUrl + "?client=gtx&dt=t&dj=1&ie=UTF-8&oe=UTF-8&sl=" + Uri.EscapeDataString(sl) + "&tl=" + Uri.EscapeDataString(tl) + "&q=" + Uri.EscapeDataString(text);
            var resp = HttpHelpers.Send("GET", url, new Dictionary<string, string> { { "Accept", "*/*" }, { "User-Agent", BrowserUa } }, null, Timeout());
            var obj = Json.DeserializeObject(resp);
            var sentences = Json.GetPath(obj, "sentences") as System.Collections.IList;
            if (sentences != null)
            {
                var sb = new StringBuilder();
                foreach (var it in sentences)
                {
                    var d = it as Dictionary<string, object>;
                    if (d != null && d.ContainsKey("trans")) sb.Append(Json.ScalarToString(d["trans"]) ?? "");
                }
                if (sb.Length > 0) return sb.ToString();
            }
            if (resp.StartsWith("["))
            {
                try
                {
                    var root = Json.Deserialize(resp) as System.Collections.IList;
                    var first = root != null && root.Count > 0 ? root[0] as System.Collections.IList : null;
                    if (first != null)
                    {
                        var sb = new StringBuilder();
                        foreach (var seg in first)
                        {
                            var arr = seg as System.Collections.IList;
                            if (arr != null && arr.Count > 0) sb.Append(Json.ScalarToString(arr[0]) ?? "");
                        }
                        if (sb.Length > 0) return sb.ToString();
                    }
                }
                catch { }
            }
            throw new TranslateException("Google 返回中没有译文：" + Short(resp));
        }

        private string TranslateClients5(string url, string text, string sourceLang, string targetLang)
        {
            var sl = string.IsNullOrEmpty(sourceLang) || sourceLang == "auto" ? "auto" : Languages.GoogleCode(sourceLang).ToLowerInvariant();
            var tl = Languages.GoogleCode(targetLang).ToLowerInvariant();
            var full = url + "?client=dict-chrome-ex&sl=" + Uri.EscapeDataString(sl) + "&tl=" + Uri.EscapeDataString(tl) + "&q=" + Uri.EscapeDataString(text);
            var resp = HttpHelpers.Send("GET", full, new Dictionary<string, string> { { "Accept", "*/*" }, { "User-Agent", BrowserUa } }, null, Timeout());
            var arr = Json.Deserialize(resp) as System.Collections.IList;
            if (arr != null && arr.Count > 0)
            {
                if (arr[0] is System.Collections.IList)
                {
                    var sb = new StringBuilder();
                    foreach (var s in arr) { var a = s as System.Collections.IList; if (a != null && a.Count > 0) sb.Append(Json.ScalarToString(a[0]) ?? ""); }
                    if (sb.Length > 0) return sb.ToString();
                }
                else
                {
                    var s = Json.ScalarToString(arr[0]);
                    if (!string.IsNullOrEmpty(s)) return s;
                }
            }
            throw new TranslateException("Google 返回中没有译文：" + Short(resp));
        }

        private int Timeout() { return Math.Min(_cfg.TimeoutSeconds <= 0 ? 30 : _cfg.TimeoutSeconds, 30); }
        private const string BrowserUa = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36";
        private static string Short(string s) { if (s == null) return ""; return s.Length > 200 ? s.Substring(0, 200) : s; }
        public string TestConnection() { return Translate("Hello", "en", "zh-CN"); }
        public List<string> ListModels() { return new List<string>(); }
    }
public class MyMemoryFreeClient : ITranslateClient
    {
        private readonly ServiceConfig _cfg;
        public MyMemoryFreeClient(ServiceConfig cfg) { _cfg = cfg; }

        private string BaseUrl
        {
            get
            {
                var b = (_cfg.BaseUrl ?? "").Trim();
                if (b.Length == 0) b = "https://api.mymemory.translated.net/get";
                if (b.IndexOf("/get", StringComparison.OrdinalIgnoreCase) < 0) b = b.TrimEnd('/') + "/get";
                return b;
            }
        }

        public string Translate(string text, string sourceLang, string targetLang)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var sl = Languages.GoogleCode(sourceLang);
            if (sl.Length == 0 || sl == "auto")
                sl = Regex.IsMatch(text, @"[\u3041-\u3096\u30a1-\u30fa]") ? "ja" : TextFilter.ContainsChinese(text) ? "zh-CN" : "en";
            var tl = Languages.GoogleCode(targetLang);
            var url = BaseUrl + "?q=" + Uri.EscapeDataString(text) + "&langpair=" + Uri.EscapeDataString(sl + "|" + tl);
            if (!string.IsNullOrWhiteSpace(_cfg.ApiKey)) url += "&de=" + Uri.EscapeDataString(_cfg.ApiKey.Trim());
            var resp = HttpHelpers.Send("GET", url, new Dictionary<string, string> { { "Accept", "application/json" } }, null, Math.Min(_cfg.TimeoutSeconds <= 0 ? 30 : _cfg.TimeoutSeconds, 30));
            var obj = Json.DeserializeObject(resp);
            var status = Json.GetPath(obj, "responseStatus");
            var t = Json.GetPath(obj, "responseData.translatedText");
            var txt = Json.ScalarToString(t);
            if (txt == null || (status != null && Json.ScalarToString(status) != "200"))
            {
                var msg = Json.GetPath(obj, "responseDetails");
                throw new TranslateException("MyMemory 返回错误：" + (msg != null ? Json.ScalarToString(msg) : Short(resp)));
            }
            return txt;
        }

        private static string Short(string s) { if (s == null) return ""; return s.Length > 200 ? s.Substring(0, 200) : s; }
        public string TestConnection() { return Translate("Hello", "en", "zh-CN"); }
        public List<string> ListModels() { return new List<string>(); }
    }

    /// <summary>免费必应 / Bing 翻译（网页接口，无需 Key）。</summary>
        /// <summary>
    /// 免费 Bing 必应翻译（网页接口）：先取 https://www.bing.com/translator 页面上的
    /// params_AbusePreventionHelper（IG、token），再 POST /ttranslatev3。无需 Key。
    /// </summary>
    public class BingFreeClient : ITranslateClient
    {
        private readonly ServiceConfig _cfg;
        public BingFreeClient(ServiceConfig cfg) { _cfg = cfg; }

        private static readonly string[] IgCandidates = { "C74AD45761754D5F8BD067D013B6E0F4" };
        private const string Ua = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36";

        private static readonly System.Text.RegularExpressions.Regex HelperRegex = new System.Text.RegularExpressions.Regex(
            "params_AbusePreventionHelper\\s*=\\s*\\[(\\d+),\"([^\"]+)\",(\\d+)\\]", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex IgRegex = new System.Text.RegularExpressions.Regex(
            "IG:\"([0-9A-F]{32})\"", System.Text.RegularExpressions.RegexOptions.Compiled);

        private string Lang(string code, bool source)
        {
            if (string.IsNullOrEmpty(code)) return source ? "auto-detect" : "zh-Hans";
            var c = code.ToLowerInvariant();
            if (c == "auto") return "auto-detect";
            if (c.StartsWith("zh")) return (c.Contains("tw") || c.Contains("hant")) ? "zh-Hant" : "zh-Hans";
            if (c.StartsWith("en")) return "en";
            if (c.StartsWith("ja")) return "ja";
            if (c.StartsWith("ko")) return "ko";
            if (c.StartsWith("de")) return "de";
            if (c.StartsWith("fr")) return "fr";
            if (c.StartsWith("es")) return "es";
            if (c.StartsWith("ru")) return "ru";
            if (c.StartsWith("it")) return "it";
            if (c.StartsWith("pt")) return "pt";
            if (c.StartsWith("nl")) return "nl";
            if (c.StartsWith("pl")) return "pl";
            int i = c.IndexOf('-'); return i > 0 ? c.Substring(0, i) : c;
        }

        private static string FindValue(string html, string regex)
        {
            var m = System.Text.RegularExpressions.Regex.Match(html, regex);
            return m.Success ? m.Groups[1].Value : "";
        }

        public string Translate(string text, string sourceLang, string targetLang)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var sl = Lang(sourceLang, true);
            var tl = Lang(targetLang, false);
            string ig = null, key = null;
            try
            {
                var page = HttpHelpers.Send("GET", "https://www.bing.com/translator", new Dictionary<string, string> { { "User-Agent", Ua }, { "Accept", "text/html" }, { "Accept-Language", "zh-CN,zh;q=0.9" } }, null, Math.Min(_cfg.TimeoutSeconds <= 0 ? 30 : _cfg.TimeoutSeconds, 30));
                var m = HelperRegex.Match(page ?? "");
                if (m.Success) { ig = m.Groups[1].Value; key = m.Groups[2].Value; }
                var igm = IgRegex.Match(page ?? "");
                if (igm.Success) ig = igm.Groups[1].Value;
            }
            catch { }
            if (string.IsNullOrEmpty(ig) || string.IsNullOrEmpty(key)) { ig = IgCandidates[0]; key = ""; }

            var url = "https://www.bing.com/ttranslatev3?isVertical=1&&IG=" + Uri.EscapeDataString(ig) + "&IID=translator.5023.1";
            var form = "fromLang=" + Uri.EscapeDataString(sl) + "&to=" + Uri.EscapeDataString(tl) + "&text=" + Uri.EscapeDataString(text) + "&token=" + Uri.EscapeDataString(key) + "&key=" + Uri.EscapeDataString(ig);
            var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                {"Content-Type", "application/x-www-form-urlencoded"},
                {"User-Agent", Ua},
                {"Accept", "*/*"},
                {"token", key},
                {"key", ig}
            };
            var resp = HttpHelpers.Send("POST", url, h, form, Math.Min(_cfg.TimeoutSeconds <= 0 ? 30 : _cfg.TimeoutSeconds, 30));
            if (string.IsNullOrWhiteSpace(resp) && key.Length > 0)
            {
                // 有些网络环境第一个 token 失效，重取一次页面
                try
                {
                    var page2 = HttpHelpers.Send("GET", "https://www.bing.com/translator", new Dictionary<string, string> { { "User-Agent", Ua }, { "Accept", "text/html" } }, null, 20);
                    var m2 = HelperRegex.Match(page2 ?? "");
                    if (m2.Success)
                    {
                        ig = m2.Groups[1].Value; key = m2.Groups[2].Value;
                        h["token"] = key; h["key"] = ig;
                        resp = HttpHelpers.Send("POST", "https://www.bing.com/ttranslatev3?isVertical=1&&IG=" + Uri.EscapeDataString(ig) + "&IID=translator.5023.1", h,
                            "fromLang=" + Uri.EscapeDataString(sl) + "&to=" + Uri.EscapeDataString(tl) + "&text=" + Uri.EscapeDataString(text) + "&token=" + Uri.EscapeDataString(key) + "&key=" + Uri.EscapeDataString(ig), 20);
                    }
                }
                catch { }
            }
            // 响应可能是 JSON 数组 [{"translations":[{"text":"...","to":"zh-Hans"}],"detectedLanguage":{...}}]
            try
            {
                var root = Json.Deserialize(resp);
                var arr = root as System.Collections.IList;
                if (arr != null && arr.Count > 0)
                {
                    var t = Json.GetPath(arr[0], "translations.0.text");
                    var s = Json.ScalarToString(t);
                    if (!string.IsNullOrEmpty(s)) return s;
                }
            }
            catch { }
            throw new TranslateException("Bing 免费翻译返回为空（必应对非浏览器请求有风控，可改用 Google 免费或 MyMemory）");
        }

        public string TestConnection() { return Translate("Hello", "en", "zh-CN"); }
        public List<string> ListModels() { return new List<string>(); }
    }
public static class ClientFactory
    {
        public static ITranslateClient Create(ServiceConfig cfg, AppSettings settings)
        {
            if (cfg == null) throw new TranslateException("未选择翻译服务");
            switch (cfg.Type)
            {
                case ProviderTypes.OpenAiCompatible: return new OpenAiCompatibleClient(cfg, settings);
                case ProviderTypes.Anthropic: return new AnthropicClient(cfg, settings);
                case ProviderTypes.DeepL: return new DeepLClient(cfg);
                case ProviderTypes.GoogleCloud: return new GoogleCloudClient(cfg);
                case ProviderTypes.Baidu: return new BaiduClient(cfg);
                case ProviderTypes.LibreTranslate: return new LibreTranslateClient(cfg);
                case ProviderTypes.CustomTemplate: return new CustomTemplateClient(cfg);
                case ProviderTypes.GoogleFree: return new GoogleFreeClient(cfg);
                case ProviderTypes.MyMemoryFree: return new MyMemoryFreeClient(cfg);
                case ProviderTypes.BingFree: return new BingFreeClient(cfg);
                default: throw new TranslateException("未知的服务类型：" + cfg.Type);
            }
        }
    }
}

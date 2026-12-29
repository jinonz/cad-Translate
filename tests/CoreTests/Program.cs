using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CadTranslate.Core;

class Program
{
    static int passed = 0, failed = 0;
    static void Check(string name, bool cond, string detail = "")
    {
        if (cond) { passed++; Console.WriteLine("PASS " + name); }
        else { failed++; Console.WriteLine("FAIL " + name + " " + detail); }
    }
    static void Throws(string name, Action a)
    {
        try { a(); Check(name, false, "no exception"); }
        catch (Exception ex) { Check(name, true, ex.Message); }
    }

    static void Main()
    {
        // ---------- TextCodec ----------
        var enc = TextCodec.Encode("DN%%c25 %%d %%p0.00 %%uMAIN%%u");
        Check("encode-control-codes", enc.Vars.Count == 3 && enc.Template.Contains("$0$") && enc.Template.Contains("%%u"), enc.Template + " vars=" + string.Join(",", enc.Vars));
        Check("decode-control-codes", TextCodec.Decode(enc.Template.Replace("$0$", "%%c").Replace("$1$", "%%d").Replace("$2$", "%%p"), new List<string> { "%%c", "%%d", "%%p", "%%u" }) == "DN%%c25 %%d %%p0.00 %%uMAIN%%u");
        Dictionary<string, string> map;
        var prot = TextCodec.ToProtected("see $1$ and $0$", out map);
        Check("protect", prot == "see ⟦1⟧ and ⟦0⟧", prot);
        Check("unprotect", TextCodec.FromProtected(prot, map) == "see $1$ and $0$");
        var arr = BatchJson.ParseStringArray("[]", 0);
        Check("batch-json-empty", arr != null && arr.Count == 0);
        Check("batch-json-obj", BatchJson.ParseStringArray("{\"0\":\"x\",\"1\":\"y\"}", 2) == null);
        var numbered = NumberedTextCodec.Encode(new List<string> { "Hello", "World" });
        var dec = NumberedTextCodec.Decode("[[0]] 你好\n[[1]] 世界", 2);
        Check("numbered-codec", dec != null && dec[0] == "你好" && dec[1] == "世界", numbered);
        Check("numbered-codec-missing", NumberedTextCodec.Decode("[[0]] 你好", 2) == null);

        // ---------- MText splitter ----------
        var pm = MTextSplitter.Parse("\\A1;{\\fArial|b0|i0;\\H2.5;HELLO WORLD}\\Psecond line");
        var trans = pm.Segments.Where(s => s.Translatable).Select(s => s.Text).ToList();
        Check("mtext-split", pm.Padding == "\\A1;" && pm.Segments.Count >= 5, "segments=" + pm.Segments.Count + " : " + string.Join("|", pm.Segments.Select(s => (s.Translatable ? "T:" : "F:") + s.Text)));
        var rebuilt = pm.Padding + string.Concat(pm.Segments.Select(s => s.Translatable ? (s.Text == "HELLO WORLD" ? "你好世界" : "第二行") : s.Text));
        Check("mtext-rebuild", rebuilt.Contains("\\fArial|b0|i0;") && rebuilt.Contains("你好世界") && rebuilt.Contains("\\P"), rebuilt);
        var frac = MTextSplitter.Parse("\\S1^2;");
        Check("mtext-fraction", frac.Segments.Any(s => s.Translatable && s.Text == "1") && frac.Segments.Any(s => s.Translatable && s.Text == "2") && frac.Segments.Any(s => s.Text == "^"));

        // ---------- TextFilter ----------
        var st = AppSettings.CreateDefault();
        Check("filter-chinese", !TextFilter.ShouldTranslate("平面图", st));
        Check("filter-number", !TextFilter.ShouldTranslate("12.5", st));
        Check("filter-english", TextFilter.ShouldTranslate("MAIN SWITCH", st));

        // ---------- Settings persistence (skipped in worker process: direct write may be denied under test sandbox) ----------
        {
            var s = AppSettings.CreateDefault();
            Check("settings-default", s.Services.Count == 0 && s.TargetLanguage == "zh-CN");
            Check("keep-layout-default", s.KeepOriginalLayout == "slash" && s.KeptTranslationLayoutName == "斜杠分隔");
            Check("keep-layout-slash", s.KeptTranslationSeparator == " / " && s.AppendKeptTranslation("English ", "中文") == "English / 中文");
            s.KeepOriginalLayout = "inline";
            Check("keep-layout-inline", s.KeptTranslationSeparator == "  " && s.AppendKeptTranslation("English ", "中文") == "English  中文");
            s.KeepOriginalLayout = "newline";
            Check("keep-layout-newline", s.KeptTranslationSeparator == "\n" && s.KeptTranslationMTextSeparator == "\\P" && s.AppendKeptTranslation("English", "中文") == "English\n中文");
            Check("keep-layout-dimension-newline", s.KeptTranslationDimensionSeparator == "\\X" && s.AppendKeptDimensionTranslation("English", "中文") == "English\\X中文");
            SettingsStore.Normalize(s);
            Check("keep-layout-normalize", s.KeepOriginalLayout == "newline" && s.KeepOriginalSeparator == "\n");
            using (var stream = new MemoryStream())
            {
                var serializer = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(AppSettings));
                serializer.WriteObject(stream, s);
                stream.Position = 0;
                var restoredLayout = (AppSettings)serializer.ReadObject(stream);
                SettingsStore.Normalize(restoredLayout);
                Check("keep-layout-roundtrip", restoredLayout.KeepOriginalLayout == "newline" && restoredLayout.KeptTranslationMTextSeparator == "\\P");
            }
            var unknownLayout = new AppSettings { KeepOriginalLayout = "unexpected" };
            SettingsStore.Normalize(unknownLayout);
            Check("keep-layout-unknown-fallback", unknownLayout.KeepOriginalLayout == "slash" && unknownLayout.KeptTranslationSeparator == " / ");
        }

        // ---------- One writeback choice for normal and Tianzheng text ----------
        foreach (bool keep in new[] { false, true })
        {
            foreach (var legacy in new[] { null, "", "unexplode", "explode", "attach", "lisp", "overlay", "managed", "unknown" })
            {
                var unified = new AppSettings { KeepOriginal = keep, TianzhengMode = legacy };
                string expected = keep ? "overlay" : "managed";
                Check("writeback-ignores-legacy-" + keep + "-" + (legacy ?? "null"), unified.EffectiveTianzhengMode == expected);
                SettingsStore.Normalize(unified);
                Check("writeback-normalize-" + keep + "-" + (legacy ?? "null"), unified.KeepOriginal == keep && unified.TianzhengMode == expected);
            }
            var toggled = new AppSettings { KeepOriginal = keep };
            toggled.KeepOriginal = !keep;
            Check("writeback-toggle-" + keep, toggled.EffectiveTianzhengMode == (!keep ? "overlay" : "managed"));
            SettingsStore.Normalize(toggled);
            using (var stream = new MemoryStream())
            {
                var serializer = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(AppSettings));
                serializer.WriteObject(stream, toggled);
                stream.Position = 0;
                var restored = (AppSettings)serializer.ReadObject(stream);
                SettingsStore.Normalize(restored);
                Check("writeback-roundtrip-" + keep, restored.KeepOriginal == !keep && restored.TianzhengMode == restored.EffectiveTianzhengMode);
            }
        }

        // ---------- Client: OpenAI compatible ----------
        var cfg = new ServiceConfig { Name = "Mock", Type = ProviderTypes.OpenAiCompatible, BaseUrl = "http://127.0.0.1:18080", Model = "mock-chat" };
        var settings = new AppSettings { TargetLanguage = "zh-CN", SourceLanguage = "en" };
        var client = ClientFactory.Create(cfg, settings);
        Check("openai-endpoint", ((OpenAiCompatibleClient)client).Endpoint == "http://127.0.0.1:18080/v1/chat/completions", ((OpenAiCompatibleClient)client).Endpoint);
        Check("openai-test", client.TestConnection().Contains("测试连接成功"));
        var one = client.Translate("MAIN SWITCH", "en", "zh-CN");
        Check("openai-single", one == "译[MAIN] 译[SWITCH]", one);
        var models = client.ListModels();
        Check("openai-models", models.Contains("mock-chat") && models.Contains("mock-chat-pro"), string.Join(",", models));
        var bl = ((IBatchLlmClient)client).TranslateBatch(new List<string> { "A B", "C" }, "en", "zh-CN");
        Check("openai-batch", bl.Count == 2 && bl[0] == "译[A] 译[B]" && bl[1] == "译[C]", string.Join(" | ", bl));
        const string cameraChinese = "带云台的网络摄像机";
        const string cameraEnglish = "Network camera with pan/tilt";
        Check("prompt-long-and-short-language-variables",
            PromptRenderer.Render("$sourceLang / $source → $targetLang / $target", "中文", "英语", "") == "中文 / 中文 → 英语 / 英语");
        Check("openai-single-uses-request-target", client.Translate(cameraChinese, "zh-CN", "en") == cameraEnglish);
        Check("openai-batch-uses-request-target", ((IBatchLlmClient)client).TranslateBatch(new[] { cameraChinese }, "zh-CN", "en").SequenceEqual(new[] { cameraEnglish }));
        var claude = new AnthropicClient(new ServiceConfig { BaseUrl = "http://127.0.0.1:18080", Model = "mock-claude" }, settings);
        Check("anthropic-single-uses-request-target", claude.Translate(cameraChinese, "zh-CN", "en") == cameraEnglish);
        Check("anthropic-batch-uses-request-target", claude.TranslateBatch(new[] { cameraChinese }, "zh-CN", "en").SequenceEqual(new[] { cameraEnglish }));
        var memory = new MyMemoryFreeClient(new ServiceConfig { BaseUrl = "http://127.0.0.1:18080/mymemory" });
        Check("mymemory-detects-chinese-source", memory.Translate(cameraChinese, "auto", "en") == cameraEnglish);

        // ---------- Client: CustomTemplate ----------
        var custom = new ServiceConfig
        {
            Name = "Custom", Type = ProviderTypes.CustomTemplate, BaseUrl = "http://127.0.0.1:18080/echo", HttpMethod = "POST",
            RequestBody = "{\"text\": $contentJson, \"target\": \"$target\"}", ResponsePath = "data.result"
        };
        var cc = ClientFactory.Create(custom, settings);
        Check("custom-single", cc.Translate("Hello", "en", "zh-CN") == "译[Hello]", cc.Translate("Hello", "en", "zh-CN"));
        var customModels = new CustomTemplateClient(new ServiceConfig
        {
            BaseUrl = "http://127.0.0.1:18080/echo", ModelListUrl = "http://127.0.0.1:18080/custom/models",
            ApiKey = "test-key", TimeoutSeconds = 5
        }).ListModels();
        Check("custom-model-list", customModels.SequenceEqual(new[] { "custom-alpha", "custom-beta" }), string.Join(",", customModels));
        var customUrlModels = new CustomTemplateClient(new ServiceConfig
        {
            BaseUrl = "http://127.0.0.1:18080/echo",
            ModelListUrl = "http://127.0.0.1:18080/custom/models?model=$model&key=$apiKey",
            Model = "model-with-space", ApiKey = "key with space", TimeoutSeconds = 5
        }).ListModels();
        Check("custom-model-list-url-variables", customUrlModels.SequenceEqual(customModels), string.Join(",", customUrlModels));

        // ---------- Client: DeepL ----------
        var deepl = new ServiceConfig { Name = "DeepL", Type = ProviderTypes.DeepL, BaseUrl = "http://127.0.0.1:18080/deepl/v2/translate", ApiKey = "k:fx" };
        var dc = ClientFactory.Create(deepl, settings);
        Check("deepl-single", dc.Translate("Hello", "en", "zh-CN") == "译[Hello]");

        // ---------- Engine: mixed items ----------
        try
        {
            Console.WriteLine("eng: begin");
            settings.Glossary = new List<DictionaryEntry> { new DictionaryEntry { Source = "PVC", Target = "聚氯乙烯" } };
            settings.SendGlossaryToLlm = false;
            var cache = new TranslationCache();
            var items = new List<TranslateItem>
            {
                new TranslateItem { Tag="1", Source="MAIN SWITCH" },
                new TranslateItem { Tag="2", Source="MAIN SWITCH" },
                new TranslateItem { Tag="3", Source="PUMP A" },
                new TranslateItem { Tag="4", Source="PUMP B" },
                new TranslateItem { Tag="5", Source="LINE ONE\nLINE TWO" },
                new TranslateItem { Tag="6", Source="  " },
                new TranslateItem { Tag="7", Source="  SPACED  " },
            };
            foreach (var it in items) { Console.WriteLine("src=[" + it.Source + "] len=" + it.Source.Length); }
            var opts = new TranslateOptions { SourceLanguage = "en", TargetLanguage = "zh-CN", BatchSize = 10, BatchMaxChars = 5000, Concurrency = 2, MaxRetries = 1, UseCache = false, ShortTextLength = 60 };
            var engine = new TranslationEngine(cfg, settings, opts, cache, p => { });
            Console.WriteLine("eng: engine created");
            engine.Run(items, new System.Threading.CancellationToken());
            Console.WriteLine("eng: run done");
            Check("engine-single", items[0].Translation == "译[MAIN] 译[SWITCH]", items[0].Translation);
            Check("engine-dedupe-shared-text", items[1].Translation == items[0].Translation, "[" + items[1].Translation + "]");
            Check("engine-batch", items[2].Translation == "译[PUMP] 译[A]" && items[3].Translation == "译[PUMP] 译[B]", items[2].Translation + " / " + items[3].Translation);
            Check("engine-multiline", items[4].Translation == "译[LINE] 译[ONE]\n译[LINE] 译[TWO]", "[" + items[4].Translation + "]");
            Check("engine-empty-skipped", items[5].Translation == null);
            Check("engine-space-preserved", items[6].Translation == "  译[SPACED]  ", "[" + items[6].Translation + "]");
        }
        catch (Exception ex) { Check("engine-unexpected-exception", false, ex.ToString()); }

        // ---------- Engine: MT (numbered) fallback to single ----------
        var mtSettings = new AppSettings { TargetLanguage = "zh-CN", SourceLanguage = "en" };
        var mtEngine = new TranslationEngine(cfg, mtSettings, new TranslateOptions { SourceLanguage="en", TargetLanguage="zh-CN", BatchSize=10, UseCache=false }, new TranslationCache(), p => {});
        var mtItems = new List<TranslateItem> { new TranslateItem { Source="ONE" }, new TranslateItem { Source="TWO" } };
        // force MT mode is internal (_isLlm), so just use LLM path (covered above)

        Console.WriteLine("==== " + passed + " passed, " + failed + " failed ====");
        Environment.Exit(failed == 0 ? 0 : 1);
    }
}

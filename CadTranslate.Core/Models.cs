using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace CadTranslate.Core
{
    /// <summary>支持的翻译服务类型。</summary>
    public static class ProviderTypes
    {
        public const string OpenAiCompatible = "OpenAiCompatible";
        public const string Anthropic = "Anthropic";
        public const string DeepL = "DeepL";
        public const string GoogleCloud = "GoogleCloud";
        public const string Baidu = "Baidu";
        public const string LibreTranslate = "LibreTranslate";
        public const string CustomTemplate = "CustomTemplate";
        // 免费内置（无需 API Key，和 STranslate 一样直接可用）
        public const string GoogleFree = "GoogleFree";
        public const string MyMemoryFree = "MyMemoryFree";
        public const string BingFree = "BingFree";

        public static readonly string[] All =
        {
            GoogleFree, MyMemoryFree, BingFree, OpenAiCompatible, Anthropic, DeepL, GoogleCloud, Baidu, LibreTranslate, CustomTemplate
        };

        public static string DisplayName(string type)
        {
            switch (type)
            {
                case OpenAiCompatible: return "大模型 · OpenAI 兼容";
                case Anthropic: return "大模型 · Claude";
                case DeepL: return "机器翻译 · DeepL";
                case GoogleCloud: return "机器翻译 · Google Cloud";
                case Baidu: return "机器翻译 · 百度";
                case LibreTranslate: return "机器翻译 · LibreTranslate";
                case CustomTemplate: return "自定义模板";
                case GoogleFree: return "免费 · Google 翻译";
                case MyMemoryFree: return "免费 · MyMemory";
                case BingFree: return "免费 · Bing 翻译";
                default: return type ?? "";
            }
        }

        /// <summary>是否为大模型类服务（使用提示词模板）。</summary>
        public static bool IsLlm(string type)
        {
            return type == OpenAiCompatible || type == Anthropic;
        }

        /// <summary>是否为内置免费服务（无需 API Key）。</summary>
        public static bool IsFree(string type)
        {
            return type == GoogleFree || type == MyMemoryFree || type == BingFree;
        }

        public static string DefaultServiceName(string type)
        {
            switch (type)
            {
                case GoogleFree: return "Google 翻译（免费）";
                case MyMemoryFree: return "MyMemory（免费）";
                case BingFree: return "Bing 必应翻译（免费）";
                case OpenAiCompatible: return "大模型（OpenAI 兼容）";
                case Anthropic: return "Claude";
                case DeepL: return "DeepL";
                case GoogleCloud: return "Google Cloud 翻译";
                case Baidu: return "百度翻译";
                case LibreTranslate: return "LibreTranslate";
                default: return "自定义模板";
            }
        }
    }

    /// <summary>一个翻译服务配置（名称 + 类型 + 参数），类似 STranslate / Pot 的“添加服务”。</summary>
    [DataContract]
    public class ServiceConfig
    {
        [DataMember] public string Id = Guid.NewGuid().ToString("N");
        [DataMember] public string Name = "";
        [DataMember] public string Type = ProviderTypes.OpenAiCompatible;
        /// <summary>Base URL，例如 https://api.deepseek.com 或 https://api.openai.com/v1 。</summary>
        [DataMember] public string BaseUrl = "";
        [DataMember] public string ApiKey = "";
        [DataMember] public string Model = "";
        /// <summary>自定义模板的可选 GET 模型列表地址，响应支持 data[].id / models[].name。</summary>
        [DataMember] public string ModelListUrl = "";
        [DataMember] public double Temperature = 0.1;
        [DataMember] public int TimeoutSeconds = 60;
        /// <summary>额外的请求头，每行一个： Header: value 。键与请求头名称匹配(key)时整体替换值。</summary>
        [DataMember] public string ExtraHeaders = "";
        /// <summary>OpenAI 兼容：额外请求体 JSON（如 {"thinking":{"type":"disabled"}}），会与默认体数组合并。</summary>
        [DataMember] public string ExtraBody = "";
        /// <summary>OpenAI 兼容：自定义提示词。支持变量 $source $target $content 。为空则使用默认提示词。</summary>
        [DataMember] public string SystemPrompt = "";
        /// <summary>OpenAI 兼容：自定义用户提示词（可选）。支持变量 $source $target $content 。</summary>
        [DataMember] public string UserPrompt = "";
        /// <summary>OpenAI 兼容：自定义路径，默认 chat/completions 。</summary>
        [DataMember] public string ApiPath = "";
        /// <summary>自定义模板：请求方法 GET/POST。</summary>
        [DataMember] public string HttpMethod = "POST";
        /// <summary>自定义模板：请求头模板（可为空）。</summary>
        [DataMember] public string RequestHeaders = "";
        /// <summary>自定义模板：请求体模板（POST 时使用），支持变量。</summary>
        [DataMember] public string RequestBody = "";
        /// <summary>自定义模板：响应字段路径（点号/括号），如 choices.0.message.content 。留空自动识别。</summary>
        [DataMember] public string ResponsePath = "";
        /// <summary>DeepL：Free / Pro 。</summary>
        [DataMember] public bool DeepLFree = true;
        /// <summary>百度：AppId（ApiKey 视为 SecretKey）。</summary>
        [DataMember] public string AppId = "";
        /// <summary>语言映射覆盖（可选），如 {"en":"英文","fr":"法语"} 用于大模型提示词里的语言名称。</summary>
        [DataMember] public string LanguageMapJson = "";
        [DataMember] public bool Enabled = true;

        public ServiceConfig Clone()
        {
            return (ServiceConfig)MemberwiseClone();
        }
    }

    /// <summary>某个服务已获取过的模型列表缓存。</summary>
    [DataContract]
    public class ModelCache
    {
        [DataMember] public Dictionary<string, List<string>> ModelsByService = new Dictionary<string, List<string>>();
    }

    [DataContract]
    public class DictionaryEntry
    {
        [DataMember] public string Source = "";
        [DataMember] public string Target = "";
    }

    [DataContract]
    public class TranslationCacheEntry
    {
        [DataMember] public string Key = "";
        [DataMember] public string Target = "";
        [DataMember] public string SourceHash = "";
    }

    /// <summary>插件全局设置（保存在 %APPDATA%\CadTranslate\settings.json）。</summary>
    [DataContract]
    [KnownType(typeof(List<ServiceConfig>))]
    [KnownType(typeof(List<DictionaryEntry>))]
    public class AppSettings
    {
        [DataMember] public List<ServiceConfig> Services = new List<ServiceConfig>();
        [DataMember] public string ActiveServiceId = "";
        [DataMember] public string TargetLanguage = "zh-CN";
        [DataMember] public string SourceLanguage = "auto";
        [DataMember] public string PromptTemplate = DefaultSystemPrompt;
        [DataMember] public int BatchSize = 25;
        [DataMember] public int BatchMaxChars = 6000;
        [DataMember] public int Concurrency = 2;
        [DataMember] public int MaxRetries = 2;
        [DataMember] public int RequestTimeoutSeconds = 60;
        /// <summary>是否翻译块定义内的文字（块内定义位置修改会影响所有块参照）。</summary>
        [DataMember] public bool TranslateBlockDefinitions = true;
        /// <summary>统一翻译选项：false=原位替换；true=保留原文并按 KeepOriginalLayout 排版，天正保留原对象并新增译文文字；均不炸开对象。</summary>
        [DataMember] public bool KeepOriginal = false;
        /// <summary>保留原文时原文与译文的排版：inline（同行）、newline（换行）、slash（斜杠，默认）。</summary>
        [DataMember] public string KeepOriginalLayout = "slash";
        /// <summary>旧版兼容字段；新代码按 KeepOriginalLayout 计算实际分隔符。</summary>
        [DataMember] public string KeepOriginalSeparator = " / ";
        /// <summary>是否翻译带属性的块（AttributeReference）。</summary>
        [DataMember] public bool TranslateAttributes = true;
        /// <summary>是否翻译 MTEXT 的 控制码/格式 外的文字。</summary>
        [DataMember] public bool TranslateMText = true;
        /// <summary>是否翻译文字内容中的纯数字/符号（默认跳过）。</summary>
        [DataMember] public bool SkipNumeric = true;
        /// <summary>是否自动跳过中文。</summary>
        [DataMember] public bool SkipChinese = true;
        /// <summary>短文本长度阈值：小于等于该值的纯单行文本走“短文本”合并批处理。</summary>
        [DataMember] public int ShortTextLength = 60;
        [DataMember] public bool UseCache = true;
        [DataMember] public bool CreateBackup = true;
        [DataMember] public bool ApplyWidthAdjustEnabled = true;
        /// <summary>译文过长时是否自动换行成 MTEXT（仅单行 TEXT 的译文明显变长时）。</summary>
        [DataMember] public bool WrapLongText = true;
        [DataMember] public double WrapRatio = 1.6;
        [DataMember] public double WrapLineSpacing = 0.85;
        /// <summary>回填前是否把被翻译对象临时切换到新图层（留空则保持原图层）。</summary>
        [DataMember] public string TranslatedLayerName = "";
        /// <summary>术语表（强制替换/提示）。</summary>
        [DataMember] public List<DictionaryEntry> Glossary = new List<DictionaryEntry>();
        [DataMember] public bool SendGlossaryToLlm = true;
        /// <summary>是否翻译标注（DIMENSION）中的覆盖文字。</summary>
        [DataMember] public bool TranslateDimensionText = true;
        /// <summary>是否翻译块参照/引线等的属性文字（TEXT/MTEXT 在块中由 TranslateBlockDefinitions 控制）。</summary>
        [DataMember] public bool TranslateHatchPatternText = false;
        [DataMember] public bool TranslateLeaderText = true;
        /// <summary>旧版独立天正模式，仅为兼容旧配置保留；运行时使用 KeepOriginal，保存时同步为 managed / overlay。</summary>
        [DataMember] public string TianzhengMode = "managed";
        /// <summary>统一选项对应的天正回填策略；忽略旧配置中的独立模式，永不选择炸开。</summary>
        public string EffectiveTianzhengMode { get { return KeepOriginal ? "overlay" : "managed"; } }

        public string KeptTranslationSeparator
        {
            get
            {
                switch ((KeepOriginalLayout ?? "slash").Trim().ToLowerInvariant())
                {
                    case "inline": return "  ";
                    case "newline": return "\n";
                    default: return " / ";
                }
            }
        }

        public string KeptTranslationLayoutName
        {
            get
            {
                switch ((KeepOriginalLayout ?? "slash").Trim().ToLowerInvariant())
                {
                    case "inline": return "同行并列";
                    case "newline": return "换行";
                    default: return "斜杠分隔";
                }
            }
        }

        public string KeptTranslationMTextSeparator
        {
            get { return (KeepOriginalLayout ?? "slash").Trim().ToLowerInvariant() == "newline" ? "\\P" : KeptTranslationSeparator; }
        }

        public string KeptTranslationDimensionSeparator
        {
            get { return (KeepOriginalLayout ?? "slash").Trim().ToLowerInvariant() == "newline" ? "\\X" : KeptTranslationSeparator; }
        }

        public string AppendKeptTranslation(string source, string translation)
        {
            return (source ?? "").TrimEnd() + KeptTranslationSeparator + (translation ?? "");
        }

        public string AppendKeptDimensionTranslation(string source, string translation)
        {
            return (source ?? "").TrimEnd() + KeptTranslationDimensionSeparator + (translation ?? "");
        }

        /// <summary>天正叠加译文模式：译文层名，空则使用原对象图层。</summary>
        [DataMember] public string TianzhengOverlayLayer = "0";
        [DataMember] public bool TianzhengOverlayOffsetEnabled = true;
        [DataMember] public double TianzhengOverlayOffsetFactor = 1.35;
        [DataMember] public string LastExportDir = "";
        [DataMember] public bool RememberWindowPosition = true;
        [DataMember] public int WindowX = -1;
        [DataMember] public int WindowY = -1;

        public const string DefaultSystemPrompt =
            "You are a professional engineering drawing translator. Translate the user's text into $target. " +
            "Keep numbers, units, codes, tags, elevation values, symbols and line breaks unchanged. " +
            "Use standard engineering terminology. Output only the translation. " +
            "If the input is a JSON array of strings, return only a JSON array of the same length, element by element, with no markdown.";

        /// <summary>把旧版中文长提示词迁移为新版简洁提示词（实测讯飞 Spark Lite 对长中文系统提示词会“原样复制不翻译”）。</summary>
        public static string MigrateLegacyPrompt(string prompt)
        {
            if (string.IsNullOrWhiteSpace(prompt)) return DefaultSystemPrompt;
            if (prompt.StartsWith("你是一名专业的建筑工程图纸翻译专家", StringComparison.Ordinal)) return DefaultSystemPrompt;
            return prompt;
        }



        public const string DefaultBatchPrompt =
            "Translate every string in the JSON array below into $target. Return ONLY a JSON array of the same length, in the same order, no markdown, no explanations.";

        public const string DefaultPlainPrompt =
            "Translate the following CAD drawing text into $target. Output only the translation:\n$content";

        public static AppSettings CreateDefault()
        {
            // 新安装不预置任何服务，避免默认启用或展示未配置的模型；用户按需手动添加。
            return new AppSettings();
        }
    }
}

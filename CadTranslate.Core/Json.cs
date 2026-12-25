using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Web.Script.Serialization;

namespace CadTranslate.Core
{
    /// <summary>极简 JSON 工具：使用 JavaScriptSerializer（.NET Framework 自带），避免外部依赖。</summary>
    public static class Json
    {
        public static JavaScriptSerializer NewSerializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 };
        }

        public static string Serialize(object value)
        {
            return NewSerializer().Serialize(value);
        }

        public static object Deserialize(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            return NewSerializer().DeserializeObject(json);
        }

        public static Dictionary<string, object> DeserializeObject(string json)
        {
            return Deserialize(json) as Dictionary<string, object>;
        }

        public static string ToJsonSafe(object value)
        {
            try { return Serialize(value); }
            catch { return "null"; }
        }

        public static object GetPath(object root, string path)
        {
            if (root == null) return null;
            if (string.IsNullOrWhiteSpace(path)) return root;
            object cur = root;
            foreach (var raw in SplitPath(path))
            {
                if (cur == null) return null;
                var dict = cur as IDictionary<string, object>;
                if (dict != null)
                {
                    if (!dict.TryGetValue(raw, out cur)) return null;
                    continue;
                }
                var list = cur as System.Collections.IList;
                if (list != null)
                {
                    int idx;
                    if (!int.TryParse(raw, out idx) || idx < 0 || idx >= list.Count) return null;
                    cur = list[idx];
                    continue;
                }
                return null;
            }
            return cur;
        }

        private static IEnumerable<string> SplitPath(string path)
        {
            // 支持 a.b.c / a[0].b / a.0.b
            var sb = new StringBuilder();
            for (int i = 0; i < path.Length; i++)
            {
                char c = path[i];
                if (c == '.')
                {
                    if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
                }
                else if (c == '[')
                {
                    if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
                    int end = path.IndexOf(']', i);
                    if (end > i) { yield return path.Substring(i + 1, end - i - 1); i = end; }
                }
                else sb.Append(c);
            }
            if (sb.Length > 0) yield return sb.ToString();
        }

        public static string ScalarToString(object o)
        {
            if (o == null) return null;
            if (o is string) return (string)o;
            if (o is bool) return ((bool)o) ? "true" : "false";
            if (o is Dictionary<string, object> || o is System.Collections.IList) return null;
            return Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>基于 DataContractJsonSerializer 的简单持久化（设置文件）。</summary>
    public static class SettingsStore
    {
        private static void SafeCreateDirectory(string dir)
        {
            try { if (!Directory.Exists(dir)) Directory.CreateDirectory(dir); }
            catch { }
        }

        public static string DataDirectory
        {
            get
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CadTranslate");
                SafeCreateDirectory(dir);
                return dir;
            }
        }

        public static string SettingsPath { get { return Path.Combine(DataDirectory, "settings.json"); } }
        public static string CachePath { get { return Path.Combine(DataDirectory, "cache.json"); } }

        public static AppSettings LoadSettings()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return AppSettings.CreateDefault();
                var s = LoadJson<AppSettings>(SettingsPath);
                if (s == null) return AppSettings.CreateDefault();
                Normalize(s);
                return s;
            }
            catch
            {
                try { File.Copy(SettingsPath, SettingsPath + ".broken", true); } catch { }
                return AppSettings.CreateDefault();
            }
        }

        public static void Normalize(AppSettings s)
        {
            if (s.Services == null) s.Services = new List<ServiceConfig>();
            if (s.Glossary == null) s.Glossary = new List<DictionaryEntry>();
            if (string.IsNullOrEmpty(s.TargetLanguage)) s.TargetLanguage = "zh-CN";
            if (string.IsNullOrEmpty(s.SourceLanguage)) s.SourceLanguage = "auto";
            if (string.IsNullOrEmpty(s.PromptTemplate)) s.PromptTemplate = AppSettings.DefaultSystemPrompt;
            s.PromptTemplate = AppSettings.MigrateLegacyPrompt(s.PromptTemplate);
            if (s.BatchSize < 1) s.BatchSize = 1;
            if (s.BatchMaxChars < 200) s.BatchMaxChars = 200;
            if (s.Concurrency < 1) s.Concurrency = 1;
            if (s.Concurrency > 16) s.Concurrency = 16;
            if (s.RequestTimeoutSeconds < 3) s.RequestTimeoutSeconds = 3;
            // 旧字段只作兼容输出，不能覆盖统一的“保留原文”选择，也不能恢复炸开模式。
            s.TianzhengMode = s.EffectiveTianzhengMode;
            // 新增的原文/译文排版字段按 slash 兼容旧配置；未知值安全回退到默认。
            var layout = (s.KeepOriginalLayout ?? "").Trim().ToLowerInvariant();
            if (layout != "inline" && layout != "newline" && layout != "slash") layout = "slash";
            s.KeepOriginalLayout = layout;
            s.KeepOriginalSeparator = s.KeptTranslationSeparator;
            foreach (var svc in s.Services)
            {
                if (svc.Id == null) svc.Id = Guid.NewGuid().ToString("N");
                if (svc.Type == null) svc.Type = ProviderTypes.OpenAiCompatible;
                if (svc.Name == null) svc.Name = "";
                if (svc.BaseUrl == null) svc.BaseUrl = "";
                if (svc.ApiKey == null) svc.ApiKey = "";
                if (svc.Model == null) svc.Model = "";
                if (svc.ModelListUrl == null) svc.ModelListUrl = "";
                if (svc.ApiPath == null) svc.ApiPath = "";
                if (svc.ExtraHeaders == null) svc.ExtraHeaders = "";
                if (svc.ExtraBody == null) svc.ExtraBody = "";
                if (svc.SystemPrompt == null) svc.SystemPrompt = "";
                if (svc.UserPrompt == null) svc.UserPrompt = "";
                if (svc.RequestHeaders == null) svc.RequestHeaders = "";
                if (svc.RequestBody == null) svc.RequestBody = "";
                if (svc.ResponsePath == null) svc.ResponsePath = "";
                if (svc.AppId == null) svc.AppId = "";
                if (svc.LanguageMapJson == null) svc.LanguageMapJson = "";
                if (string.IsNullOrEmpty(svc.HttpMethod)) svc.HttpMethod = "POST";
                if (svc.TimeoutSeconds < 3) svc.TimeoutSeconds = 60;
            }
        }

        public static void SaveSettings(AppSettings s)
        {
            Normalize(s);
            SaveJson(SettingsPath, s);
        }

        public static T LoadJson<T>(string path) where T : class
        {
            // 兼容带 UTF-8 BOM 的文件（DataContractJsonSerializer 不接受 BOM）
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                var trimmed = new byte[bytes.Length - 3];
                Buffer.BlockCopy(bytes, 3, trimmed, 0, trimmed.Length);
                bytes = trimmed;
            }
            using (var ms = new MemoryStream(bytes))
            {
                var ser = new DataContractJsonSerializer(typeof(T));
                return ser.ReadObject(ms) as T;
            }
        }

        public static void SaveJson<T>(string path, T value)
        {
            var parent = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(parent)) SafeCreateDirectory(parent);
            var tmp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            var bytesTemp = Path.Combine(Path.GetTempPath(), Path.GetFileName(tmp));
            try
            {
                using (var fs = File.Create(bytesTemp))
                {
                    var ser = new DataContractJsonSerializer(typeof(T));
                    ser.WriteObject(fs, value);
                }
                Directory.CreateDirectory(parent);
                File.Copy(bytesTemp, tmp, true);
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            finally
            {
                try { if (File.Exists(bytesTemp)) File.Delete(bytesTemp); } catch { }
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
    }
}

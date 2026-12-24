using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace CadTranslate.Core
{
    public class MTextInfo
    {
        public string Raw;
        public string Width;
        public string Attachment; // 1..9
        public string Direction;
        public string Rotation;
        public string LineSpacingFactor;
        public string LineSpacingStyle;
        public string ColumnInfo;
        public string Padding; // 物理控制码（不可翻译）
    }

    /// <summary>MTEXT 文本分段：普通文字可翻译；格式码 ( \H \f \C \p \L \l \O \o \K \k \N \Q \~ 等) 原样保留；\P 与 \S 中的分数特殊处理。</summary>
    public class MTextSplitter
    {
        public class Segment
        {
            public bool Translatable;
            public string Text;
        }
        public class ParsedMText
        {
            public string Padding;
            public string Contents;
            public List<Segment> Segments = new List<Segment>();
        }

        private static readonly Regex PaddingRegex = new Regex(@"\\A(?<n>[1-3]);", RegexOptions.Compiled);

        /// <summary>把 MText.Raw 拆成 padding（\A1; 等）与 contents。</summary>
        public static ParsedMText Parse(string raw)
        {
            raw = raw ?? "";
            var res = new ParsedMText();
            // 前导的 \A1; 等为物理控制码，直接保留
            int pos = 0;
            while (true)
            {
                var m = PaddingRegex.Match(raw, pos);
                if (!m.Success || m.Index != pos) break;
                res.Padding += m.Value;
                pos += m.Length;
            }
            res.Contents = raw.Substring(pos);
            res.Segments = SplitContents(res.Contents);
            return res;
        }

        public static List<Segment> SplitContents(string s)
        {
            var segs = new List<Segment>();
            if (string.IsNullOrEmpty(s)) return segs;
            var cur = new StringBuilder();
            int i = 0;
            int n = s.Length;
            Action flush = () =>
            {
                if (cur.Length > 0) { segs.Add(new Segment { Translatable = true, Text = cur.ToString() }); cur.Clear(); }
            };
            while (i < n)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < n)
                {
                    char next = s[i + 1];
                    if (next == 'P' || next == 'p')
                    {
                        // 换行 \P ：原样保留为格式，不翻译
                        flush();
                        segs.Add(new Segment { Translatable = false, Text = "\\" + next });
                        i += 2;
                        continue;
                    }
                    if (next == 'S' || next == 's')
                    {
                        // 堆叠分数 \S上^下; 或 \S上/下; 或 \S上#下; 把上下部分分别翻译
                        int end = s.IndexOf(';', i + 2);
                        if (end < 0) end = n;
                        var inner = s.Substring(i + 2, end - (i + 2));
                        int sepIdx = inner.IndexOfAny(new[] { '^', '/', '#' });
                        if (sepIdx <= 0)
                        {
                            flush();
                            segs.Add(new Segment { Translatable = false, Text = "\\" + next + inner + (end < n ? ";" : "") });
                        }
                        else
                        {
                            var upper = inner.Substring(0, sepIdx);
                            var sep = inner.Substring(sepIdx, 1);
                            var lower = inner.Substring(sepIdx + 1);
                            flush();
                            segs.Add(new Segment { Translatable = false, Text = "\\" + next });
                            segs.Add(new Segment { Translatable = true, Text = upper });
                            segs.Add(new Segment { Translatable = false, Text = sep });
                            segs.Add(new Segment { Translatable = true, Text = lower });
                            segs.Add(new Segment { Translatable = false, Text = (end < n ? ";" : "") });
                        }
                        i = (end < n) ? end + 1 : n;
                        continue;
                    }
                    if (next == 'N' && i + 2 < n)
                    {
                        // \N 强制换行
                        flush();
                        segs.Add(new Segment { Translatable = false, Text = "\\N" });
                        i += 2;
                        continue;
                    }
                    if (next == '~')
                    {
                        // 不换行空格
                        cur.Append(' ');
                        i += 2;
                        continue;
                    }
                    if (next == '\\' || next == '{' || next == '}')
                    {
                        cur.Append(next);
                        i += 2;
                        continue;
                    }
                    if (next == 'U' && i + 2 < n && s[i + 2] == '+')
                    {
                        // \U+XXXX Unicode 转义
                        int k = i + 3;
                        while (k < n && k < i + 3 + 4 && Uri.IsHexDigit(s[k])) k++;
                        flush();
                        segs.Add(new Segment { Translatable = false, Text = s.Substring(i, k - i) });
                        i = k;
                        continue;
                    }
                    // 其它格式码：\X(单字符) 或 \X(值);   x 为参数类
                    if (IsFormatCode(next))
                    {
                        flush();
                        int j = i + 2;
                        // 有参数（直到 ;） 的格式码
                        if (HasSemicolon(next))
                        {
                            int semi = s.IndexOf(';', j);
                            if (semi >= 0) j = semi + 1;
                            // 对于 \f 字体名可能带 | 与分号，直接读到分号
                        }
                        // 嵌套的 \f 等：读取到第一个分号
                        if (j == i + 2 && next == 'M')
                        {
                            // \M 后面有 5 个数字参数；遇到分号结束
                            int semi = s.IndexOf(';', j);
                            if (semi >= 0) j = semi + 1;
                        }
                        segs.Add(new Segment { Translatable = false, Text = s.Substring(i, j - i) });
                        i = j;
                        continue;
                    }
                    // 未知转义：保留
                    cur.Append(c);
                    i++;
                    continue;
                }
                if (c == '{' || c == '}')
                {
                    flush();
                    segs.Add(new Segment { Translatable = false, Text = c.ToString() });
                    i++;
                    continue;
                }
                if (c == '^' && i + 1 < n && s[i + 1] == 'I')
                {
                    cur.Append('\u00A0'); // ^I 不换行空格
                    i += 2;
                    continue;
                }
                cur.Append(c);
                i++;
            }
            flush();
            return segs;
        }

        private static bool IsFormatCode(char c)
        {
            return "fFHWQCTpwAh".IndexOf(c) >= 0;
        }

        private static bool HasSemicolon(char c)
        {
            return "fFHWQCTh".IndexOf(c) >= 0;
        }
    }

    /// <summary>TEXT 单行文字内容的编解码：支持 %% 控制码（%%d 度、%%p 正负、%%c 直径、%%u/%%o 下划线/上划线等）。</summary>
    public static class TextCodec
    {
        private static readonly Regex ControlCodeRegex = new Regex("%%([a-zA-Z%]|\\d{3})", RegexOptions.Compiled);
        private static readonly Regex UnderlineRegex = new Regex("%%([uUoOkK])", RegexOptions.Compiled);

        public class Encoded
        {
            public string Template; // 把变量替换成 $0,$1... 后的模板
            public List<string> Vars = new List<string>();
            public bool HasFormattingTokens; // 是否含有 %%u 等下划线控制
            public string PrefixControl = "";
        }

        public static Encoded Encode(string text)
        {
            var enc = new Encoded();
            if (text == null) { enc.Template = ""; return enc; }
            // 把 %%u/%%o/%%k 等开关保留在模板中，但顺序不变；其它 %% 码替换为占位符
            var sb = new StringBuilder();
            int last = 0;
            int idx = 0;
            foreach (Match m in ControlCodeRegex.Matches(text))
            {
                sb.Append(text, last, m.Index - last);
                var code = m.Groups[1].Value;
                if (code.Equals("u", StringComparison.OrdinalIgnoreCase) || code.Equals("o", StringComparison.OrdinalIgnoreCase) || code.Equals("k", StringComparison.OrdinalIgnoreCase))
                {
                    // 下划线/上划线开关：保留在模板中（不参与翻译）
                    sb.Append(m.Value);
                    enc.HasFormattingTokens = true;
                }
                else
                {
                    var ph = "$" + idx.ToString() + "$";
                    enc.Vars.Add(m.Value);
                    sb.Append(ph);
                    idx++;
                }
                last = m.Index + m.Length;
            }
            sb.Append(text, last, text.Length - last);
            enc.Template = sb.ToString();
            return enc;
        }

        public static string Decode(string template, IList<string> vars)
        {
            if (template == null) return "";
            var s = template;
            // 先按索引逆序替换，避免 $1 替换到 $10 里
            for (int i = vars.Count - 1; i >= 0; i--)
            {
                s = s.Replace("$" + i + "$", vars[i] ?? "");
            }
            return s;
        }

        // 占位符正则：匹配 $数字$
        public static readonly Regex PlaceholderRegex = new Regex(@"\$(\d+)\$", RegexOptions.Compiled);

        /// <summary>把待翻译文本中的占位符 $n$ 替换成稳定标记（如 ⟦n⟧），翻译后还原，提高模型保持占位符的概率。</summary>
        public static string ToProtected(string text, out Dictionary<string, string> map)
        {
            var local = new Dictionary<string, string>();
            map = local;
            return PlaceholderRegex.Replace(text, m =>
            {
                var key = "\u27E6" + m.Groups[1].Value + "\u27E7"; // ⟦n⟧
                local[key] = m.Value;
                return key;
            });
        }

        public static string FromProtected(string text, Dictionary<string, string> map)
        {
            if (text == null) return "";
            foreach (var kv in map)
            {
                text = text.Replace(kv.Key, kv.Value);
                // 模型可能把全角括号写成半角或加空格
                text = text.Replace("[[ " + kv.Key.Trim('\u27E6', '\u27E7') + " ]]", kv.Value);
            }
            // 兜底：若模型把占位符写成 $数字$ 原样，则保持不变；若写坏，无法恢复
            return text;
        }

        /// <summary>清理单行文字内容：去掉换行与多余的 \P。</summary>
        public static string SingleLine(string s)
        {
            if (s == null) return "";
            return s.Replace("\r", " ").Replace("\n", " ").Replace("\\P", " ").Trim();
        }
    }
}

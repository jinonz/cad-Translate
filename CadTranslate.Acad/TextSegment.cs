using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CadTranslate.Acad
{
    /// <summary>一次批量翻译任务中采集到的一处“待翻译文字片段”及其回填对象引用。</summary>
    public class TextSegment
    {
        public int Id;
        public string Source;        // 待翻译的原文（可能是占位符保护后的文本）
        public string Translation;   // 译文（可能带前后空白结构）
        public string Error;
        public string Core;          // 译文核心文本
        public bool FromCache;
        public string Kind;
        public string TargetKind;    // text / mtext / attr / dim / mleader / tianzheng
        public IntPtr EntityHandlePtr; // 图元句柄，回填时用于重开对象
        public string Handle;
        public bool IsMText;
        // 用于 MTEXT / 属性等的重建信息（全部在后台事务中读好）
        public string MTextRaw;         // 原始 Raw（用于重建 padding + contents）
        public string MTextPadding;
        public List<MTextRebuildPart> MTextParts;
        public bool InBlock;            // 是否位于块定义内
        public string OwnerBlockName;
        public bool IsTianzheng;
        public string TianzhengDxfName;
        public TianzhengTextValue TianzhengText;
        public double InsertX, InsertY, InsertZ; // WCS 位置（天正叠加模式用）
        public double Height;
        public double WidthFactor = 1.0;
        public double Rotation;
        public string Layer;
        public int Color; // ACI 0=ByBlock 256=ByLayer
        public string TextStyleName;
        public string OverlayText;      // 天正叠加模式：最终叠加译文
        public bool MarkSkip;
        public string SkipReason;

        public void Fail(string reason)
        {
            Error = reason;
            MarkSkip = true;
            SkipReason = reason;
        }

        public string Final => Translation != null ? Translation : "";
        public bool IsTranslated => !string.IsNullOrEmpty(Translation);
    }

    public class MTextRebuildPart
    {
        public bool Translatable;
        public string Text;         // 原样格式码 或 占位符模板
        public int SegmentIndex;    // 在 MTextSplitter.Segments 中的位置
    }
}

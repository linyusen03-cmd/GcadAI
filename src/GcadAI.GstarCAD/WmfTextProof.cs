#if GCADAI_CONTROLLED
using System.Text;
using GcadAI.Protocol;

namespace GcadAI.GstarCAD;

internal sealed record WmfSourceText(string Value, string[] Families, int Charset);

// Never execute a metafile. Track the font selected at each text record, not
// merely the presence of some Chinese font elsewhere in the object table.
internal sealed class WmfTextProof(int capacity)
{
    private sealed record Font(string Name, int Charset);
    private static readonly Font Other = new("", -1);
    private readonly Font?[] slots = new Font?[capacity];
    private readonly Stack<Font?> saved = new();
    private readonly List<(Font Font, string Text)> texts = [];
    private Font? current;

    internal static Encoding Codec(int charset)
    {
        int page = charset switch
        {
            0 => 1252, 1 => 20127, 134 => 936,
            _ => throw new Rejection("WMF_CHARSET", "当前 WMF 文字字符集尚未验证。")
        };
        return CodePagesEncodingProvider.Instance.GetEncoding(page, EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback) ?? Encoding.GetEncoding(page, EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback);
    }

    private static string Decode(ReadOnlySpan<byte> bytes, int charset)
    {
        try
        {
            var codec = Codec(charset);
            string value = codec.GetString(bytes);
            Rejection.Require(bytes.SequenceEqual(codec.GetBytes(value)), "WMF_ENCODING", "WMF 文本编码往返不一致。");
            return value;
        }
        catch (ArgumentException) { throw new Rejection("WMF_ENCODING", "WMF 字节不能按实际字符集无损读取。"); }
    }

    internal void Observe(BinaryReader r, int function, int bytes)
    {
        void Need(int count) => Rejection.Require(bytes >= count, "WMF_RECORD", "WMF 字体或文字记录不完整。");
        int Index()
        {
            Need(2);
            int i = r.ReadUInt16();
            Rejection.Require(i < capacity && slots[i] != null, "WMF_FONT", "WMF 对象表索引无效。");
            return i;
        }
        switch (function)
        {
            case 0x02FA or 0x02FC or 0x00F7 or 0x01F9 or 0x0142 or 0x06FF or 0x02FB:
                int index = Array.IndexOf(slots, null);
                Rejection.Require(index >= 0, "WMF_FONT", "WMF 对象表溢出。");
                if (function != 0x02FB)
                {
                    slots[index] = Other;
                    return;
                }
                Need(19);
                var logFont = r.ReadBytes(Math.Min(50, bytes));
                int charset = logFont[13];
                int stop = Array.IndexOf(logFont, (byte)0, 18);
                Rejection.Require(stop > 18, "WMF_FONT", "WMF 字体名称不可读。");
                slots[index] = new Font(Decode(logFont.AsSpan(18, stop-18), charset), charset);
                break;
            case 0x012D:
                var selected = slots[Index()];
                if (selected != Other) current = selected;
                break;
            case 0x01F0:
                int i = Index();
                Rejection.Require(!ReferenceEquals(current, slots[i]), "WMF_FONT", "删除了当前字体。");
                slots[i] = null;
                break;
            case 0x001E:
                saved.Push(current);
                break;
            case 0x0127:
                Need(2);
                Rejection.Require(r.ReadInt16() == -1 && saved.Count != 0, "WMF_FONT", "无法还原 WMF 字体状态。");
                current = saved.Pop();
                break;
            case 0x0A32 or 0x0521:
                Rejection.Require(current != null, "WMF_FONT", "WMF 文字没有可确认的字体。");
                Need(function == 0x0A32 ? 8 : 6);
                if (function == 0x0A32) r.ReadUInt32();
                int count = r.ReadUInt16();
                int header = 6;
                if (function == 0x0A32)
                {
                    int flags = r.ReadUInt16();
                    Rejection.Require((flags & ~6) == 0, "WMF_TEXT_FLAGS", "无法验证字形索引或特殊文字标志。");
                    if (flags != 0) r.ReadUInt64();
                    header = flags == 0 ? 8 : 16;
                }
                int required = header + count + count % 2;
                Rejection.Require(count > 0 && (bytes == required ||
                    (function == 0x0A32 && bytes == required + count * 2)),
                    "WMF_TEXT_SIZE", "文字长度或字符间距记录不符合预期。");
                texts.Add((current!, Decode(r.ReadBytes(count), current!.Charset)));
                break;
        }
    }

    internal void Verify(WmfSourceText[] expected)
    {
        Rejection.Require(texts.Count == expected.Length, "WMF_TEXT_LOSS",
            $"原图单行文字 {expected.Length} 条，WMF 中有 {texts.Count} 条。不能确认文字完整。");
        var remaining = expected.ToList();
        foreach (var (font, value) in texts)
        {
            int index = remaining.FindIndex(source => source.Value == value && source.Charset == font.Charset &&
                source.Families.Contains(font.Name, StringComparer.OrdinalIgnoreCase));
            Rejection.Require(index >= 0, "WMF_TEXT_LOSS",
                $"原文、实际选用字体或字符集与 WMF 不符。字符集 {font.Charset}，拒绝发布。");
            remaining.RemoveAt(index);
        }
    }
}
#endif

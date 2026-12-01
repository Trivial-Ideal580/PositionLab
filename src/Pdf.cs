using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PositionLab {
sealed class PdfTextItem {
    internal string Text = "";
    internal double X, Y, Size;
    internal int Page;
}
sealed class PdfRow {
    internal int Page;
    internal double Y;
    internal string Text = "";
    internal readonly List<PdfTextItem> Items = new List<PdfTextItem>();
}
sealed class PdfPageData {
    internal int Number;
    internal PdfDictValue Data;
    internal PdfDictValue Resources;
    internal readonly List<PdfTextItem> Items = new List<PdfTextItem>();
    internal readonly List<PdfRow> Rows = new List<PdfRow>();
}
static class Pdf {
    internal static List<PdfPageData> Read(string path) {
        byte[] data = File.ReadAllBytes(path);
        if (data.Length < 8 || data[0] != '%' || data[1] != 'P' || data[2] != 'D' || data[3] != 'F')
            throw new FormatException("不是有效的 PDF 文件。");
        var parser = new PdfParser(data);
        return parser.ParsePages();
    }
    internal static bool IsPdf(string path) {
        try {
            using (var stream = File.OpenRead(path)) {
                var head = new byte[4];
                if (stream.Read(head, 0, 4) != 4) return false;
                return head[0] == '%' && head[1] == 'P' && head[2] == 'D' && head[3] == 'F';
            }
        } catch (Exception) { return false; }
    }
}

// ---------- PDF object model ----------
abstract class PdfValue { }
sealed class PdfName : PdfValue {
    internal string Value;
    internal PdfName(string value) { Value = value; }
}
sealed class PdfOperator : PdfValue {
    internal string Value;
    internal PdfOperator(string value) { Value = value; }
}
sealed class PdfNumber : PdfValue {
    internal double Value;
    internal PdfNumber(double value) { Value = value; }
}
sealed class PdfStringValue : PdfValue {
    internal byte[] Bytes;
    internal PdfStringValue(byte[] bytes) { Bytes = bytes; }
}
sealed class PdfArrayValue : PdfValue {
    internal readonly List<PdfValue> Items = new List<PdfValue>();
}
sealed class PdfDictValue : PdfValue {
    internal readonly Dictionary<string,PdfValue> Items = new Dictionary<string,PdfValue>(StringComparer.Ordinal);
    internal PdfValue Get(string key) { PdfValue value; return Items.TryGetValue(key, out value) ? value : null; }
}
sealed class PdfRefValue : PdfValue {
    internal int Number;
    internal PdfRefValue(int number) { Number = number; }
}
sealed class PdfStreamValue : PdfValue {
    internal PdfDictValue Dict;
    internal byte[] Raw;
    internal PdfStreamValue(PdfDictValue dict, byte[] raw) { Dict = dict; Raw = raw; }
}

sealed class PdfParser {
    readonly byte[] data;
    readonly Dictionary<int,PdfValue> objects = new Dictionary<int,PdfValue>();
    readonly Dictionary<int,int> offsets = new Dictionary<int,int>();
    PdfDictValue trailer;
    readonly HashSet<int> loading = new HashSet<int>();

    internal PdfParser(byte[] bytes) {
        data = bytes;
        LoadXref();
        if (trailer == null) ScanObjects();
        if (trailer != null && trailer.Get("Encrypt") != null) throw new FormatException("PDF 已加密，暂不支持直接提取文本；请先用阅读器另存为未加密 PDF。");
    }

    // ---------- xref ----------
    void LoadXref() {
        int start = FindStartXref();
        int guard = 0;
        while (start >= 0 && start < data.Length && guard++ < 64) {
            int pos = start;
            SkipWhite(ref pos);
            if (Match(ref pos, "xref")) {
                ReadXrefTable(ref pos);
                SkipWhite(ref pos);
                if (Match(ref pos, "trailer")) trailer = ParseValueAt(ref pos) as PdfDictValue;
            } else {
                var stream = ParseObjectAt(start) as PdfStreamValue;
                if (stream == null) break;
                ReadXrefStream(stream);
            }
            if (trailer == null) break;
            var prev = trailer.Get("Prev");
            if (prev is PdfNumber) start = (int)((PdfNumber)prev).Value; else break;
        }
    }
    int FindStartXref() {
        int from = Math.Max(0, data.Length - 4096);
        string tail = Encoding.GetEncoding(28591).GetString(data, from, data.Length - from);
        int at = tail.LastIndexOf("startxref", StringComparison.Ordinal);
        if (at < 0) return -1;
        at += from + 9;
        while (at < data.Length && IsWhite(data[at])) at++;
        int value = 0, digits = 0;
        while (at < data.Length && data[at] >= '0' && data[at] <= '9') { value = value * 10 + (data[at] - '0'); at++; digits++; }
        return digits == 0 ? -1 : value;
    }
    void ReadXrefTable(ref int pos) {
        while (true) {
            SkipWhite(ref pos);
            if (pos >= data.Length) return;
            int save = pos;
            if (Match(ref pos, "trailer")) { pos = save; return; }
            int first, count;
            if (!ReadInt(ref pos, out first) || !ReadInt(ref pos, out count)) return;
            for (int i = 0; i < count; i++) {
                SkipWhite(ref pos);
                int offset, generation; char type;
                if (!ReadInt(ref pos, out offset)) return;
                SkipWhite(ref pos);
                if (!ReadInt(ref pos, out generation)) return;
                SkipWhite(ref pos);
                if (pos >= data.Length) return;
                type = (char)data[pos++];
                if (type == 'n') offsets[first + i] = offset;
            }
        }
    }
    void ReadXrefStream(PdfStreamValue stream) {
        if (trailer == null) trailer = stream.Dict;
        var w = stream.Dict.Get("W") as PdfArrayValue;
        var sizeValue = stream.Dict.Get("Size") as PdfNumber;
        if (w == null || sizeValue == null || w.Items.Count < 3) return;
        int[] widths = new int[3];
        for (int i = 0; i < 3; i++) widths[i] = (int)((PdfNumber)w.Items[i]).Value;
        byte[] bytes = DecodeStream(stream);
        int size = (int)sizeValue.Value;
        int index = 0;
        var indexArray = stream.Dict.Get("Index") as PdfArrayValue;
        int first = 0, count = size;
        if (indexArray != null && indexArray.Items.Count >= 2) { first = (int)((PdfNumber)indexArray.Items[0]).Value; count = (int)((PdfNumber)indexArray.Items[1]).Value; }
        int rowSize = widths[0] + widths[1] + widths[2];
        if (rowSize <= 0) return;
        for (int i = 0; i < count && index + rowSize <= bytes.Length; i++) {
            long type = ReadField(bytes, ref index, widths[0], 1);
            long f2 = ReadField(bytes, ref index, widths[1], 0);
            long f3 = ReadField(bytes, ref index, widths[2], 0);
            if (type == 1) offsets[first + i] = (int)f2;
            else if (type == 2) { /* 对象流；暂不展开 */ }
        }
    }
    static long ReadField(byte[] bytes, ref int index, int width, long fallback) {
        if (width <= 0) return fallback;
        long value = 0;
        for (int i = 0; i < width && index < bytes.Length; i++) value = (value << 8) | bytes[index++];
        return value;
    }
    void ScanObjects() {
        string text = Encoding.GetEncoding(28591).GetString(data);
        foreach (Match match in Regex.Matches(text, @"(?m)^\s*(\d+)\s+(\d+)\s+obj\b")) {
            int number = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            if (!offsets.ContainsKey(number)) offsets[number] = match.Index;
        }
        if (trailer == null) {
            int at = text.LastIndexOf("trailer", StringComparison.Ordinal);
            if (at >= 0) { int pos = at + 7; trailer = ParseValueAt(ref pos) as PdfDictValue; }
        }
    }

    // ---------- objects ----------
    PdfValue GetObject(int number) {
        PdfValue value;
        if (objects.TryGetValue(number, out value)) return value;
        int offset;
        if (!offsets.TryGetValue(number, out offset)) return null;
        if (!loading.Add(number)) return null;
        try {
            value = ParseObjectAt(offset);
            objects[number] = value;
            return value;
        } finally { loading.Remove(number); }
    }
    PdfValue ParseObjectAt(int offset) {
        int pos = offset;
        SkipWhite(ref pos);
        int number, generation;
        if (!ReadInt(ref pos, out number) || !ReadInt(ref pos, out generation)) return null;
        SkipWhite(ref pos);
        if (!Match(ref pos, "obj")) return null;
        var value = ParseValueAt(ref pos);
        SkipWhite(ref pos);
        if (Match(ref pos, "stream")) {
            var dict = value as PdfDictValue;
            if (dict == null) return value;
            if (pos + 1 < data.Length && data[pos] == '\r') { pos++; if (pos < data.Length && data[pos] == '\n') pos++; }
            else if (pos < data.Length && data[pos] == '\n') pos++;
            int length = -1;
            var lengthValue = dict.Get("Length");
            if (lengthValue is PdfNumber) length = (int)((PdfNumber)lengthValue).Value;
            else if (lengthValue is PdfRefValue) {
                var resolved = GetObject(((PdfRefValue)lengthValue).Number) as PdfNumber;
                if (resolved != null) length = (int)resolved.Value;
            }
            int end = length >= 0 && pos + length <= data.Length ? pos + length : IndexOf(pos, "endstream");
            if (end < pos) end = data.Length;
            var raw = new byte[end - pos];
            Array.Copy(data, pos, raw, 0, raw.Length);
            return new PdfStreamValue(dict, raw);
        }
        return value;
    }
    PdfValue ParseValueAt(ref int pos) {
        SkipWhite(ref pos);
        if (pos >= data.Length) return null;
        if (Match(ref pos, "<<")) {
            var dict = new PdfDictValue();
            while (true) {
                SkipWhite(ref pos);
                if (pos >= data.Length) return dict;
                if (Match(ref pos, ">>")) return dict;
                int before = pos;
                var key = ParseValueAt(ref pos) as PdfName;
                if (key == null || key.Value.Length == 0) { if (pos == before) pos++; continue; }
                dict.Items[key.Value] = ParseValueAt(ref pos);
            }
        }
        if (Match(ref pos, "[")) {
            var array = new PdfArrayValue();
            while (true) {
                SkipWhite(ref pos);
                if (pos >= data.Length) return array;
                if (Match(ref pos, "]")) return array;
                array.Items.Add(ParseValueAt(ref pos));
            }
        }
        char ch = (char)data[pos];
        if (ch == '/') {
            pos++;
            var builder = new StringBuilder();
            while (pos < data.Length && !IsWhite(data[pos]) && "()<>[]{}/%".IndexOf((char)data[pos]) < 0) {
                if (data[pos] == '#' && pos + 2 < data.Length) {
                    builder.Append((char)Convert.ToInt32(Encoding.ASCII.GetString(data, pos + 1, 2), 16));
                    pos += 3;
                } else builder.Append((char)data[pos++]);
            }
            return new PdfName(builder.ToString());
        }
        if (ch == '(') return new PdfStringValue(ReadLiteralString(ref pos));
        if (ch == '<') {
            pos++;
            return new PdfStringValue(ReadHexString(ref pos, '>'));
        }
        if (ch >= '0' && ch <= '9' || ch == '+' || ch == '-' || ch == '.') {
            int save = pos;
            double number;
            if (ReadNumber(ref pos, out number)) {
                int after = pos;
                SkipWhite(ref pos);
                int generation;
                if (ReadInt(ref pos, out generation)) {
                    SkipWhite(ref pos);
                    if (pos < data.Length && data[pos] == 'R') { pos++; return new PdfRefValue((int)number); }
                }
                pos = after;
                return new PdfNumber(number);
            }
            pos = save;
        }
        string keyword = ReadBare(ref pos);
        if (keyword.Length == 0) { pos++; return new PdfName(""); }
        if (keyword == "true" || keyword == "false" || keyword == "null") return new PdfName(keyword);
        return new PdfName(keyword);
    }

    // ---------- pages ----------
    internal List<PdfPageData> ParsePages() {
        var pages = new List<PdfPageData>();
        if (trailer == null) throw new FormatException("PDF 缺少 trailer，无法定位页面。");
        var root = Resolve(trailer.Get("Root")) as PdfDictValue;
        var rootRaw = trailer.Get("Root");
        if (root == null) throw new FormatException("PDF 缺少文档目录。");
        var pagesRoot = Resolve(root.Get("Pages")) as PdfDictValue;
        if (pagesRoot == null) throw new FormatException("PDF 缺少页面树。");
        CollectPages(pagesRoot, null, pages, 0);
        if (pages.Count == 0) throw new FormatException("PDF 没有可读取的页面。");
        for (int i = 0; i < pages.Count; i++) {
            var page = pages[i];
            page.Number = i + 1;
            RenderPage(page);
        }
        return pages;
    }
    void CollectPages(PdfDictValue node,PdfDictValue inherited,List<PdfPageData> pages,int depth) {
        if (depth > 32 || pages.Count > 5000) return;
        var type = Name(node.Get("Type"));
        var resources = Resolve(node.Get("Resources")) as PdfDictValue ?? inherited;
        if (type == "Page") {
            var page = new PdfPageData();
            page.Data = node;
            page.Resources = resources;
            pages.Add(page);
            return;
        }
        var kids = Resolve(node.Get("Kids")) as PdfArrayValue;
        if (kids == null) return;
        foreach (var kid in kids.Items) {
            var child = Resolve(kid) as PdfDictValue;
            if (child != null) CollectPages(child, resources, pages, depth + 1);
        }
    }
    void RenderPage(PdfPageData page) {
        var contents = Resolve(page.Data.Get("Contents"));
        var streams = new List<PdfStreamValue>();
        if (contents is PdfStreamValue) streams.Add((PdfStreamValue)contents);
        else if (contents is PdfArrayValue) foreach (var item in ((PdfArrayValue)contents).Items) {
            var stream = Resolve(item) as PdfStreamValue;
            if (stream != null) streams.Add(stream);
        }
        if (streams.Count == 0) return;
        var builder = new MemoryStream();
        foreach (var stream in streams) {
            var bytes = DecodeStream(stream);
            builder.Write(bytes, 0, bytes.Length);
            builder.WriteByte((byte)'\n');
        }
        var fonts = LoadFonts(page.Resources);
        var renderer = new PdfTextRenderer(page, fonts);
        var contentBytes = builder.ToArray();
        renderer.Run(contentBytes);
        BuildRows(page);
    }

    // ---------- fonts ----------
    Dictionary<string,PdfFont> LoadFonts(PdfDictValue resources) {
        var result = new Dictionary<string,PdfFont>(StringComparer.Ordinal);
        if (resources == null) return result;
        var fonts = Resolve(resources.Get("Font")) as PdfDictValue;
        if (fonts == null) return result;
        foreach (var pair in fonts.Items) {
            var dict = Resolve(pair.Value) as PdfDictValue;
            if (dict != null) result[pair.Key] = new PdfFont(this, dict);
        }
        return result;
    }

    // ---------- streams ----------
    internal byte[] DecodeStream(PdfStreamValue stream) {
        var filter = Resolve(stream.Dict.Get("Filter"));
        var names = new List<string>();
        if (filter is PdfName) names.Add(((PdfName)filter).Value);
        else if (filter is PdfArrayValue) foreach (var item in ((PdfArrayValue)filter).Items) { var name = Resolve(item) as PdfName; if (name != null) names.Add(name.Value); }
        byte[] bytes = stream.Raw;
        foreach (string name in names) {
            if (name == "FlateDecode" || name == "Fl") bytes = Inflate(bytes);
            else if (name == "ASCIIHexDecode" || name == "AHx") bytes = AsciiHex(bytes);
            else throw new FormatException("暂不支持 PDF 流过滤器 " + name + "。");
        }
        return bytes;
    }
    static byte[] Inflate(byte[] bytes) {
        int start = 0;
        if (bytes.Length >= 2 && bytes[0] == 0x78) start = 2;
        try {
            using (var input = new MemoryStream(bytes, start, bytes.Length - start))
            using (var deflate = new DeflateStream(input, CompressionMode.Decompress))
            using (var output = new MemoryStream()) {
                var buffer = new byte[8192];
                int read;
                while ((read = deflate.Read(buffer, 0, buffer.Length)) > 0) {
                    if (output.Length > 128L * 1024 * 1024) throw new FormatException("PDF 解压后超过 128 MB，已拒绝解析。");
                    output.Write(buffer, 0, read);
                }
                return output.ToArray();
            }
        } catch (InvalidDataException) {
            throw new FormatException("PDF 压缩流损坏或使用了不支持的压缩方式，无法提取文本。");
        }
    }
    static byte[] AsciiHex(byte[] bytes) {
        var text = Encoding.ASCII.GetString(bytes);
        var builder = new List<byte>();
        int high = -1;
        foreach (char ch in text) {
            int value;
            if (ch == '>') break;
            if (ch >= '0' && ch <= '9') value = ch - '0';
            else if (ch >= 'a' && ch <= 'f') value = ch - 'a' + 10;
            else if (ch >= 'A' && ch <= 'F') value = ch - 'A' + 10;
            else continue;
            if (high < 0) high = value;
            else { builder.Add((byte)((high << 4) | value)); high = -1; }
        }
        if (high >= 0) builder.Add((byte)(high << 4));
        return builder.ToArray();
    }

    // ---------- primitives ----------
    internal PdfValue Resolve(PdfValue value) {
        int guard = 0;
        while (value is PdfRefValue && guard++ < 32) value = GetObject(((PdfRefValue)value).Number);
        return value;
    }
    internal static string Name(PdfValue value) {
        var name = value as PdfName;
        return name == null ? "" : name.Value;
    }
    internal static string Text(PdfStringValue value) {
        return value == null ? "" : Encoding.GetEncoding(28591).GetString(value.Bytes);
    }
    internal byte[] Data { get { return data; } }
    internal static bool IsWhite(byte value) { return value == 0 || value == 9 || value == 10 || value == 12 || value == 13 || value == 32; }
    void SkipWhite(ref int pos) { while (pos < data.Length && IsWhite(data[pos])) pos++; }
    bool Match(ref int pos,string token) {
        if (pos + token.Length > data.Length) return false;
        for (int i = 0; i < token.Length; i++) if (data[pos + i] != (byte)token[i]) return false;
        pos += token.Length;
        return true;
    }
    bool ReadInt(ref int pos,out int value) {
        value = 0; SkipWhite(ref pos);
        bool negative = false;
        if (pos < data.Length && (data[pos] == '-' || data[pos] == '+')) { negative = data[pos] == '-'; pos++; }
        int digits = 0;
        while (pos < data.Length && data[pos] >= '0' && data[pos] <= '9') { value = value * 10 + (data[pos] - '0'); pos++; digits++; }
        if (negative) value = -value;
        return digits > 0;
    }
    bool ReadNumber(ref int pos,out double value) {
        value = 0; SkipWhite(ref pos);
        int start = pos;
        if (pos < data.Length && (data[pos] == '-' || data[pos] == '+')) pos++;
        int digits = 0;
        while (pos < data.Length && data[pos] >= '0' && data[pos] <= '9') { pos++; digits++; }
        if (pos < data.Length && data[pos] == '.') { pos++; while (pos < data.Length && data[pos] >= '0' && data[pos] <= '9') { pos++; digits++; } }
        if (digits == 0) { pos = start; return false; }
        return double.TryParse(Encoding.ASCII.GetString(data, start, pos - start), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
    string ReadBare(ref int pos) {
        int start = pos;
        while (pos < data.Length && !IsWhite(data[pos]) && "()<>[]{}/%".IndexOf((char)data[pos]) < 0) pos++;
        return Encoding.GetEncoding(28591).GetString(data, start, pos - start);
    }
    byte[] ReadLiteralString(ref int pos) {
        pos++; // (
        var output = new List<byte>();
        int depth = 1;
        while (pos < data.Length) {
            byte ch = data[pos++];
            if (ch == '\\') {
                if (pos >= data.Length) break;
                byte next = data[pos++];
                switch (next) {
                    case (byte)'n': output.Add(10); break;
                    case (byte)'r': output.Add(13); break;
                    case (byte)'t': output.Add(9); break;
                    case (byte)'b': output.Add(8); break;
                    case (byte)'f': output.Add(12); break;
                    case (byte)'(': output.Add((byte)'('); break;
                    case (byte)')': output.Add((byte)')'); break;
                    case (byte)'\\': output.Add((byte)'\\'); break;
                    case (byte)'\r': if (pos < data.Length && data[pos] == '\n') pos++; break;
                    case (byte)'\n': break;
                    default:
                        if (next >= '0' && next <= '7') {
                            int value = next - '0';
                            for (int k = 0; k < 2 && pos < data.Length && data[pos] >= '0' && data[pos] <= '7'; k++) value = value * 8 + (data[pos++] - '0');
                            output.Add((byte)value);
                        } else output.Add(next);
                        break;
                }
                continue;
            }
            if (ch == '(') { depth++; output.Add(ch); continue; }
            if (ch == ')') { depth--; if (depth == 0) break; output.Add(ch); continue; }
            output.Add(ch);
        }
        return output.ToArray();
    }
    byte[] ReadHexString(ref int pos,char end) {
        var output = new List<byte>();
        int high = -1;
        while (pos < data.Length) {
            char ch = (char)data[pos++];
            if (ch == end) break;
            int value;
            if (ch >= '0' && ch <= '9') value = ch - '0';
            else if (ch >= 'a' && ch <= 'f') value = ch - 'a' + 10;
            else if (ch >= 'A' && ch <= 'F') value = ch - 'A' + 10;
            else continue;
            if (high < 0) high = value;
            else { output.Add((byte)((high << 4) | value)); high = -1; }
        }
        if (high >= 0) output.Add((byte)(high << 4));
        return output.ToArray();
    }
    int IndexOf(int from,string token) {
        for (int i = from; i + token.Length <= data.Length; i++) {
            bool ok = true;
            for (int k = 0; k < token.Length; k++) if (data[i + k] != (byte)token[k]) { ok = false; break; }
            if (ok) return i;
        }
        return data.Length;
    }

    // ---------- layout ----------
    static void BuildRows(PdfPageData page) {
        var items = page.Items.Where(x => !string.IsNullOrEmpty(x.Text)).OrderByDescending(x => x.Y).ThenBy(x => x.X).ToList();
        int index = 0;
        while (index < items.Count) {
            var row = new PdfRow { Page = page.Number, Y = items[index].Y };
            double size = Math.Max(4, items[index].Size);
            row.Items.Add(items[index]); index++;
            while (index < items.Count && Math.Abs(items[index].Y - row.Y) <= Math.Max(2.0, size * 0.35)) {
                row.Items.Add(items[index]); index++;
            }
            row.Items.Sort((a, b) => a.X.CompareTo(b.X));
            row.Text = Compose(row.Items);
            if (row.Text.Trim().Length > 0) page.Rows.Add(row);
        }
    }
    static string Compose(List<PdfTextItem> items) {
        var text = new StringBuilder();
        double lastEnd = double.NaN;
        double size = 9;
        foreach (var item in items) {
            double itemSize = Math.Max(4, item.Size);
            if (itemSize > size) size = itemSize;
            if (!double.IsNaN(lastEnd)) {
                double gap = item.X - lastEnd;
                if (gap > Math.Max(1.2, size * 0.18) && text.Length > 0 && text[text.Length - 1] != ' ') {
                    int spaces = Math.Min(12, Math.Max(1, (int)Math.Round(gap / (size * 0.28))));
                    text.Append(' ', spaces);
                }
            }
            text.Append(item.Text);
            lastEnd = item.X + EstimateWidth(item.Text, itemSize);
        }
        return text.ToString().TrimEnd();
    }
    internal static double EstimateWidth(string text,double size) {
        double width = 0;
        foreach (char ch in text) width += size * (IsWide(ch) ? 1.0 : 0.52);
        return width;
    }
    internal static bool IsWide(char ch) {
        return ch >= 0x2E80 && ch <= 0x9FFF || ch >= 0xF900 && ch <= 0xFAFF || ch >= 0xFF00 && ch <= 0xFFEF;
    }
}
sealed class PdfTextRenderer {
    readonly PdfPageData page;
    readonly Dictionary<string,PdfFont> fonts;
    double[] ctm = {1,0,0,1,0,0};
    readonly Stack<double[]> stack = new Stack<double[]>();
    double[] tm = {1,0,0,1,0,0}, tlm = {1,0,0,1,0,0};
    double fontSize = 12, leading = 0, charSpacing = 0, wordSpacing = 0, horizontal = 1;
    int renderMode;
    string fontName = "";
    public PdfTextRenderer(PdfPageData page,Dictionary<string,PdfFont> fonts) { this.page = page; this.fonts = fonts; }
    internal void Run(byte[] content) {
        var reader = new ContentReader(content);
        var operands = new List<PdfValue>();
        while (true) {
            PdfValue token = reader.Next();
            if (token == null) break;
            var op = token as PdfOperator;
            if (op == null) { operands.Add(token); continue; }
            string word = op.Value;
            if (word == "q") { stack.Push((double[])ctm.Clone()); }
            else if (word == "Q") { if (stack.Count > 0) ctm = stack.Pop(); }
            else if (word == "cm") {
                if (operands.Count >= 6) {
                    var m = Numbers(operands, 6);
                    ctm = Multiply(ctm, m);
                }
            } else if (word == "BT") { tm = new double[]{1,0,0,1,0,0}; tlm = (double[])tm.Clone(); }
            else if (word == "Tf") {
                if (operands.Count >= 2) {
                    var name = operands[operands.Count - 2] as PdfName;
                    var size = operands[operands.Count - 1] as PdfNumber;
                    if (name != null) fontName = name.Value;
                    if (size != null) fontSize = size.Value;
                }
            } else if (word == "TL") { if (operands.Count > 0) leading = Number(operands[operands.Count - 1], leading); }
            else if (word == "Tc") { if (operands.Count > 0) charSpacing = Number(operands[operands.Count - 1], charSpacing); }
            else if (word == "Tw") { if (operands.Count > 0) wordSpacing = Number(operands[operands.Count - 1], wordSpacing); }
            else if (word == "Tz") { if (operands.Count > 0) horizontal = Number(operands[operands.Count - 1], 100) / 100; }
            else if (word == "Tr") { if (operands.Count > 0) renderMode = (int)Number(operands[operands.Count - 1], 0); }
            else if (word == "Tm") {
                if (operands.Count >= 6) { tm = Numbers(operands, 6); tlm = (double[])tm.Clone(); }
            } else if (word == "Td" || word == "TD") {
                if (operands.Count >= 2) {
                    double tx = Number(operands[operands.Count - 2], 0), ty = Number(operands[operands.Count - 1], 0);
                    MoveText(tx, ty);
                    if (word == "TD") leading = -ty;
                }
            } else if (word == "T*") { MoveText(0, -leading); }
            else if (word == "Tj") { if (operands.Count > 0) Show(operands[operands.Count - 1] as PdfStringValue); }
            else if (word == "TJ") { if (operands.Count > 0) ShowArray(operands[operands.Count - 1] as PdfArrayValue); }
            else if (word == "'") { MoveText(0, -leading); if (operands.Count > 0) Show(operands[operands.Count - 1] as PdfStringValue); }
            else if (word == "\"") {
                if (operands.Count >= 3) {
                    wordSpacing = Number(operands[operands.Count - 3], wordSpacing);
                    charSpacing = Number(operands[operands.Count - 2], charSpacing);
                }
                MoveText(0, -leading);
                if (operands.Count > 0) Show(operands[operands.Count - 1] as PdfStringValue);
            }
            operands.Clear();
        }
    }
    void MoveText(double tx,double ty) {
        tlm[4] += tx * tlm[0] + ty * tlm[2];
        tlm[5] += tx * tlm[1] + ty * tlm[3];
        tm = (double[])tlm.Clone();
    }
    void Show(PdfStringValue value) {
        if (value == null) return;
        PdfFont font;
        if (!fonts.TryGetValue(fontName, out font)) font = null;
        string text = font == null ? Fallback(value.Bytes) : font.Decode(value.Bytes);
        if (text.Length == 0) return;
        if (renderMode != 3) {
            double x = tm[4] * ctm[0] + tm[5] * ctm[2] + ctm[4];
            double y = tm[4] * ctm[1] + tm[5] * ctm[3] + ctm[5];
            double scale = Math.Sqrt(Math.Abs(tm[0] * tm[3] - tm[1] * tm[2]));
            if (scale <= 0) scale = 1;
            page.Items.Add(new PdfTextItem { Text = text, X = x, Y = y, Size = Math.Max(1, fontSize * scale), Page = page.Number });
        }
        // 粗略推进文本矩阵；多数 PDF 每个单元格都会重新 Tm/Td，因此只影响同一串内的字距。
        double advance = 0;
        foreach (char ch in text) advance += fontSize * (PdfParser.IsWide(ch) ? 1.0 : 0.52) * horizontal + charSpacing + (ch == ' ' ? wordSpacing : 0);
        tm[4] += advance * tm[0];
        tm[5] += advance * tm[1];
    }
    void ShowArray(PdfArrayValue array) {
        if (array == null) return;
        foreach (var item in array.Items) {
            var text = item as PdfStringValue;
            if (text != null) { Show(text); continue; }
            var number = item as PdfNumber;
            if (number != null) {
                double adjust = -number.Value / 1000.0 * fontSize;
                tm[4] += adjust * tm[0];
                tm[5] += adjust * tm[1];
            }
        }
    }
    static string Fallback(byte[] bytes) { return Encoding.GetEncoding(1252).GetString(bytes); }
    static double Number(PdfValue value,double fallback) { var number = value as PdfNumber; return number == null ? fallback : number.Value; }
    static double[] Numbers(List<PdfValue> values,int count) {
        var result = new double[6];
        int start = values.Count - count;
        for (int i = 0; i < 6; i++) {
            int at = start + Math.Min(i, count - 1);
            var number = values[at] as PdfNumber;
            result[i] = number == null ? (i == 0 || i == 3 ? 1 : 0) : number.Value;
        }
        return result;
    }
    internal static double[] Multiply(double[] a,double[] b) {
        return new[]{
            a[0]*b[0]+a[1]*b[2], a[0]*b[1]+a[1]*b[3],
            a[2]*b[0]+a[3]*b[2], a[2]*b[1]+a[3]*b[3],
            a[4]*b[0]+a[5]*b[2]+b[4], a[4]*b[1]+a[5]*b[3]+b[5]
        };
    }
}

sealed class ContentReader {
    readonly byte[] data;
    int pos, calls;
    internal ContentReader(byte[] content) { data = content; }
    internal PdfValue Next() {
        if (++calls > 5000000) throw new FormatException("PDF 内容流解析超过安全上限。");
        while (pos < data.Length) {
            byte ch = data[pos];
            if (PdfParser.IsWhite(ch)) { pos++; continue; }
            if (ch == '%') { while (pos < data.Length && data[pos] != '\n' && data[pos] != '\r') pos++; continue; }
            if (ch == '(') return new PdfStringValue(ReadLiteral());
            if (ch == '<' && pos + 1 < data.Length && data[pos + 1] == '<') { pos += 2; SkipDict(); return new PdfName("<<"); }
            if (ch == '<') return new PdfStringValue(ReadHex());
            if (ch == '[') { pos++; var array = new PdfArrayValue(); while (true) { var item = Next(); if (item == null) break; if (item is PdfName && ((PdfName)item).Value == "]") break; array.Items.Add(item); } return array; }
            if (ch == ']') { pos++; return new PdfName("]"); }
            if (ch == '/') { pos++; int start = pos; while (pos < data.Length && !PdfParser.IsWhite(data[pos]) && "()<>[]{}/%".IndexOf((char)data[pos]) < 0) pos++; return new PdfName(Encoding.GetEncoding(28591).GetString(data, start, pos - start)); }
            if (ch == '+' || ch == '-' || ch == '.' || ch >= '0' && ch <= '9') {
                int start = pos; pos++;
                while (pos < data.Length && (data[pos] >= '0' && data[pos] <= '9' || data[pos] == '.' || data[pos] == '-' || data[pos] == '+')) pos++;
                double value;
                if (double.TryParse(Encoding.ASCII.GetString(data, start, pos - start), NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return new PdfNumber(value);
                continue;
            }
            if (ch == 'B' && MatchWord("BI")) { SkipInlineImage(); continue; }
            int at = pos;
            while (pos < data.Length && !PdfParser.IsWhite(data[pos]) && "()<>[]{}/%".IndexOf((char)data[pos]) < 0) pos++;
            if (pos == at) { pos++; continue; }
            return new PdfOperator(Encoding.GetEncoding(28591).GetString(data, at, pos - at));
        }
        return null;
    }
    bool MatchWord(string word) {
        if (pos + word.Length > data.Length) return false;
        for (int i = 0; i < word.Length; i++) if (data[pos + i] != (byte)word[i]) return false;
        return true;
    }
    void SkipDict() { int depth = 1; while (pos < data.Length && depth > 0) { if (data[pos] == '<' && pos + 1 < data.Length && data[pos + 1] == '<') { depth++; pos += 2; } else if (data[pos] == '>' && pos + 1 < data.Length && data[pos + 1] == '>') { depth--; pos += 2; } else pos++; } }
    void SkipInlineImage() {
        pos += 2;
        while (pos + 1 < data.Length) {
            if (data[pos] == 'I' && data[pos + 1] == 'D') { pos += 2; break; }
            pos++;
        }
        while (pos + 1 < data.Length) {
            if (data[pos] == 'E' && data[pos + 1] == 'I' && (pos == 0 || PdfParser.IsWhite(data[pos - 1])) && (pos + 2 >= data.Length || PdfParser.IsWhite(data[pos + 2]))) { pos += 2; return; }
            pos++;
        }
    }
    byte[] ReadLiteral() {
        pos++;
        var output = new List<byte>(); int depth = 1;
        while (pos < data.Length) {
            byte ch = data[pos++];
            if (ch == '\\') {
                if (pos >= data.Length) break;
                byte next = data[pos++];
                if (next == 'n') output.Add(10); else if (next == 'r') output.Add(13); else if (next == 't') output.Add(9);
                else if (next == 'b') output.Add(8); else if (next == 'f') output.Add(12);
                else if (next == '\r') { if (pos < data.Length && data[pos] == '\n') pos++; }
                else if (next == '\n') { }
                else if (next >= '0' && next <= '7') {
                    int value = next - '0';
                    for (int k = 0; k < 2 && pos < data.Length && data[pos] >= '0' && data[pos] <= '7'; k++) value = value * 8 + (data[pos++] - '0');
                    output.Add((byte)value);
                } else output.Add(next);
                continue;
            }
            if (ch == '(') { depth++; output.Add(ch); continue; }
            if (ch == ')') { depth--; if (depth == 0) break; output.Add(ch); continue; }
            output.Add(ch);
        }
        return output.ToArray();
    }
    byte[] ReadHex() {
        pos++;
        var output = new List<byte>(); int high = -1;
        while (pos < data.Length) {
            char ch = (char)data[pos++];
            if (ch == '>') break;
            int value;
            if (ch >= '0' && ch <= '9') value = ch - '0'; else if (ch >= 'a' && ch <= 'f') value = ch - 'a' + 10; else if (ch >= 'A' && ch <= 'F') value = ch - 'A' + 10; else continue;
            if (high < 0) high = value; else { output.Add((byte)((high << 4) | value)); high = -1; }
        }
        if (high >= 0) output.Add((byte)(high << 4));
        return output.ToArray();
    }
}

sealed class PdfFont {
    readonly Dictionary<int,string> map = new Dictionary<int,string>();
    readonly bool twoByte;
    internal PdfFont(PdfParser parser,PdfDictValue dict) {
        string subtype = PdfParser.Name(parser.Resolve(dict.Get("Subtype")));
        string encoding = PdfParser.Name(parser.Resolve(dict.Get("Encoding")));
        twoByte = subtype == "Type0" || encoding.StartsWith("Identity", StringComparison.Ordinal);
        var toUnicode = parser.Resolve(dict.Get("ToUnicode")) as PdfStreamValue;
        if (toUnicode != null) {
            byte[] bytes = parser.DecodeStream(toUnicode);
            ParseCMap(Encoding.GetEncoding(28591).GetString(bytes), map);
        }
    }
    internal string Decode(byte[] bytes) {
        if (bytes == null || bytes.Length == 0) return "";
        var text = new StringBuilder();
        if (twoByte) {
            for (int i = 0; i + 1 < bytes.Length; i += 2) {
                int code = bytes[i] << 8 | bytes[i + 1];
                string value;
                if (map.TryGetValue(code, out value)) text.Append(value);
                else text.Append('\uFFFD');
            }
        } else {
            foreach (byte b in bytes) {
                string value;
                if (map.TryGetValue(b, out value)) text.Append(value);
                else text.Append((char)b);
            }
        }
        return text.ToString();
    }
    static void ParseCMap(string text,Dictionary<int,string> map) {
        foreach (Match block in Regex.Matches(text, @"beginbfchar(.*?)endbfchar", RegexOptions.Singleline)) {
            var hex = Regex.Matches(block.Groups[1].Value, "<([0-9A-Fa-f]+)>");
            for (int i = 0; i + 1 < hex.Count; i += 2) map[HexInt(hex[i].Groups[1].Value)] = HexUnicode(hex[i + 1].Groups[1].Value);
        }
        foreach (Match block in Regex.Matches(text, @"beginbfrange(.*?)endbfrange", RegexOptions.Singleline)) {
            var matches = Regex.Matches(block.Groups[1].Value, @"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>\s*(?:<([0-9A-Fa-f]+)>|\[(.*?)\])", RegexOptions.Singleline);
            foreach (Match match in matches) {
                int low = HexInt(match.Groups[1].Value), high = HexInt(match.Groups[2].Value);
                if (match.Groups[3].Success) {
                    string start = HexUnicode(match.Groups[3].Value);
                    for (int code = low, k = 0; code <= high; code++, k++) map[code] = Increment(start, k);
                } else {
                    var destinations = Regex.Matches(match.Groups[4].Value, "<([0-9A-Fa-f]+)>");
                    for (int code = low, k = 0; code <= high && k < destinations.Count; code++, k++) map[code] = HexUnicode(destinations[k].Groups[1].Value);
                }
            }
        }
    }
    static int HexInt(string hex) { return int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture); }
    static string HexUnicode(string hex) {
        if (hex.Length % 2 != 0) hex += "0";
        var bytes = new byte[hex.Length / 2];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = byte.Parse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return Encoding.BigEndianUnicode.GetString(bytes);
    }
    static string Increment(string start,int delta) {
        if (start.Length == 0) return start;
        var chars = start.ToCharArray();
        int code = chars[chars.Length - 1] + delta;
        chars[chars.Length - 1] = (char)code;
        return new string(chars);
    }
}
}

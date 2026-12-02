using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;

namespace PositionLab {
sealed class IndexDef {
    internal readonly string Code, Name, Source;
    internal IndexDef(string code,string name,string source) { Code=code; Name=name; Source=source; }
}
static class IndexData {
    // 代码统一加 IDX 前缀，避免与个股 000001 等代码冲突。
    internal static readonly IndexDef[] All = {
        new IndexDef("IDX000001","上证指数","000001.SH"),
        new IndexDef("IDX399001","深证成指","399001.SZ"),
        new IndexDef("IDX000300","沪深300","000300.SH"),
        new IndexDef("IDX000510","中证A500","000510.SH"),
        new IndexDef("IDX399006","创业板指","399006.SZ"),
        new IndexDef("IDX000688","科创50","000688.SH"),
        new IndexDef("IDX000905","中证500","000905.SH"),
        new IndexDef("IDX000852","中证1000","000852.SH"),
        new IndexDef("IDX000016","上证50","000016.SH"),
        new IndexDef("IDX899050","北证50","899050.BJ")
    };
    static Dictionary<string,IndexDef> _byCode;
    internal static IndexDef Find(string code) {
        if (_byCode == null) _byCode = All.ToDictionary(x => x.Code, x => x, StringComparer.OrdinalIgnoreCase);
        IndexDef def;
        return _byCode.TryGetValue(code ?? "", out def) ? def : null;
    }
    internal static string Name(string code) {
        var def = Find(code);
        return def == null ? code : def.Name;
    }
    internal static string Label(string code) {
        var def = Find(code);
        return def == null ? code : def.Name + "（" + def.Code + "）";
    }
    internal static Dictionary<string,Series> Load() {
        var market = new Dictionary<string,Series>(StringComparer.OrdinalIgnoreCase);
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var def in All) {
            string resource = "PositionLab.Indices." + def.Code + ".csv.gz";
            using (var stream = assembly.GetManifestResourceStream(resource)) {
                if (stream == null) continue;
                using (var gzip = new GZipStream(stream, CompressionMode.Decompress))
                using (var reader = new StreamReader(gzip, Encoding.UTF8)) {
                    var bars = new List<Bar>();
                    string line;
                    bool header = true;
                    while ((line = reader.ReadLine()) != null) {
                        if (header) { header = false; if (line.StartsWith("symbol", StringComparison.OrdinalIgnoreCase)) continue; }
                        if (line.Length == 0) continue;
                        var cells = line.Split(',');
                        if (cells.Length < 7) continue;
                        DateTime date;
                        double open, high, low, close, volume;
                        if (!DateTime.TryParseExact(cells[1], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) continue;
                        if (!double.TryParse(cells[2], NumberStyles.Float, CultureInfo.InvariantCulture, out open)) continue;
                        if (!double.TryParse(cells[3], NumberStyles.Float, CultureInfo.InvariantCulture, out high)) continue;
                        if (!double.TryParse(cells[4], NumberStyles.Float, CultureInfo.InvariantCulture, out low)) continue;
                        if (!double.TryParse(cells[5], NumberStyles.Float, CultureInfo.InvariantCulture, out close)) continue;
                        if (!double.TryParse(cells[6], NumberStyles.Float, CultureInfo.InvariantCulture, out volume)) volume = 0;
                        if (close <= 0 || high <= 0) continue;
                        bars.Add(new Bar { Date = date, Open = open, High = high, Low = low, Close = close, Volume = volume });
                    }
                    if (bars.Count >= 2) market[def.Code] = new Series(def.Code, bars);
                }
            }
        }
        return market;
    }
}
}

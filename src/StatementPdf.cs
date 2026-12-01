using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PositionLab {
sealed class StatementDetail {
    internal string Section = "", Label = "";
    internal double Current = double.NaN, Prior = double.NaN;
}
sealed class PdfStatementExtraction {
    internal List<string[]> Rows = new List<string[]>();
    internal readonly List<StatementDetail> Details = new List<StatementDetail>();
    internal string Symbol = "", Note = "", UnitText = "元";
    internal DateTime Period;
    internal int Pages;
    internal double UnitScale = 1;
}
static class StatementPdf {
    internal static PdfStatementExtraction Extract(string path) {
        var pages = Pdf.Read(path);
        var rows = pages.SelectMany(p => p.Rows).ToList();
        if (rows.Count == 0) throw new FormatException("PDF 里没有可提取的文本。若这是扫描件（图片型 PDF），请改用同花顺导出的表格，或用 OCR 后再导入。");
        string full = string.Join("\n", rows.Select(r => r.Text));
        var result = new PdfStatementExtraction { Pages = pages.Count };
        result.Period = DetectPeriod(full);
        var symbol = Regex.Match(full, @"证券代码[：:]\s*([0-9]{5,6})");
        if (symbol.Success) result.Symbol = symbol.Groups[1].Value;
        DetectUnit(full, result);
        var current = new Dictionary<string,double>(StringComparer.Ordinal);
        var prior = new Dictionary<string,double>(StringComparer.Ordinal);
        var incomeStart = FindStatement(rows, "合并利润表");
        var cashStart = FindStatement(rows, "合并现金流量表");
        var balanceStart = FindStatement(rows, "合并资产负债表");
        if (incomeStart < 0) incomeStart = FindStatement(rows, "利润表");
        if (cashStart < 0) cashStart = FindStatement(rows, "现金流量表");
        if (balanceStart < 0) balanceStart = FindStatement(rows, "资产负债表");
        if (incomeStart < 0 || cashStart < 0 || balanceStart < 0)
            throw new FormatException("PDF 中没有找到「合并利润表 / 合并现金流量表 / 合并资产负债表」。目前只支持带可复制文本的定期报告。");
        int incomeEnd = SectionEnd(rows, incomeStart, new[]{"合并现金流量表", "合并资产负债表", "母公司利润表", "母公司现金流量表", "母公司资产负债表"});
        int cashEnd = SectionEnd(rows, cashStart, new[]{"合并利润表", "合并资产负债表", "母公司利润表", "母公司现金流量表", "母公司资产负债表"});
        int balanceEnd = SectionEnd(rows, balanceStart, new[]{"合并利润表", "合并现金流量表", "母公司利润表", "母公司现金流量表", "母公司资产负债表"});
        double revenue, priorRevenue, cost, priorCost, net, priorNet, eps, priorEps, ocf, priorOcf;
        double assets, priorAssets, liabilities, priorLiabilities, equity, priorEquity;
        bool hasRevenue = TryPair(rows, incomeStart, incomeEnd, new[]{"营业总收入", "营业收入"}, "", out revenue, out priorRevenue);
        bool hasCost = TryPair(rows, incomeStart, incomeEnd, new[]{"营业成本"}, "营业总成本", out cost, out priorCost);
        bool hasNet = TryPair(rows, incomeStart, incomeEnd, new[]{"归属于母公司股东的净利", "归属于母公司所有者的净利"}, "", out net, out priorNet);
        bool hasEps = TryPair(rows, incomeStart, incomeEnd, new[]{"基本每股收益"}, "", out eps, out priorEps);
        bool hasOcf = TryPair(rows, cashStart, cashEnd, new[]{"经营活动产生的现金流量净额"}, "", out ocf, out priorOcf);
        bool hasAssets = TryPair(rows, balanceStart, balanceEnd, new[]{"资产总计", "资产合计"}, "", out assets, out priorAssets);
        bool hasLiabilities = TryPair(rows, balanceStart, balanceEnd, new[]{"负债合计"}, "", out liabilities, out priorLiabilities);
        bool hasEquity = TryPair(rows, balanceStart, balanceEnd, new[]{"归属于母公司所有者权益", "归属于母公司股东权益"}, "", out equity, out priorEquity);
        double shareCapital, priorShareCapital;
        bool hasShareCapital = TryPair(rows, balanceStart, balanceEnd, new[]{"股本", "实收资本"}, "", out shareCapital, out priorShareCapital);
        if (!hasRevenue || !hasNet)
            throw new FormatException("未能从 PDF 中识别「营业总收入」或「归属于母公司股东的净利润」。该文件可能不是标准定期报告，或报表版式暂不支持；可改用同花顺导出的表格。");
        double scale = result.UnitScale;
        revenue *= scale; priorRevenue *= scale; cost *= scale; priorCost *= scale;
        net *= scale; priorNet *= scale; ocf *= scale; priorOcf *= scale;
        assets *= scale; priorAssets *= scale; liabilities *= scale; priorLiabilities *= scale;
        equity *= scale; priorEquity *= scale; shareCapital *= scale; priorShareCapital *= scale;
        current["net_profit"] = net;
        current["revenue"] = revenue;
        current["eps"] = eps;
        if (hasCost) current["cost"] = cost;
        if (hasOcf) current["ocf"] = ocf;
        if (hasAssets) current["assets"] = assets;
        if (hasLiabilities) current["liabilities"] = liabilities;
        if (hasEquity) current["equity"] = equity;
        if (hasShareCapital) current["share_capital"] = shareCapital;
        bool hasPrior = hasNet && !double.IsNaN(priorNet) || hasRevenue && !double.IsNaN(priorRevenue);
        if (hasPrior) {
            prior["net_profit"] = priorNet; prior["revenue"] = priorRevenue; prior["eps"] = priorEps;
            if (hasCost) prior["cost"] = priorCost;
            if (hasOcf) prior["ocf"] = priorOcf;
            if (hasAssets) prior["assets"] = priorAssets;
            if (hasLiabilities) prior["liabilities"] = priorLiabilities;
            if (hasEquity) prior["equity"] = priorEquity;
            if (hasShareCapital) prior["share_capital"] = priorShareCapital;
        }
        var main = MainTable(rows, result.Period);
        double deducted, priorDeducted = double.NaN, reportedRoe = double.NaN, priorReportedRoe = double.NaN;
        if (TryMain(main, "扣除非经常性损益", "净利润", result.Period, out deducted, out priorDeducted)) {
            current["net_profit_deducted"] = deducted * scale;
            if (!double.IsNaN(priorDeducted)) prior["net_profit_deducted"] = priorDeducted * scale;
        }
        if (TryMainRoe(main, result.Period, out reportedRoe, out priorReportedRoe)) {
            current["roe"] = reportedRoe;
            if (!double.IsNaN(priorReportedRoe)) prior["roe"] = priorReportedRoe;
        }
        BuildDerived(current);
        if (hasPrior) BuildDerived(prior);
        if (!current.ContainsKey("roe") && current.ContainsKey("equity") && equity > 0) current["roe"] = 100 * net / equity;
        if (hasPrior && !prior.ContainsKey("roe") && prior.ContainsKey("equity") && priorEquity > 0) prior["roe"] = 100 * priorNet / priorEquity;
        var output = new List<string[]>();
        var periods = new List<DateTime>();
        if (hasPrior) periods.Add(result.Period.AddYears(-1));
        periods.Add(result.Period);
        var head = new List<string> { "科目\\时间" };
        foreach (var day in periods) head.Add(Data.Day(day));
        output.Add(head.ToArray());
        AddRow(output, "净利润(元)", "net_profit", current, prior, hasPrior, false);
        AddRow(output, "扣非净利润(元)", "net_profit_deducted", current, prior, hasPrior, false);
        AddRow(output, "营业总收入(元)", "revenue", current, prior, hasPrior, false);
        AddRow(output, "经营活动现金流量净额(元)", "ocf", current, prior, hasPrior, false);
        AddRow(output, "资产总计(元)", "assets", current, prior, hasPrior, false);
        AddRow(output, "负债合计(元)", "liabilities", current, prior, hasPrior, false);
        AddRow(output, "归属于母公司所有者权益(元)", "equity", current, prior, hasPrior, false);
        AddRow(output, "股本(元)", "share_capital", current, prior, hasPrior, false);
        AddRow(output, "基本每股收益(元)", "eps", current, prior, hasPrior, false);
        AddRow(output, "每股净资产(元)", "bps", current, prior, hasPrior, false);
        AddRow(output, "每股经营现金流(元)", "ocf_ps", current, prior, hasPrior, false);
        AddRow(output, "销售毛利率", "gross_margin", current, prior, hasPrior, true);
        AddRow(output, "销售净利率", "net_margin", current, prior, hasPrior, true);
        AddRow(output, "净资产收益率", "roe", current, prior, hasPrior, true);
        AddRow(output, "资产负债率", "debt_ratio", current, prior, hasPrior, true);
        result.Details.AddRange(DetailRows(rows, incomeStart, incomeEnd, "利润表", "稀释每股收益"));
        result.Details.AddRange(DetailRows(rows, balanceStart, balanceEnd, "资产负债表", "负债和所有者权益"));
        result.Details.AddRange(DetailRows(rows, cashStart, cashEnd, "现金流量表", "期末现金及现金等价物"));
        var detailNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var detail in result.Details) {
            if (detail.Label.Length == 0) continue;
            string name = detail.Section + "·" + detail.Label + "(元)";
            if (!detailNames.Add(name)) continue;
            var row = new List<string> { name };
            if (hasPrior) row.Add(Format(detail.Prior * scale, false));
            row.Add(Format(detail.Current * scale, false));
            output.Add(row.ToArray());
        }
        result.Rows = output;
        result.Note = "PDF 自动提取（" + pages.Count + " 页，单位 " + result.UnitText + "）：" + Data.Day(result.Period) +
            " 合并报表口径；净利率按归母净利/营收，每股指标按股本（面值 1 元）估算。只包含报告披露的期间，单季/TTM 需要合并多期报告或多期表格。" +
            (hasPrior ? " 同时提取了上年同期对比列。" : "");
        return result;
    }
    static void AddRow(List<string[]> output,string name,string key,Dictionary<string,double> current,Dictionary<string,double> prior,bool hasPrior,bool percent) {
        double value, previous;
        if (!current.TryGetValue(key, out value)) return;
        if (double.IsNaN(value)) return;
        var row = new List<string> { name };
        if (hasPrior) {
            if (prior.TryGetValue(key, out previous) && !double.IsNaN(previous)) row.Add(Format(previous, percent));
            else row.Add("");
        }
        row.Add(Format(value, percent));
        output.Add(row.ToArray());
    }
    static string Format(double value,bool percent) {
        if (double.IsNaN(value) || double.IsInfinity(value)) return "";
        return value.ToString(percent ? "0.####" : "0.####", Data.Inv) + (percent ? "%" : "");
    }
    static void BuildDerived(Dictionary<string,double> values) {
        double revenue, cost, net, assets, liabilities, equity, eps, ocf;
        if (values.TryGetValue("revenue", out revenue) && values.TryGetValue("cost", out cost) && revenue > 0)
            values["gross_margin"] = 100 * (revenue - cost) / revenue;
        if (values.TryGetValue("revenue", out revenue) && values.TryGetValue("net_profit", out net) && revenue > 0)
            values["net_margin"] = 100 * net / revenue;
        if (values.TryGetValue("assets", out assets) && values.TryGetValue("liabilities", out liabilities) && assets > 0)
            values["debt_ratio"] = 100 * liabilities / assets;
        if (values.TryGetValue("net_profit", out net) && values.TryGetValue("eps", out eps) && net > 0 && eps > 0) {
            double shares = double.NaN;
            double shareCapital;
            if (values.TryGetValue("share_capital", out shareCapital) && shareCapital > 0) shares = shareCapital; // A 股面值通常为 1 元
            else shares = net / eps;
            if (values.TryGetValue("equity", out equity) && shares > 0) values["bps"] = equity / shares;
            if (values.TryGetValue("ocf", out ocf) && shares > 0) values["ocf_ps"] = ocf / shares;
        }
        if (!values.ContainsKey("roe") && values.TryGetValue("equity", out equity) && values.TryGetValue("net_profit", out net) && equity > 0)
            values["roe"] = 100 * net / equity;
    }
    static DateTime DetectPeriod(string text) {
        var match = Regex.Match(text, @"(\d{4})\s*年\s*(半年度|年度|第?[一二三四]季度)\s*报告");
        if (!match.Success) throw new FormatException("未能从 PDF 标题识别报告期（如「2026 年第三季度报告」）。目前只支持 A 股定期报告 PDF。");
        int year = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        string kind = match.Groups[2].Value;
        if (kind == "年度") return new DateTime(year, 12, 31);
        if (kind == "半年度") return new DateTime(year, 6, 30);
        if (kind.Contains("一")) return new DateTime(year, 3, 31);
        if (kind.Contains("二")) return new DateTime(year, 6, 30);
        if (kind.Contains("三")) return new DateTime(year, 9, 30);
        return new DateTime(year, 12, 31);
    }
    static void DetectUnit(string text,PdfStatementExtraction result) {
        var match = Regex.Match(text, @"单位[：:]\s*(?:人民币)?\s*(百万元|千万元|亿元|万元|千元|元)");
        if (!match.Success) { result.UnitText = "元"; result.UnitScale = 1; return; }
        result.UnitText = match.Groups[1].Value;
        switch (result.UnitText) {
            case "百万元": result.UnitScale = 1e6; break;
            case "千万元": result.UnitScale = 1e7; break;
            case "亿元": result.UnitScale = 1e8; break;
            case "万元": result.UnitScale = 1e4; break;
            case "千元": result.UnitScale = 1e3; break;
            default: result.UnitScale = 1; break;
        }
    }
    static int FindStatement(List<PdfRow> rows,string name) {
        for (int i = rows.Count - 1; i >= 0; i--) if (NoSpace(rows[i].Text).Contains(name)) return i;
        return -1;
    }
    static int SectionEnd(List<PdfRow> rows,int start,string[] names) {
        int end = rows.Count;
        for (int i = start + 1; i < rows.Count; i++) {
            string text = NoSpace(rows[i].Text);
            foreach (string name in names) if (text.Contains(name)) return i;
        }
        return end;
    }
    static bool TryPair(List<PdfRow> rows,int start,int end,string[] labels,string exclude,out double current,out double prior) {
        current = prior = double.NaN;
        for (int i = start + 1; i < end && i < rows.Count; i++) {
            string text = StripNumbering(rows[i].Text);
            text = Regex.Replace(text, @"^(其中|加|减)[：:]\s*", "");
            if (exclude.Length > 0 && text.Contains(exclude)) continue;
            bool hit = false;
            foreach (string label in labels) if (text.StartsWith(label)) { hit = true; break; }
            if (!hit) continue;
            var numbers = Numbers(text);
            if (numbers.Count < 2) continue;
            current = numbers[0]; prior = numbers[1];
            return true;
        }
        return false;
    }
    sealed class MainEntry {
        internal string Label = "";
        internal List<double> Numbers = new List<double>();
    }
    static List<MainEntry> MainTable(List<PdfRow> rows,DateTime period) {
        var result = new List<MainEntry>();
        int start = -1, end = rows.Count;
        for (int i = 0; i < rows.Count; i++) {
            string text = NoSpace(rows[i].Text);
            if (start < 0 && text.Contains("主要会计数据和财务指标")) start = i;
            else if (start >= 0 && text.Contains("二、股东信息")) { end = i; break; }
        }
        if (start < 0) return result;
        int lastNumberRow = -1;
        for (int i = start + 1; i < end && i < rows.Count; i++) {
            string raw = rows[i].Text.Trim();
            if (raw.Length == 0) continue;
            if (raw.Contains("单位") || raw.Contains("项目") || raw.Contains("增减变") || raw.Contains("年初至") || raw.Contains("报告期")) continue;
            var cleaned = StripNumbering(raw);
            var numbers = Numbers(cleaned);
            if (numbers.Count == 0) {
                if (result.Count > 0 && i - lastNumberRow <= 4 && raw.Length <= 18) result[result.Count - 1].Label += raw;
                continue;
            }
            result.Add(new MainEntry { Label = cleaned, Numbers = numbers });
            lastNumberRow = i;
        }
        return result;
    }
    static bool TryMain(List<MainEntry> entries,string label,string extra,DateTime period,out double current,out double prior) {
        current = prior = double.NaN;
        foreach (var entry in entries) {
            string text = NoSpace(entry.Label);
            if (!text.Contains(label) || !text.Contains(extra)) continue;
            if (entry.Numbers.Count < 3) continue;
            bool quarterTable = period.Month != 12;
            int index = quarterTable && entry.Numbers.Count >= 8 ? 4 : 0;
            if (index >= entry.Numbers.Count) index = 0;
            current = entry.Numbers[index];
            if (index + 1 < entry.Numbers.Count) prior = entry.Numbers[index + 1];
            return true;
        }
        return false;
    }
    static bool TryMainRoe(List<MainEntry> entries,DateTime period,out double current,out double prior) {
        current = prior = double.NaN;
        foreach (var entry in entries) {
            if (!NoSpace(entry.Label).Contains("加权平均净资")) continue;
            if (entry.Numbers.Count < 3) continue;
            int index = 0;
            if (period.Month != 12) {
                if (entry.Numbers.Count >= 8) index = 4;
                else if (entry.Numbers.Count >= 6) index = 3;
            }
            current = entry.Numbers[index];
            if (index + 1 < entry.Numbers.Count) prior = entry.Numbers[index + 1];
            return true;
        }
        return false;
    }
    static List<StatementDetail> DetailRows(List<PdfRow> rows,int start,int end,string section,string stopLabel) {
        var result = new List<StatementDetail>();
        var seen = new Dictionary<string,int>(StringComparer.Ordinal);
        int lastNumberRow = -1;
        for (int i = start + 1; i < end && i < rows.Count; i++) {
            string raw = rows[i].Text.Trim();
            if (raw.Length == 0 || SkipDetail(raw)) continue;
            string cleaned = StripNumbering(raw);
            var numbers = Numbers(cleaned);
            if (numbers.Count < 2) {
                if (result.Count > 0 && i - lastNumberRow <= 2 && cleaned.Length <= 20 && cleaned.Length > 0 && !cleaned.Any(char.IsDigit)
                    && !cleaned.StartsWith("按", StringComparison.Ordinal) && !cleaned.StartsWith("（", StringComparison.Ordinal)
                    && !cleaned.StartsWith("(", StringComparison.Ordinal) && !cleaned.StartsWith("其中", StringComparison.Ordinal)
                    && !cleaned.StartsWith("加", StringComparison.Ordinal) && !cleaned.StartsWith("减", StringComparison.Ordinal)
                    && !cleaned.EndsWith("：", StringComparison.Ordinal) && !cleaned.EndsWith(":", StringComparison.Ordinal))
                    result[result.Count - 1].Label += cleaned.Replace(" ", "");
                continue;
            }
            var match = Regex.Match(cleaned, @"\(?-?\d[\d,]*(?:\.\d+)?\)?%?");
            if (!match.Success || match.Index <= 0) continue;
            string label = CleanDetailLabel(cleaned.Substring(0, match.Index));
            if (label.Length < 2 || label.Any(char.IsDigit) || !label.Any(ch => ch >= 0x4E00 && ch <= 0x9FFF)) continue;
            int count;
            if (seen.TryGetValue(label, out count)) { count++; seen[label] = count; label += "（" + count + "）"; }
            else seen[label] = 1;
            result.Add(new StatementDetail { Section = section, Label = label, Current = numbers[0], Prior = numbers[1] });
            lastNumberRow = i;
            if (stopLabel.Length > 0 && NoSpace(cleaned).Contains(stopLabel)) break;
        }
        return result;
    }
    static bool SkipDetail(string raw) {
        string text = NoSpace(raw);
        if (text.Length == 0) return true;
        if (text.Contains("编制单位") || text.Contains("单位：") || text.Contains("币种") || text.Contains("审计类型") ||
            text.Contains("法定代表人") || text.Contains("主管会计") || text.Contains("会计机构") || text.Contains("合并利润表") ||
            text.Contains("合并资产负债表") || text.Contains("合并现金流量表") || text.Contains("母公司资产负债表") ||
            text.Contains("母公司利润表") || text.Contains("母公司现金流量表") || text == "项目" || text.StartsWith("项目附注") ||
            text.Contains("期末余额") || text.Contains("年初余额") || text.Contains("本期发生额") || text.Contains("上期发生额")) return true;
        if (text.Contains("季度报告") || text.Contains("半年度报告") || text.Contains("年度报告")) return true;
        if (text.StartsWith("项目", StringComparison.Ordinal)) return true;
        if (text.Contains("已重述") || text.Contains("前三季度") || text.Contains("本报告期") || text.Contains("年初至报告期末") ||
            text.Contains("增减") || text.Contains("（%") || text.Contains("(%)")) return true;
        if (Regex.IsMatch(raw, @"^\s*20\d{2}\s*年")) return true;
        return false;
    }
    static string CleanDetailLabel(string text) {
        string label = Regex.Replace(text, @"^(其中|加|减)[：:]\s*", "");
        label = Regex.Replace(label, @"\s+", "").Trim('：', ':', '、', '，', ',', '·');
        return label.Length > 50 ? "" : label;
    }
    static string StripNumbering(string text) {
        string value = text.Trim();
        value = Regex.Replace(value, @"^[（(][一二三四五六七八九十]+[）)]\s*", "");
        value = Regex.Replace(value, @"^[一二三四五六七八九十]+、\s*", "");
        value = Regex.Replace(value, @"^\d+[\.、]\s*", "");
        value = Regex.Replace(value, @"^[（(]\d+[）)]\s*", "");
        return value;
    }
    static List<double> Numbers(string text) {
        var list = new List<double>();
        foreach (Match match in Regex.Matches(text, @"\(?-?\d[\d,]*(?:\.\d+)?\)?%?")) {
            string token = match.Value;
            bool negative = token.StartsWith("(") && token.EndsWith(")");
            token = token.Replace(",", "").Replace("%", "").Replace("(", "").Replace(")", "");
            double value;
            if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) continue;
            list.Add(negative ? -value : value);
        }
        return list;
    }
    static string NoSpace(string text) { return Regex.Replace(text, @"\s+", ""); }
}
}

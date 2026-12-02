using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace PositionLab {
sealed class ScriptProgram {
    internal string Name = "";
    // 成交笔数上限：防止脚本在长区间里无限下单，但绝不能成为"静默截断"的开关。
    // 触顶时回测会在 Truncated 上打标记，界面与报告必须显式告警。
    internal int MaxOrders = 100000;
    internal bool Pooled;
    internal double MaxPosition = 1;
    internal string RebalanceMode = "";
    internal int RebalanceBars;
    internal readonly List<KeyValuePair<string,double>> Targets = new List<KeyValuePair<string,double>>();
    internal readonly List<ParameterSpec> Parameters = new List<ParameterSpec>();
    internal List<Action<ScriptContext,Series,int>> Run = new List<Action<ScriptContext,Series,int>>();
    internal string RebalanceText {
        get {
            if (RebalanceMode.Length == 0) return "";
            string schedule = RebalanceMode == "monthly" ? "每月末" : RebalanceMode == "weekly" ? "每周末" : ("每 " + RebalanceBars + " 根");
            return schedule + "收盘再平衡（" + Targets.Count + " 个目标权重）";
        }
    }
}
sealed class ScriptContext {
    internal readonly Dictionary<string,Func<Series,int,double>> Parameters = new Dictionary<string,Func<Series,int,double>>(StringComparer.OrdinalIgnoreCase);
    internal readonly Dictionary<string,double> Persistent = new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);
    internal readonly Dictionary<string,double> Bar = new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);
    internal readonly List<KeyValuePair<string,double>> Orders = new List<KeyValuePair<string,double>>();
    internal Func<Series,int,double> Cost;
    internal Func<Series,int,double> Peak;
    internal Func<string,Func<Series,int,double>> Resolve {
        get {
            return name => {
                if (Bar.ContainsKey(name)) return (s, i) => Bar[name];
                if (Persistent.ContainsKey(name)) return (s, i) => Persistent[name];
                Func<Series,int,double> parameter;
                return Parameters.TryGetValue(name, out parameter) ? parameter : null;
            };
        }
    }
    internal bool IsDynamic(string name) { return Bar.ContainsKey(name) || Persistent.ContainsKey(name); }
    internal void ResetBar() { Bar.Clear(); }
}
static class Script {
    internal static bool Truthy(double value) { return !double.IsNaN(value) && value > 0.5; }
    internal static ScriptProgram Parse(string source) { return Parse(source, new ScriptContext()); }
    internal static ScriptProgram Parse(string source, ScriptContext context) {
        var program = new ScriptProgram { Name = "脚本策略" };
        var frames = new Stack<Frame>();
        var root = new List<Action<ScriptContext,Series,int>>();
        frames.Push(new Frame { Kind = "root" });
        foreach (string raw in source.Replace("\r\n", "\n").Split('\n')) {
            string line = raw.Trim();
            int hash = line.IndexOf('#');
            if (hash >= 0) line = line.Substring(0, hash).Trim();
            if (line.Length == 0) continue;
            string upper = line.ToUpperInvariant();
            if (upper.StartsWith("NAME=")) { program.Name = line.Substring(5).Trim(); continue; }
            if (upper.StartsWith("PARAM ")) { DefineParameter(context, line.Substring(6).Trim(), program); continue; }
            if (upper.StartsWith("VAR ")) { DefineState(context, line.Substring(4).Trim()); continue; }
            if (upper.StartsWith("INIT")) {
                foreach (string part in line.Substring(4).Trim().Split(new[]{' ','\t'},StringSplitOptions.RemoveEmptyEntries)) {
                    int split = part.IndexOf('=');
                    if (split <= 0) throw new FormatException("INIT 格式为 INIT 键=值，例如 INIT pool=1 rebalance=monthly。");
                    string key = part.Substring(0, split).Trim().ToLowerInvariant();
                    string value = part.Substring(split + 1).Trim();
                    if (key == "pool") program.Pooled = value == "1";
                    else if (key == "maxorders") program.MaxOrders = (int)Data.Number(value, 1, 1000000);
                    else if (key == "maxposition") program.MaxPosition = Math.Max(0.01, Math.Min(1, Data.Number(value, 0.01, 1)));
                    else if (key == "rebalance") ParseRebalance(program, value);
                    else throw new FormatException("未知 INIT 键：" + key + "。可用 pool、maxorders、maxposition、rebalance。");
                }
                continue;
            }
            if (upper.StartsWith("TARGET ")) {
                string rest = line.Substring(7).Trim();
                int split = rest.IndexOf('=');
                if (split <= 0) throw new FormatException("TARGET 格式为 TARGET 代码 = 权重，例如 TARGET 123456 = 0.4。");
                string code = MarketImport.CleanSymbol(rest.Substring(0, split).Trim());
                if (code.Length == 0) throw new FormatException("TARGET 缺少标的代码：" + line);
                double weight;
                string text = rest.Substring(split + 1).Trim();
                if (text.EndsWith("%")) weight = Data.Number(text.Substring(0, text.Length - 1), 0, 100) / 100;
                else weight = Data.Number(text, 0, 1);
                if (program.Targets.Any(t => t.Key == code)) throw new FormatException("TARGET 重复指定：" + code);
                program.Targets.Add(new KeyValuePair<string,double>(code, weight));
                continue;
            }
            if (upper.StartsWith("ON SYMBOL ")) {
                string code = MarketImport.CleanSymbol(line.Substring(10).Trim());
                if (code.Length == 0) throw new FormatException("ON SYMBOL 缺少标的代码：" + line);
                frames.Push(new Frame { Kind = "onsymbol", Symbol = code });
                continue;
            }
            if (upper == "ON BAR" || upper.StartsWith("ON BAR ")) {
                frames.Push(new Frame { Kind = "onbar" });
                continue;
            }
            if (upper.StartsWith("IF ") || upper.StartsWith("IF(")) {
                string condition = line.Substring(2).Trim();
                if (!condition.ToUpperInvariant().EndsWith("THEN")) throw new FormatException("IF 语句须以 THEN 结尾：" + line);
                condition = condition.Substring(0, condition.Length - 4).Trim();
                frames.Push(new Frame { Kind = "if", Condition = Rule.Expression(condition, context.Resolve, context.IsDynamic, context.Cost, context.Peak) });
                continue;
            }
            if (upper == "ELSE") {
                if (frames.Peek().Kind != "if") throw new FormatException("ELSE 没有对应的 IF。");
                frames.Peek().InElse = true;
                continue;
            }
            if (upper.StartsWith("FOR ")) {
                frames.Push(ParseFor(line.Substring(4).Trim(), context));
                continue;
            }
            if (upper == "END") { Close(frames, root); continue; }
            if (upper.StartsWith("LET ")) {
                Assign(line.Substring(4).Trim(), frames.Peek().Target, context, false);
                continue;
            }
            if (upper.StartsWith("SET ")) {
                Assign(line.Substring(4).Trim(), frames.Peek().Target, context, true);
                continue;
            }
            if (upper.StartsWith("BUY ") || upper.StartsWith("SELL ")) {
                string side = upper.StartsWith("BUY ") ? "买入" : "卖出";
                var amount = Rule.Expression(line.Substring(side == "买入" ? 4 : 5).Trim(), context.Resolve, context.IsDynamic, context.Cost, context.Peak);
                var target = frames.Peek().Target;
                target.Add((ctx, s, i) => {
                    double fraction = amount(s, i);
                    if (double.IsNaN(fraction)) return;
                    fraction = Math.Max(0, Math.Min(1, fraction));
                    if (fraction > 0) ctx.Orders.Add(new KeyValuePair<string,double>(side, fraction));
                });
                continue;
            }
            throw new FormatException("无法识别的语句：" + line);
        }
        if (frames.Count != 1) throw new FormatException("有 " + (frames.Count - 1) + " 个语句块没有 END 结束。");
        if (program.Targets.Count > 0) {
            if (!program.Pooled) throw new FormatException("TARGET 目标权重只用于资金池模式，请加 INIT pool=1。");
            if (program.RebalanceMode.Length == 0) throw new FormatException("TARGET 需要配合 INIT rebalance=monthly|weekly|<N 根>。");
            double sum = program.Targets.Sum(t => t.Value);
            if (sum > 1.0000001) throw new FormatException("目标权重合计 " + sum.ToString("0.####", Data.Inv) + " 超过 1，请留出现金或调低权重。");
        } else if (program.RebalanceMode.Length > 0) throw new FormatException("rebalance 需要至少一个 TARGET 目标权重。");
        program.Run = frames.Peek().Body;
        return program;
    }
    static void ParseRebalance(ScriptProgram program,string value) {
        string text = value.Trim().ToLowerInvariant();
        if (text == "monthly") { program.RebalanceMode = "monthly"; program.RebalanceBars = 0; return; }
        if (text == "weekly") { program.RebalanceMode = "weekly"; program.RebalanceBars = 0; return; }
        if (text == "off" || text == "none" || text == "0") { program.RebalanceMode = ""; program.RebalanceBars = 0; return; }
        int bars;
        if (!int.TryParse(text, NumberStyles.Integer, Data.Inv, out bars) || bars < 1 || bars > 2500)
            throw new FormatException("rebalance 须为 monthly、weekly 或 1–2500 的整数根数：" + value);
        program.RebalanceMode = "bars";
        program.RebalanceBars = bars;
    }
    sealed class Frame {
        internal string Kind = "";
        internal string Symbol = "";
        internal Func<Series,int,double> Condition;
        internal string Variable = "";
        internal Func<Series,int,double> From, To, Step;
        internal readonly List<Action<ScriptContext,Series,int>> Body = new List<Action<ScriptContext,Series,int>>();
        internal readonly List<Action<ScriptContext,Series,int>> Else = new List<Action<ScriptContext,Series,int>>();
        internal bool InElse;
        internal List<Action<ScriptContext,Series,int>> Target { get { return InElse ? Else : Body; } }
    }
    static void Close(Stack<Frame> frames, List<Action<ScriptContext,Series,int>> root) {
        if (frames.Count <= 1) throw new FormatException("END 过多。");
        var frame = frames.Pop();
        var parent = frames.Peek().Target;
        if (frame.Kind == "onsymbol") {
            string code = frame.Symbol;
            foreach (var statement in frame.Body)
                parent.Add((ctx, s, i) => { if (string.Equals(s.Symbol, code, StringComparison.OrdinalIgnoreCase)) statement(ctx, s, i); });
            return;
        }
        if (frame.Kind == "onbar") {
            foreach (var statement in frame.Body) parent.Add(statement);
            return;
        }
        if (frame.Kind == "if") {
            var condition = frame.Condition; var body = frame.Body; var other = frame.Else;
            parent.Add((ctx, s, i) => {
                var branch = Truthy(condition(s, i)) ? body : other;
                foreach (var statement in branch) statement(ctx, s, i);
            });
            return;
        }
        if (frame.Kind == "for") {
            var variable = frame.Variable; var from = frame.From; var to = frame.To; var step = frame.Step; var body = frame.Body;
            parent.Add((ctx, s, i) => {
                double a = Math.Round(from(s, i)), b = Math.Round(to(s, i)), d = step == null ? 1 : Math.Round(step(s, i));
                if (double.IsNaN(a) || double.IsNaN(b) || double.IsNaN(d) || d == 0) return;
                int iterations = 0;
                for (double k = a; d > 0 ? k <= b : k >= b; k += d) {
                    if (++iterations > 200) throw new FormatException("FOR 循环超过 200 次，请检查边界。");
                    ctx.Bar[variable] = k;
                    foreach (var statement in body) statement(ctx, s, i);
                }
                ctx.Bar.Remove(variable);
            });
        }
    }
    static Frame ParseFor(string text, ScriptContext context) {
        var match = System.Text.RegularExpressions.Regex.Match(text, @"^([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.+?)\s+TO\s+(.+?)(?:\s+STEP\s+(.+))?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!match.Success) throw new FormatException("FOR 语句格式为 FOR i = 起始 TO 结束 [STEP 步长]。" + text);
        var frame = new Frame { Kind = "for", Variable = match.Groups[1].Value };
        frame.From = Rule.Expression(match.Groups[2].Value, context.Resolve, context.IsDynamic, context.Cost, context.Peak);
        frame.To = Rule.Expression(match.Groups[3].Value, context.Resolve, context.IsDynamic, context.Cost, context.Peak);
        if (match.Groups[4].Success) frame.Step = Rule.Expression(match.Groups[4].Value, context.Resolve, context.IsDynamic, context.Cost, context.Peak);
        return frame;
    }
    static void Assign(string text, List<Action<ScriptContext,Series,int>> target, ScriptContext context, bool persistent) {
        int split = text.IndexOf('=');
        if (split <= 0) throw new FormatException("赋值语句格式为 LET/SET 名称 = 表达式：" + text);
        string name = text.Substring(0, split).Trim();
        string expression = text.Substring(split + 1).Trim();
        var value = Rule.Expression(expression, context.Resolve, context.IsDynamic, context.Cost, context.Peak);
        if (persistent) {
            if (!context.Persistent.ContainsKey(name)) context.Persistent[name] = 0;
            target.Add((ctx, s, i) => { ctx.Persistent[name] = value(s, i); });
        } else {
            if (!context.Bar.ContainsKey(name)) context.Bar[name] = 0;
            target.Add((ctx, s, i) => { ctx.Bar[name] = value(s, i); });
        }
    }
    static void DefineParameter(ScriptContext context, string text, ScriptProgram program) {
        var spec = ParameterSpec.Parse(text);
        if (program.Parameters.Any(p => string.Equals(p.Name, spec.Name, StringComparison.OrdinalIgnoreCase))) throw new FormatException("PARAM 重复：" + spec.Name);
        program.Parameters.Add(spec);
        context.Parameters[spec.Name] = (s, i) => spec.Value;
    }
    static void DefineState(ScriptContext context, string text) {
        int split = text.IndexOf('=');
        if (split <= 0) throw new FormatException("VAR 格式为 VAR 名称=初始值。");
        string name = text.Substring(0, split).Trim();
        double value = Data.Number(text.Substring(split + 1).Trim(), -1e12, 1e12);
        context.Persistent[name] = value;
    }
}
sealed class ScriptPortfolio {
    static DateTime WeekStart(DateTime day) {
        int offset = ((int)day.DayOfWeek + 6) % 7;
        return day.AddDays(-offset);
    }
    static DateTime SignalDate(Bar[] bars,int index) {
        return index > 0 ? bars[index - 1].Date : bars[index].Date;
    }
    internal static PortfolioBacktest Run(Dictionary<string,Series> market, string[] symbols, DateTime from, DateTime to, double initial, double fee, double slip, string source, bool pooled) {
        if (pooled) return Pooled(market, symbols, from, to, initial, fee, slip, source);
        double slice = initial / symbols.Length;
        var runs = new List<KeyValuePair<string,Backtest>>();
        foreach (string symbol in symbols) {
            var run = ScriptBacktest.Run(market[symbol], from, to, slice, fee, slip, source);
            runs.Add(new KeyValuePair<string,Backtest>(symbol, run));
        }
        return Combine(runs, initial);
    }
    internal static PortfolioBacktest Combine(List<KeyValuePair<string,Backtest>> runs, double initial) {
        var result = new PortfolioBacktest { Initial = initial, Requested = runs.Count, Used = runs.Count };
        double slice = initial / runs.Count;
        foreach (var pair in runs) {
            var run = pair.Value;
            result.Symbols.Add(new SymbolResult { Symbol = pair.Key, Initial = slice, Final = run.Equity[run.Equity.Length - 1],
                Total = run.Total, Annual = run.Annual, MaxDrawdown = run.MaxDrawdown, Sharpe = run.Sharpe, Fills = run.Fills.Count,
                Exposure = (double)run.Exposure / run.Dates.Length, WinRate = PortfolioBacktest.WinRateOf(run.Fills) });
            result.Trades.AddRange(run.Fills);
        }
        var days = runs.SelectMany(r => r.Value.Dates).Distinct().OrderBy(d => d).ToArray();
        result.Dates = days;
        result.Equity = new double[days.Length];
        result.Benchmark = new double[days.Length];
        var cursors = new int[runs.Count];
        var equity = new double[runs.Count];
        var benchmark = new double[runs.Count];
        for (int k = 0; k < runs.Count; k++) { equity[k] = slice; benchmark[k] = slice; }
        for (int d = 0; d < days.Length; d++) {
            double sum = 0, bench = 0;
            for (int k = 0; k < runs.Count; k++) {
                var run = runs[k].Value;
                while (cursors[k] < run.Dates.Length && run.Dates[cursors[k]] == days[d]) { equity[k] = run.Equity[cursors[k]]; benchmark[k] = run.Benchmark[cursors[k]]; cursors[k]++; }
                sum += equity[k]; bench += benchmark[k];
            }
            result.Equity[d] = sum; result.Benchmark[d] = bench;
        }
        result.Fills = result.Trades.Count;
        result.Truncated = runs.Any(r => r.Value.Truncated);
        result.Total = result.Equity[days.Length - 1] / initial - 1;
        result.Annual = Math.Pow(result.Equity[days.Length - 1] / initial, 252.0 / Math.Max(1, days.Length - 1)) - 1;
        result.MaxDrawdown = Stats.Drawdown(new[] { initial }.Concat(result.Equity));
        result.WinRate = PortfolioBacktest.WinRateOf(result.Trades);
        result.Trades.Sort((a, b) => a.Date != b.Date ? a.Date.CompareTo(b.Date) : string.CompareOrdinal(a.Symbol, b.Symbol));
        if (days.Length > 1) {
            var returns = new double[days.Length - 1];
            for (int i = 1; i < days.Length; i++) returns[i - 1] = result.Equity[i] / result.Equity[i - 1] - 1;
            double deviation = Stats.Std(returns);
            result.Sharpe = deviation > 0 ? Math.Sqrt(252) * returns.Average() / deviation : double.NaN;
        }
        // 组合持仓占比取各资金槽"有仓天数占比"的均值（等分资金，权重相同）；
        // 旧版这里算的是"有多少天有行情"，行情连续时恒为 100%，等于没算。
        result.Exposure = runs.Count == 0 ? 0 : runs.Average(r => r.Value.Dates.Length == 0 ? 0 : (double)r.Value.Exposure / r.Value.Dates.Length);
        return result;
    }
    internal static PortfolioBacktest Pooled(Dictionary<string,Series> market, string[] symbols, DateTime from, DateTime to, double initial, double fee, double slip, string source) {
        var result = new PortfolioBacktest { Initial = initial, Requested = symbols.Length, Used = symbols.Length };
        var units = symbols.ToDictionary(s => s, s => 0.0);
        var basis = symbols.ToDictionary(s => s, s => 0.0);
        var peak = symbols.ToDictionary(s => s, s => double.NaN);
        var lastPeak = symbols.ToDictionary(s => s, s => double.NaN);
        var bars = symbols.ToDictionary(s => s, s => market[s].Bars);
        var costHistory = symbols.ToDictionary(s => s, s => new double[bars[s].Length]);
        var peakHistory = symbols.ToDictionary(s => s, s => new double[bars[s].Length]);
        foreach (string symbol in symbols) for (int k = 0; k < bars[symbol].Length; k++) { costHistory[symbol][k] = double.NaN; peakHistory[symbol][k] = double.NaN; }
        var contexts = symbols.ToDictionary(s => s, s => new ScriptContext {
            Cost = (series, i) => i >= 0 && i < costHistory[s].Length ? costHistory[s][i] : double.NaN,
            Peak = (series, i) => i >= 0 && i < peakHistory[s].Length ? peakHistory[s][i] : double.NaN
        });
        var programs = symbols.ToDictionary(s => s, s => Script.Parse(source, contexts[s]));
        var indices = new Dictionary<string,int>();
        var lastClose = new Dictionary<string,double>();
        var lastHigh = new Dictionary<string,double>();
        var pending = new Dictionary<string,List<KeyValuePair<string,double>>>();
        foreach (string symbol in symbols) {
            int start = Array.FindIndex(bars[symbol], b => b.Date >= from);
            indices[symbol] = start < 0 ? -1 : start;
            units[symbol] = 0; basis[symbol] = 0; pending[symbol] = new List<KeyValuePair<string,double>>();
            if (start >= 0) { lastClose[symbol] = bars[symbol][start].Close; lastHigh[symbol] = bars[symbol][start].High; }
        }
        var days = symbols.SelectMany(s => bars[s].Where(b => b.Date >= from && b.Date <= to).Select(b => b.Date)).Distinct().OrderBy(d => d).ToArray();
        if (days.Length < 2) throw new FormatException("区间至少需要两个交易日。");
        double cash = initial;
        int capacity = programs[symbols[0]].MaxOrders;
        int orders = 0; bool truncated = false; int exposedDays = 0;
        var heldDays = symbols.ToDictionary(s => s, s => 0);
        var firstClose = symbols.ToDictionary(s => s, s => lastClose[s]);
        var program = programs[symbols[0]];
        var targets = new List<KeyValuePair<string,double>>();
        var rebalanceTargets = new Dictionary<string,double>();
        var rebalanceDays = new HashSet<int>();
        if (program.RebalanceMode.Length > 0) {
            foreach (var target in program.Targets) {
                string match = symbols.FirstOrDefault(x => string.Equals(x, target.Key, StringComparison.OrdinalIgnoreCase));
                if (match == null) throw new FormatException("TARGET 指定的标的「" + target.Key + "」不在本次回测范围内。");
                targets.Add(new KeyValuePair<string,double>(match, target.Value));
            }
            for (int d = 0; d < days.Length - 1; d++) {
                bool hit;
                if (program.RebalanceMode == "bars") hit = program.RebalanceBars > 0 && (d + 1) % program.RebalanceBars == 0;
                else if (program.RebalanceMode == "weekly") hit = WeekStart(days[d]) != WeekStart(days[d + 1]);
                else hit = days[d].Year != days[d + 1].Year || days[d].Month != days[d + 1].Month;
                if (hit) rebalanceDays.Add(d);
            }
        }
        for (int d = 0; d < days.Length; d++) {
            DateTime day = days[d];
            foreach (string symbol in symbols) {
                int index = indices[symbol];
                if (index < 0 || index >= bars[symbol].Length || bars[symbol][index].Date != day) continue;
                Bar bar = bars[symbol][index];
                foreach (var order in pending[symbol]) {
                    if (orders >= capacity) { truncated = true; break; }
                    orders++;
                    double price = order.Key == "买入" ? bar.Open * (1 + slip) : bar.Open * (1 - slip);
                    if (order.Key == "买入") {
                        double amount = cash * order.Value;
                        double cap = initial * programs[symbol].MaxPosition - units[symbol] * price;
                        if (cap <= 0) continue;
                        amount = Math.Min(amount, cap * (1 - fee));
                        double quantity = Math.Floor(amount / (price * (1 + fee)));
                        if (quantity <= 0) continue;
                        double charge = price * quantity * fee, total = price * quantity + charge;
                        if (total > cash) continue;
                        cash -= total; units[symbol] += quantity; basis[symbol] += total;
                        result.Trades.Add(new Fill { Symbol = symbol, Date = bar.Date, Signal = bars[symbol][index - 1].Date, Side = "买入", Price = price, Quantity = quantity, Fee = charge, Pnl = double.NaN });
                    } else {
                        double quantity = Math.Floor(units[symbol] * order.Value);
                        if (quantity <= 0) continue;
                        double charge = price * quantity * fee, net = price * quantity - charge;
                        double share = basis[symbol] * (quantity / units[symbol]);
                        cash += net; units[symbol] -= quantity; basis[symbol] -= share;
                        result.Trades.Add(new Fill { Symbol = symbol, Date = bar.Date, Signal = bars[symbol][index - 1].Date, Side = "卖出", Price = price, Quantity = quantity, Fee = charge, Pnl = net - share });
                        if (units[symbol] <= 1e-9) { lastPeak[symbol] = peak[symbol]; units[symbol] = 0; basis[symbol] = 0; peak[symbol] = double.NaN; }
                    }
                }
                pending[symbol].Clear();
                lastClose[symbol] = bar.Close;
                lastHigh[symbol] = bar.High;
            }
            if (rebalanceTargets.Count > 0) {
                var due = new List<string>();
                foreach (var pair in rebalanceTargets) {
                    int index = indices[pair.Key];
                    var series = bars[pair.Key];
                    if (index >= 0 && index < series.Length && series[index].Date == day) due.Add(pair.Key);
                }
                due.Sort(StringComparer.OrdinalIgnoreCase);
                int guard = due.Count * 2 + 4, used = 0;
                foreach (string symbol in due) {
                    Bar bar = bars[symbol][indices[symbol]];
                    double target = rebalanceTargets[symbol];
                    double price = bar.Open * (1 - slip);
                    double keep = Math.Floor(Math.Max(0, target) / bar.Open + 1e-9);
                    double quantity = Math.Floor(units[symbol] - Math.Min(units[symbol], keep));
                    if (quantity <= 0) continue;
                    double charge = price * quantity * fee, net = price * quantity - charge;
                    double share = units[symbol] > 0 ? basis[symbol] * (quantity / units[symbol]) : 0;
                    cash += net; units[symbol] -= quantity; basis[symbol] -= share;
                    result.Trades.Add(new Fill { Symbol = symbol, Date = bar.Date, Signal = SignalDate(bars[symbol], indices[symbol]), Side = "卖出",
                        Price = price, Quantity = quantity, Fee = charge, Pnl = net - share, Tag = "rebalance" });
                    if (units[symbol] <= 1e-9) { lastPeak[symbol] = peak[symbol]; units[symbol] = 0; basis[symbol] = 0; peak[symbol] = double.NaN; }
                    if (++used >= guard) break;
                }
                foreach (string symbol in due) {
                    Bar bar = bars[symbol][indices[symbol]];
                    double target = rebalanceTargets[symbol];
                    double price = bar.Open * (1 + slip);
                    double budget = target - units[symbol] * bar.Open;
                    if (budget <= 0) continue;
                    double quantity = Math.Floor(budget / (price * (1 + fee)));
                    if (quantity <= 0) continue;
                    double room = initial * programs[symbol].MaxPosition - units[symbol] * price;
                    if (room <= 0) continue;
                    quantity = Math.Min(quantity, Math.Floor(room / price));
                    quantity = Math.Min(quantity, Math.Floor(cash / (price * (1 + fee))));
                    if (quantity <= 0) continue;
                    double charge = price * quantity * fee, total = price * quantity + charge;
                    if (total > cash) continue;
                    cash -= total; units[symbol] += quantity; basis[symbol] += total;
                    result.Trades.Add(new Fill { Symbol = symbol, Date = bar.Date, Signal = SignalDate(bars[symbol], indices[symbol]), Side = "买入",
                        Price = price, Quantity = quantity, Fee = charge, Pnl = double.NaN, Tag = "rebalance" });
                    if (++used >= guard) break;
                }
                rebalanceTargets.Clear();
            }
            foreach (string symbol in symbols) {
                if (units[symbol] > 0) {
                    double high;
                    peak[symbol] = double.IsNaN(peak[symbol])
                        ? (lastHigh.TryGetValue(symbol, out high) ? high : double.NaN)
                        : (lastHigh.TryGetValue(symbol, out high) ? Math.Max(peak[symbol], high) : peak[symbol]);
                } else if (!double.IsNaN(peak[symbol])) { lastPeak[symbol] = peak[symbol]; peak[symbol] = double.NaN; }
            }
            foreach (string symbol in symbols) {
                int index = indices[symbol];
                if (index >= 0 && index < bars[symbol].Length && bars[symbol][index].Date == day) {
                    costHistory[symbol][index] = units[symbol] > 0 ? basis[symbol] / units[symbol] : double.NaN;
                    peakHistory[symbol][index] = units[symbol] > 0 ? peak[symbol] : lastPeak[symbol];
                }
            }
            double equity = cash;
            double benchmark = 0;
            foreach (string symbol in symbols) {
                equity += units[symbol] * lastClose[symbol];
                benchmark += (initial / symbols.Length) * lastClose[symbol] / firstClose[symbol];
            }
            result.Equity = result.Equity.Concat(new[] { equity }).ToArray();
            result.Benchmark = result.Benchmark.Concat(new[] { benchmark }).ToArray();
            result.Dates = result.Dates.Concat(new[] { day }).ToArray();
            bool anyHeld = false;
            foreach (string symbol in symbols) if (units[symbol] > 1e-9) { anyHeld = true; heldDays[symbol]++; }
            if (anyHeld) exposedDays++;
            if (d == days.Length - 1) break;
            foreach (string symbol in symbols) {
                int index = indices[symbol];
                if (index < 0 || index >= bars[symbol].Length - 1 || bars[symbol][index].Date != day) continue;
                var context = contexts[symbol];
                context.ResetBar();
                foreach (var statement in programs[symbol].Run) statement(context, market[symbol], index);
                pending[symbol].AddRange(context.Orders);
                context.Orders.Clear();
                indices[symbol] = index + 1;
            }
            if (rebalanceDays.Contains(d)) {
                double total = cash;
                foreach (string symbol in symbols) total += units[symbol] * lastClose[symbol];
                if (total > 0) {
                    foreach (var target in targets) rebalanceTargets[target.Key] = total * target.Value;
                    result.Rebalances++;
                }
            }
        }
        foreach (string symbol in symbols) {
            result.Symbols.Add(new SymbolResult { Symbol = symbol, Initial = initial / symbols.Length, Final = units[symbol] * lastClose[symbol],
                Total = 0, Annual = double.NaN, MaxDrawdown = double.NaN, Sharpe = double.NaN, Fills = result.Trades.Count(f => f.Symbol == symbol),
                Exposure = days.Length > 0 ? (double)heldDays[symbol] / days.Length : 0, WinRate = PortfolioBacktest.WinRateOf(result.Trades.Where(f => f.Symbol == symbol).ToList()), Message = null });
        }
        result.Trades.Sort((a, b) => a.Date != b.Date ? a.Date.CompareTo(b.Date) : string.CompareOrdinal(a.Symbol, b.Symbol));
        result.Fills = result.Trades.Count;
        result.Total = result.Equity[result.Equity.Length - 1] / initial - 1;
        result.Annual = Math.Pow(result.Equity[result.Equity.Length - 1] / initial, 252.0 / Math.Max(1, result.Equity.Length - 1)) - 1;
        result.MaxDrawdown = Stats.Drawdown(new[] { initial }.Concat(result.Equity));
        result.WinRate = PortfolioBacktest.WinRateOf(result.Trades);
        var returns = new double[result.Equity.Length - 1];
        for (int i = 1; i < result.Equity.Length; i++) returns[i - 1] = result.Equity[i] / result.Equity[i - 1] - 1;
        double sd = Stats.Std(returns);
        result.Sharpe = sd > 0 ? Math.Sqrt(252) * returns.Average() / sd : double.NaN;
        result.Exposure = days.Length > 0 ? (double)exposedDays / days.Length : 0;
        result.Truncated = truncated;
        return result;
    }
}
sealed class ScriptBacktest {
    internal static Backtest Run(Series series, DateTime from, DateTime to, double initial, double fee, double slip, string source) {
        int start = Array.FindIndex(series.Bars, b => b.Date >= from);
        int end = Array.FindLastIndex(series.Bars, b => b.Date <= to);
        if (start < 0 || end - start < 1) throw new FormatException("区间至少需要两个交易日。");
        var costHistory = new double[series.Bars.Length];
        var peakHistory = new double[series.Bars.Length];
        for (int k = 0; k < series.Bars.Length; k++) { costHistory[k] = double.NaN; peakHistory[k] = double.NaN; }
        var context = new ScriptContext {
            Cost = (s, i) => i >= 0 && i < costHistory.Length ? costHistory[i] : double.NaN,
            Peak = (s, i) => i >= 0 && i < peakHistory.Length ? peakHistory[i] : double.NaN
        };
        var program = Script.Parse(source, context);
        var result = new Backtest { Initial = initial, Dates = new DateTime[end - start + 1], Equity = new double[end - start + 1],
            Benchmark = new double[end - start + 1], Invested = new double[end - start + 1] };
        double cash = initial, units = 0, basis = 0, peak = double.NaN, lastPeak = double.NaN;
        var pending = new List<KeyValuePair<string,double>>();
        int orders = 0; bool truncated = false;
        for (int i = start; i <= end; i++) {
            Bar bar = series.Bars[i]; int j = i - start;
            foreach (var order in pending) {
                if (orders >= program.MaxOrders) { truncated = true; break; }
                orders++;
                double price = order.Key == "买入" ? bar.Open * (1 + slip) : bar.Open * (1 - slip);
                if (order.Key == "买入") {
                    double amount = cash * order.Value;
                    double quantity = Math.Floor(amount / (price * (1 + fee)));
                    if (quantity <= 0) continue;
                    double charge = price * quantity * fee;
                    double total = price * quantity + charge;
                    if (total > cash) continue;
                    cash -= total; units += quantity; basis += total;
                    result.Fills.Add(new Fill { Symbol = series.Symbol, Date = bar.Date, Signal = series.Bars[i - 1].Date, Side = "买入",
                        Price = price, Quantity = quantity, Fee = charge, Pnl = double.NaN });
                } else {
                    double quantity = Math.Floor(units * order.Value);
                    if (quantity <= 0) quantity = order.Value >= 1 ? units : 0;
                    if (quantity <= 0) continue;
                    double charge = price * quantity * fee;
                    double net = price * quantity - charge;
                    double share = basis * (quantity / units);
                    cash += net; units -= quantity; basis -= share;
                    result.Fills.Add(new Fill { Symbol = series.Symbol, Date = bar.Date, Signal = series.Bars[i - 1].Date, Side = "卖出",
                        Price = price, Quantity = quantity, Fee = charge, Pnl = net - share });
                    if (units <= 1e-9) { units = 0; basis = 0; }
                }
            }
            pending.Clear();
            result.Dates[j] = bar.Date;
            result.Equity[j] = cash + units * bar.Close;
            result.Invested[j] = units * bar.Close;
            result.Benchmark[j] = initial * bar.Close / series.Bars[start].Close;
            if (units > 0) result.Exposure++;
            if (units > 0) peak = double.IsNaN(peak) ? bar.High : Math.Max(peak, bar.High);
            else if (!double.IsNaN(peak)) { lastPeak = peak; peak = double.NaN; }
            costHistory[i] = units > 0 ? basis / units : double.NaN;
            peakHistory[i] = units > 0 ? peak : lastPeak;
            if (i == end) break;
            context.ResetBar();
            foreach (var statement in program.Run) statement(context, series, i);
            pending.AddRange(context.Orders);
            context.Orders.Clear();
        }
        result.Truncated = truncated;
        return result;
    }
}
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace PositionLab {
sealed class SweepRow {
    internal Dictionary<string,double> Values = new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);
    internal double Total, Annual, Drawdown, Sharpe, WinRate;
    internal int Fills;
}
sealed class ParameterStat {
    internal string Name = "";
    internal double Correlation = double.NaN;
    internal double MeanRange = double.NaN;
    internal double NeighborMove = double.NaN;
    internal double BestValue = double.NaN;
}
sealed class SweepResult {
    internal string Kind = "", StrategyName = "", Objective = "";
    internal List<ParameterSpec> Specs = new List<ParameterSpec>();
    internal List<SweepRow> Rows = new List<SweepRow>();
    internal List<ParameterStat> Stats = new List<ParameterStat>();
    internal SweepRow Best;
    internal double Mean, Std, Min, Max, PositiveRatio;
    internal string Summary {
        get {
            if (Best == null) return "没有结果";
            return Rows.Count + " 组 · 最优 " + Objective + " " + Format(ValueOf(Best)) +
                " · " + string.Join("，", Specs.Select(s => s.Name + "=" + Format(Best.Values[s.Name])).ToArray());
        }
    }
    internal double ValueOf(SweepRow row) {
        if (Objective == "最大回撤") return row.Drawdown;
        if (Objective == "年化收益") return row.Annual;
        if (Objective == "夏普") return row.Sharpe;
        return row.Total;
    }
    internal double ScoreOf(SweepRow row) {
        return Objective == "最大回撤" ? -row.Drawdown : ValueOf(row);
    }
    internal static string Format(double value) {
        if (double.IsNaN(value) || double.IsInfinity(value)) return "—";
        return value.ToString("0.####", CultureInfo.InvariantCulture);
    }
}
static class Sweep {
    const int MaxCombinations = 2000;
    internal static SweepResult RunRule(Dictionary<string,Series> market,string[] symbols,DateTime from,DateTime to,double initial,double fee,double slip,Rule rule,List<ParameterSpec> specs,string objective) {
        var result=Prepare(rule.Name,"规则",specs,objective);
        foreach(var values in Grid(specs)) {
            var variant=new Rule{Name=rule.Name,Buy=rule.Buy,Sell=rule.Sell};
            foreach(var spec in specs) variant.Parameters.Add(new ParameterSpec{Name=spec.Name,Value=values[spec.Name],Min=spec.Value,Max=spec.Value,Step=1});
            var run=PortfolioBacktest.Run(market,symbols,from,to,initial,fee,slip,variant);
            result.Rows.Add(Row(values,run));
        }
        Finish(result);
        return result;
    }
    internal static SweepResult RunScript(Dictionary<string,Series> market,string[] symbols,DateTime from,DateTime to,double initial,double fee,double slip,string source,bool pooled,List<ParameterSpec> specs,string objective) {
        var program=Script.Parse(source);
        var result=Prepare(program.Name,"脚本",specs,objective);
        foreach(var values in Grid(specs)) {
            string variant=Substitute(source,values);
            var run=ScriptPortfolio.Run(market,symbols,from,to,initial,fee,slip,variant,pooled);
            result.Rows.Add(Row(values,run));
        }
        Finish(result);
        return result;
    }
    static SweepResult Prepare(string name,string kind,List<ParameterSpec> specs,string objective) {
        if(specs==null||specs.Count==0) throw new FormatException("策略没有可扫描的 PARAM 参数。");
        if(specs.Count>8) throw new FormatException("一次最多扫描 8 个参数。");
        long total=1;
        foreach(var spec in specs) {
            if(spec.Step<=0) throw new FormatException("参数 "+spec.Name+" 的步长必须大于 0。");
            if(spec.Min>spec.Max) throw new FormatException("参数 "+spec.Name+" 的最小值不能大于最大值。");
            total*=spec.Count;
            if(total>MaxCombinations) throw new FormatException("参数组合超过 "+MaxCombinations+" 组，请缩小范围或增大步长。");
        }
        return new SweepResult{Kind=kind,StrategyName=name,Objective=objective,Specs=specs.Select(s=>s.Clone()).ToList()};
    }
    static IEnumerable<Dictionary<string,double>> Grid(List<ParameterSpec> specs) {
        var current=new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);
        foreach(var values in Walk(specs,0,current)) yield return values;
    }
    static IEnumerable<Dictionary<string,double>> Walk(List<ParameterSpec> specs,int index,Dictionary<string,double> current) {
        if(index>=specs.Count) { yield return new Dictionary<string,double>(current,StringComparer.OrdinalIgnoreCase); yield break; }
        foreach(double value in specs[index].Values()) {
            current[specs[index].Name]=value;
            foreach(var row in Walk(specs,index+1,current)) yield return row;
        }
        current.Remove(specs[index].Name);
    }
    static SweepRow Row(Dictionary<string,double> values,PortfolioBacktest run) {
        return new SweepRow {
            Values=new Dictionary<string,double>(values,StringComparer.OrdinalIgnoreCase),
            Total=run.Total, Annual=run.Annual, Drawdown=run.MaxDrawdown, Sharpe=run.Sharpe, WinRate=run.WinRate, Fills=run.Fills
        };
    }
    static void Finish(SweepResult result) {
        if(result.Rows.Count==0) throw new FormatException("参数组合为空。");
        result.Best=result.Rows.OrderByDescending(result.ScoreOf).First();
        var values=result.Rows.Select(result.ValueOf).Where(x=>!double.IsNaN(x)).ToArray();
        result.Mean=values.Length>0?values.Average():double.NaN;
        result.Std=values.Length>1?Stats.Std(values):double.NaN;
        result.Min=values.Length>0?values.Min():double.NaN;
        result.Max=values.Length>0?values.Max():double.NaN;
        result.PositiveRatio=values.Length>0?(double)values.Count(x=>x>0)/values.Length:double.NaN;
        foreach(var spec in result.Specs) {
            var groups=result.Rows.GroupBy(r=>r.Values[spec.Name]).OrderBy(g=>g.Key).ToArray();
            var xs=result.Rows.Select(r=>r.Values[spec.Name]).ToArray();
            var ys=result.Rows.Select(result.ScoreOf).ToArray();
            var means=groups.Select(g=>g.Average(r=>result.ScoreOf(r))).ToArray();
            double neighbor=double.NaN;
            if(means.Length>1) { double sum=0; for(int i=1;i<means.Length;i++) sum+=Math.Abs(means[i]-means[i-1]); neighbor=sum/(means.Length-1); }
            result.Stats.Add(new ParameterStat {
                Name=spec.Name, Correlation=Stats.Corr(xs,ys), MeanRange=means.Length>1?means.Max()-means.Min():0.0,
                NeighborMove=neighbor, BestValue=result.Best.Values[spec.Name]
            });
        }
        result.Stats=result.Stats.OrderByDescending(s=>double.IsNaN(s.Correlation)?-1:Math.Abs(s.Correlation)).ToList();
    }
    internal static string Substitute(string source,Dictionary<string,double> values) {
        foreach(var pair in values) {
            string pattern=@"(?im)^(\s*PARAM\s+"+Regex.Escape(pair.Key)+@"\s*=\s*)[^\s]+";
            source=new Regex(pattern).Replace(source,m=>m.Groups[1].Value+pair.Value.ToString("R",CultureInfo.InvariantCulture),1);
        }
        return source;
    }
}
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace PositionLab {
sealed class CorrelationPair {
    internal string A = "", B = "";
    internal int Samples;
    internal double Correlation = double.NaN;
    internal double SameDirection = double.NaN;
    internal double UpGivenUp = double.NaN;
    internal double DownGivenDown = double.NaN;
    internal double Beta = double.NaN;
    internal double R2 = double.NaN;
    internal int LeadLag;
    internal double LeadLagCorr = double.NaN;
}

sealed class CorrelationStudy {
    internal string Reference = "";
    internal string[] Symbols = new string[0];
    internal CorrelationPair[,] Pairs;
    internal CorrelationPair Pair(string a,string b) {
        int x = Array.FindIndex(Symbols, s => string.Equals(s, a, StringComparison.OrdinalIgnoreCase));
        int y = Array.FindIndex(Symbols, s => string.Equals(s, b, StringComparison.OrdinalIgnoreCase));
        if (x < 0 || y < 0) return null;
        return Pairs[x, y];
    }
    internal static CorrelationStudy Run(Dictionary<string,Series> market,string[] symbols,DateTime from,DateTime to,string reference) {
        var selected = symbols.Where(s => market.ContainsKey(s)).Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToArray();
        if (selected.Length == 0) throw new FormatException("没有可用于相关性分析的标的。");
        if (!selected.Contains(reference, StringComparer.OrdinalIgnoreCase)) reference = selected[0];
        var closes = new Dictionary<string, Dictionary<DateTime,double>>(StringComparer.OrdinalIgnoreCase);
        foreach (string symbol in selected) {
            var map = new Dictionary<DateTime,double>();
            foreach (var bar in market[symbol].Bars) if (bar.Date >= from && bar.Date <= to && bar.Close > 0) map[bar.Date] = bar.Close;
            closes[symbol] = map;
        }
        var study = new CorrelationStudy { Reference = reference, Symbols = selected, Pairs = new CorrelationPair[selected.Length, selected.Length] };
        for (int i = 0; i < selected.Length; i++) {
            for (int j = i; j < selected.Length; j++) {
                var pair = i == j ? Diagonal(selected[i]) : Calculate(closes[selected[i]], closes[selected[j]], selected[i], selected[j]);
                study.Pairs[i, j] = pair;
                study.Pairs[j, i] = i == j ? pair : Mirror(pair);
            }
        }
        return study;
    }
    static CorrelationPair Diagonal(string symbol) {
        return new CorrelationPair { A = symbol, B = symbol, Samples = 0, Correlation = 1, SameDirection = 1, UpGivenUp = 1, DownGivenDown = 1, Beta = 1, R2 = 1, LeadLag = 0, LeadLagCorr = 1 };
    }
    static CorrelationPair Mirror(CorrelationPair pair) {
        return new CorrelationPair {
            A = pair.B, B = pair.A, Samples = pair.Samples, Correlation = pair.Correlation, SameDirection = pair.SameDirection,
            UpGivenUp = pair.UpGivenUp, DownGivenDown = pair.DownGivenDown, Beta = double.NaN, R2 = pair.R2,
            LeadLag = -pair.LeadLag, LeadLagCorr = pair.LeadLagCorr
        };
    }
    static CorrelationPair Calculate(Dictionary<DateTime,double> a,Dictionary<DateTime,double> b,string nameA,string nameB) {
        var dates = a.Keys.Where(b.ContainsKey).OrderBy(d => d).ToArray();
        var pair = new CorrelationPair { A = nameA, B = nameB };
        if (dates.Length < 3) return pair;
        var ra = new double[dates.Length - 1];
        var rb = new double[dates.Length - 1];
        for (int i = 1; i < dates.Length; i++) {
            ra[i - 1] = a[dates[i]] / a[dates[i - 1]] - 1;
            rb[i - 1] = b[dates[i]] / b[dates[i - 1]] - 1;
        }
        pair.Samples = ra.Length;
        pair.Correlation = Stats.Corr(ra, rb);
        pair.R2 = double.IsNaN(pair.Correlation) ? double.NaN : pair.Correlation * pair.Correlation;
        int same = 0, compared = 0, up = 0, upUp = 0, down = 0, downDown = 0;
        for (int i = 0; i < ra.Length; i++) {
            if (ra[i] != 0 && rb[i] != 0) { compared++; if ((ra[i] > 0) == (rb[i] > 0)) same++; }
            if (ra[i] > 0) { up++; if (rb[i] > 0) upUp++; }
            if (ra[i] < 0) { down++; if (rb[i] < 0) downDown++; }
        }
        pair.SameDirection = compared > 0 ? (double)same / compared : double.NaN;
        pair.UpGivenUp = up > 0 ? (double)upUp / up : double.NaN;
        pair.DownGivenDown = down > 0 ? (double)downDown / down : double.NaN;
        double meanA = ra.Average(), meanB = rb.Average();
        double covariance = 0, varianceA = 0;
        for (int i = 0; i < ra.Length; i++) {
            covariance += (ra[i] - meanA) * (rb[i] - meanB);
            varianceA += (ra[i] - meanA) * (ra[i] - meanA);
        }
        pair.Beta = varianceA > 0 ? covariance / varianceA : double.NaN;
        double best = double.NaN;
        for (int lag = -5; lag <= 5; lag++) {
            int n = ra.Length;
            int startA = lag < 0 ? -lag : 0;
            int startB = lag > 0 ? lag : 0;
            int count = n - Math.Abs(lag);
            if (count < 8) continue;
            var x = new double[count];
            var y = new double[count];
            Array.Copy(ra, startA, x, 0, count);
            Array.Copy(rb, startB, y, 0, count);
            double corr = Stats.Corr(x, y);
            if (double.IsNaN(corr)) continue;
            if (double.IsNaN(best) || Math.Abs(corr) > Math.Abs(best)) { best = corr; pair.LeadLag = lag; pair.LeadLagCorr = corr; }
        }
        return pair;
    }
    internal static void Rolling(Dictionary<string,Series> market,string a,string b,DateTime from,DateTime to,int window,out DateTime[] dates,out double[] values) {
        dates = new DateTime[0]; values = new double[0];
        if (!market.ContainsKey(a) || !market.ContainsKey(b)) return;
        var ma = new Dictionary<DateTime,double>(); var mb = new Dictionary<DateTime,double>();
        foreach (var bar in market[a].Bars) if (bar.Date >= from && bar.Date <= to) ma[bar.Date] = bar.Close;
        foreach (var bar in market[b].Bars) if (bar.Date >= from && bar.Date <= to) mb[bar.Date] = bar.Close;
        var common = ma.Keys.Where(mb.ContainsKey).OrderBy(d => d).ToArray();
        if (common.Length < window + 2) return;
        var ra = new double[common.Length - 1]; var rb = new double[common.Length - 1];
        for (int i = 1; i < common.Length; i++) { ra[i - 1] = ma[common[i]] / ma[common[i - 1]] - 1; rb[i - 1] = mb[common[i]] / mb[common[i - 1]] - 1; }
        var outDates = new List<DateTime>(); var outValues = new List<double>();
        for (int i = window - 1; i < ra.Length; i++) {
            var x = new double[window]; var y = new double[window];
            Array.Copy(ra, i - window + 1, x, 0, window);
            Array.Copy(rb, i - window + 1, y, 0, window);
            double corr = Stats.Corr(x, y);
            if (double.IsNaN(corr)) continue;
            outDates.Add(common[i + 1]); outValues.Add(corr);
        }
        dates = outDates.ToArray(); values = outValues.ToArray();
    }
}
}

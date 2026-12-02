using System;

namespace PositionLab {
sealed class FunctionDoc {
    internal readonly string Name, Signature, Meaning, Example;
    internal FunctionDoc(string name,string signature,string meaning,string example) {
        Name = name; Signature = signature; Meaning = meaning; Example = example;
    }
}
static class FunctionHelp {
    internal static readonly FunctionDoc[] Docs = {
        new FunctionDoc("ABS","ABS(x)","x 的绝对值。","ABS(CLOSE - OPEN)"),
        new FunctionDoc("MIN","MIN(a, b)","a 与 b 中较小的值；任一为空时结果为空。","MIN(CLOSE, MA20)"),
        new FunctionDoc("MAX","MAX(a, b)","a 与 b 中较大的值；任一为空时结果为空。","MAX(CLOSE, MA20)"),
        new FunctionDoc("IF","IF(条件, a, b)","条件 > 0.5 时返回 a，否则返回 b；条件为空时结果为空。","IF(CLOSE > MA20, 1, 0)"),
        new FunctionDoc("CROSS","CROSS(a, b)","a 上穿 b：当日 a > b 且前一日 a <= b；任一侧为空时为空。","CROSS(MA5, MA20)"),
        new FunctionDoc("CROSSDOWN","CROSSDOWN(a, b)","a 下穿 b：当日 a < b 且前一日 a >= b；任一侧为空时为空。","CROSSDOWN(MA5, MA20)"),
        new FunctionDoc("SUM","SUM(x, n)","最近 n 个交易日 x 的和，n 取 1–252；窗口内任一值为空则为空。","SUM(VOLUME, 5)"),
        new FunctionDoc("AVG","AVG(x, n)","最近 n 个交易日 x 的算术平均，n 取 1–252；窗口内任一值为空则为空。","AVG(CLOSE, 20)"),
        new FunctionDoc("COUNT","COUNT(条件, n)","最近 n 个交易日中条件成立（> 0.5）的天数，n 取 1–252。","COUNT(CLOSE > MA60, 5) >= 3"),
        new FunctionDoc("LAG","LAG(x, n)","n 个交易日前的 x，n 取 0–252；越界或缺失时为空。字段也可直接写历史下标，如 CLOSE[1]。","LAG(CLOSE, 5)"),
        new FunctionDoc("HHV","HHV(x, n)","最近 n 个交易日 x 的最高值，n 取 1–252；窗口内任一值为空则为空。HHV(HIGH, n) 为 n 日最高价，HHV(CLOSE, n) 为 n 日最高收盘；可写 HHV(...)[k] 取历史。","HHV(HIGH, 20)"),
        new FunctionDoc("COST","COST 或 COST()","当前持仓的每股平均成本，含买入费用与滑点；空仓时为空值。支持历史下标 COST[n]（0–252），也可放进 LAG／SUM／AVG／COUNT／CROSS。","COST[1] * 1.02 < CLOSE"),
        new FunctionDoc("PEAK","PEAK 或 PEAK()","持仓时为本段持仓的最高价（最高 High）；空仓时为上一段已平仓持仓的最高价，从未持仓为空。支持历史下标 PEAK[n]（0–252），也可放进 LAG／SUM／AVG／COUNT／CROSS。","CLOSE < PEAK[1] * 0.9")
    };
    internal static string FieldList { get { return string.Join("、",Series.Fields); } }
}
}

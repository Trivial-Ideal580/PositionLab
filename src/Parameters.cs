using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace PositionLab {
sealed class ParameterSpec {
    internal string Name;
    internal double Value, Min, Max, Step;
    internal bool HasRange { get { return Max > Min + 1e-12; } }
    internal int Count {
        get {
            if (!HasRange) return 1;
            int count = (int)Math.Floor((Max - Min) / Step + 1e-9) + 1;
            return Math.Max(1, count);
        }
    }
    internal IEnumerable<double> Values() {
        if (!HasRange) { yield return Value; yield break; }
        for (int i = 0; i < Count; i++) {
            double value = Min + i * Step;
            if (value > Max + 1e-9) yield break;
            yield return value;
        }
    }
    internal ParameterSpec Clone() {
        return new ParameterSpec { Name = Name, Value = Value, Min = Min, Max = Max, Step = Step };
    }
    internal static ParameterSpec Parse(string text) {
        var parts = text.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) throw new FormatException("PARAM 格式为 PARAM 名称=数值 [MIN=数值 MAX=数值 STEP=数值]。");
        int split = parts[0].IndexOf('=');
        if (split <= 0) throw new FormatException("PARAM 缺少名称=数值：" + text);
        string name = parts[0].Substring(0, split).Trim();
        if (!Regex.IsMatch(name, "^[A-Za-z_][A-Za-z0-9_]*$")) throw new FormatException("参数名只能使用字母、数字和下划线：" + name);
        var spec = new ParameterSpec { Name = name, Value = Number(parts[0].Substring(split + 1), "参数 " + name) };
        spec.Min = spec.Max = spec.Value; spec.Step = 1;
        for (int i = 1; i < parts.Length; i++) {
            int eq = parts[i].IndexOf('=');
            if (eq <= 0) throw new FormatException("PARAM 可选键须写成 MIN=、MAX= 或 STEP=：" + parts[i]);
            string key = parts[i].Substring(0, eq).Trim().ToUpperInvariant();
            double value = Number(parts[i].Substring(eq + 1), key);
            if (key == "MIN") spec.Min = value;
            else if (key == "MAX") spec.Max = value;
            else if (key == "STEP") spec.Step = value;
            else throw new FormatException("未知 PARAM 键：" + key);
        }
        if (spec.Step <= 0) throw new FormatException("PARAM " + name + " 的 STEP 必须大于 0。");
        if (spec.Min > spec.Max) throw new FormatException("PARAM " + name + " 的 MIN 不能大于 MAX。");
        return spec;
    }
    static double Number(string text,string name) {
        double value;
        if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) || double.IsNaN(value) || double.IsInfinity(value))
            throw new FormatException("PARAM " + name + " 的数值无效：" + text);
        return value;
    }
}
}

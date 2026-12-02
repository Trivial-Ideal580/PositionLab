using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace PositionLab {
sealed partial class Terminal {
    Rule sweepRule;
    string sweepSource;
    bool sweepPooled;
    List<ParameterSpec> sweepSpecs = new List<ParameterSpec>();

    void SweepPage() {
        var page=Rows(body,43,40,140,88,-100);
        var tools=Flow(); page.Controls.Add(tools,0,0);
        DateTime last=market.Values.Select(s=>s.Bars.Length>0?s.Bars[s.Bars.Length-1].Date:DateTime.MinValue).DefaultIfEmpty(DateTime.Today).Max();
        var from=DateInput(last.AddYears(-3)); var to=DateInput(last);
        var objective=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=112,Font=Theme.Small,BackColor=Theme.Surface,ForeColor=Theme.Text,Margin=new Padding(0,3,12,3)};
        objective.Items.AddRange(new object[]{"夏普","总收益","年化收益","最大回撤"}); objective.SelectedIndex=0;
        var cardsHolder=PanelIn(page,3);
        Cards(cardsHolder,"组合数","—","目标","—","最优值","—","最优参数","—");
        var paramGrid=Grid("参数","默认值","最小","最大","步长");
        paramGrid.ReadOnly=false; paramGrid.Columns[0].ReadOnly=true;
        MinWidths(paramGrid,150,100,100,100,100); AlignNumbers(paramGrid,1,2,3,4);
        page.Controls.Add(paramGrid,0,2);
        var card=CardAt(page,4,"参数扫描结果与敏感度");
        var inner=PanelIn(card,1);
        var resultPage=PanelOf();
        var statPage=PanelOf();
        ViewTabs(inner,new[]{"扫描结果","参数敏感度"},resultPage,statPage);
        Func<double,string> fmt=value=>double.IsNaN(value)||double.IsInfinity(value)?"—":value.ToString("0.####",CultureInfo.InvariantCulture);
        Action load=()=>{
            string file=Open("策略文件|*.rule;*.strategy;*.txt|所有文件|*.*");
            if(file==null) return;
            try {
                string ext=Path.GetExtension(file).ToLowerInvariant();
                if(ext==".strategy") {
                    string source=File.ReadAllText(file);
                    var program=Script.Parse(source);
                    if(program.Parameters.Count==0) throw new FormatException("脚本没有 PARAM 参数。");
                    sweepSource=source; sweepRule=null; sweepPooled=program.Pooled; sweepSpecs=program.Parameters.Select(p=>p.Clone()).ToList();
                } else {
                    var rule=Rule.Load(file);
                    if(rule.Parameters.Count==0) throw new FormatException("规则没有 PARAM 参数。");
                    sweepRule=rule; sweepSource=null; sweepPooled=false; sweepSpecs=rule.Parameters.Select(p=>p.Clone()).ToList();
                }
                paramGrid.Rows.Clear();
                foreach(var spec in sweepSpecs) paramGrid.Rows.Add(spec.Name,fmt(spec.Value),fmt(spec.Min),fmt(spec.Max),fmt(spec.Step));
                SetStatus("已加载 "+Path.GetFileName(file)+"  ·  "+sweepSpecs.Count+" 个参数  ·  可编辑范围后扫描");
            } catch(Exception ex) { SetStatus(ex.Message); MessageBox.Show(this,ex.Message,"无法加载策略",MessageBoxButtons.OK,MessageBoxIcon.Warning); }
        };
        Func<List<ParameterSpec>> readSpecs=()=>{
            var list=new List<ParameterSpec>();
            foreach(DataGridViewRow row in paramGrid.Rows) {
                if(row.IsNewRow) continue;
                string name=Convert.ToString(row.Cells[0].Value).Trim();
                double value,min,max,step;
                if(!TryNumber(Convert.ToString(row.Cells[1].Value),out value)||!TryNumber(Convert.ToString(row.Cells[2].Value),out min)||
                   !TryNumber(Convert.ToString(row.Cells[3].Value),out max)||!TryNumber(Convert.ToString(row.Cells[4].Value),out step))
                    throw new FormatException("参数 "+name+" 的数值格式不正确。");
                list.Add(new ParameterSpec{Name=name,Value=value,Min=min,Max=max,Step=step});
            }
            if(list.Count==0) throw new FormatException("没有参数可扫描，请先加载带 PARAM 的策略。");
            return list;
        };
        Action<SweepResult> render=(SweepResult result)=>{
            cardsHolder.Controls.Clear();
            Cards(cardsHolder,"组合数",result.Rows.Count.ToString(),"目标",result.Objective,
                "最优值",fmt(result.ValueOf(result.Best)),"最优参数",string.Join("，",result.Specs.Select(s=>s.Name+"="+fmt(result.Best.Values[s.Name])).ToArray()));
            resultPage.Controls.Clear();
            var columns=new List<string>{"组"}; columns.AddRange(result.Specs.Select(s=>s.Name)); columns.AddRange(new[]{"总收益","年化","最大回撤","夏普","胜率","成交"});
            var grid=Grid(columns.ToArray());
            foreach(var row in result.Rows) {
                var cells=new List<object>{result.Rows.IndexOf(row)+1};
                foreach(var spec in result.Specs) cells.Add(fmt(row.Values[spec.Name]));
                cells.Add(Pct(row.Total)); cells.Add(Pct(row.Annual)); cells.Add(Pct(row.Drawdown)); cells.Add(Num(row.Sharpe,"F2")); cells.Add(Pct(row.WinRate)); cells.Add(row.Fills);
                int index=grid.Rows.Add(cells.ToArray());
                if(row==result.Best) grid.Rows[index].DefaultCellStyle.Font=Theme.RowBold;
            }
            resultPage.Controls.Add(grid);
            statPage.Controls.Clear();
            var statsLayout=Rows(statPage,190,-100);
            var overview=Grid("统计量","值");
            overview.Rows.Add("组合数",result.Rows.Count);
            overview.Rows.Add("目标均值",fmt(result.Mean));
            overview.Rows.Add("目标标准差",fmt(result.Std));
            overview.Rows.Add("目标最小",fmt(result.Min));
            overview.Rows.Add("目标最大",fmt(result.Max));
            overview.Rows.Add("正收益组合占比",result.Objective=="最大回撤"?"—":Pct(result.PositiveRatio));
            statsLayout.Controls.Add(overview,0,0);
            var stats=Grid("参数","相关系数","均值极差","邻域波动","最优值");
            MinWidths(stats,150,110,110,110,110); AlignNumbers(stats,1,2,3,4);
            foreach(var stat in result.Stats) stats.Rows.Add(stat.Name,Num(stat.Correlation,"F3"),fmt(stat.MeanRange),fmt(stat.NeighborMove),fmt(stat.BestValue));
            statsLayout.Controls.Add(stats,0,1);
            SetStatus("参数扫描 "+result.Rows.Count+" 组  ·  "+result.Summary);
        };
        tools.Controls.Add(ButtonOf("加载策略",load,false,105));
        tools.Controls.Add(ButtonOf("开始扫描",async ()=>await Work(()=>{
            var specs=readSpecs();
            if(sweepRule!=null) return Sweep.RunRule(market,new[]{selectedSymbol},from.Value.Date,to.Value.Date,100000,.0008,.0005,sweepRule,specs,Convert.ToString(objective.SelectedItem));
            if(sweepSource!=null) return Sweep.RunScript(market,new[]{selectedSymbol},from.Value.Date,to.Value.Date,100000,.0008,.0005,sweepSource,sweepPooled,specs,Convert.ToString(objective.SelectedItem));
            throw new FormatException("请先加载带 PARAM 的策略。");
        },result=>render(result)),true,105));
        Field(tools,"开始",from); Field(tools,"结束",to);
        tools.Controls.Add(LabelOf("目标",Theme.Small,Theme.Muted)); tools.Controls.Add(objective);
        var note=Note("PARAM 定义默认值、MIN、MAX、STEP；扫描仅做样本内统计，最优参数不代表未来收益。敏感度用参数值与目标值的相关、均值极差和邻域波动衡量。");
        note.AutoSize=false; note.AutoEllipsis=true;
        page.Controls.Add(note,0,1);
    }
    static bool TryNumber(string text,out double value) {
        text=(text??"").Trim();
        if(double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out value)) return true;
        return double.TryParse(text,NumberStyles.Float,CultureInfo.CurrentCulture,out value);
    }
}
}

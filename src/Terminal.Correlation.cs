using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace PositionLab {
sealed partial class Terminal {
    void CorrelationPage() {
        var page=Rows(body,43,40,88,-100);
        var tools=Flow(); page.Controls.Add(tools,0,0);
        DateTime last=market.Values.Select(s=>s.Bars.Length>0?s.Bars[s.Bars.Length-1].Date:DateTime.MinValue).DefaultIfEmpty(DateTime.Today).Max();
        var from=DateInput(last.AddYears(-3));
        var to=DateInput(last);
        var cardsHolder=PanelIn(page,2);
        Cards(cardsHolder,"标的数","—","参照标的","—","平均相关性","—","同向概率","—");
        var cardHolder=PanelOf(); page.Controls.Add(cardHolder,0,3);
        var card=Card(cardHolder,"多标的走势相关性、条件概率与领先滞后");
        var inner=PanelIn(card,1);
        var matrixPage=PanelOf();
        var detailPage=PanelOf();
        var chartPage=PanelOf();
        var symbols=market.Keys.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).Take(30).ToArray();
        var matrixLabels=new List<string>{"标的"}; matrixLabels.AddRange(symbols);
        var matrix=Grid(matrixLabels.ToArray());
        matrix.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.None;
        matrix.Columns[0].Width=150; for(int i=1;i<matrix.Columns.Count;i++) matrix.Columns[i].Width=78;
        matrixPage.Controls.Add(matrix);
        var detail=Grid("标的","名称","样本","相关系数","同向概率","B↑|A↑","B↓|A↓","β","R²","最佳滞后","滞后相关");
        MinWidths(detail,110,110,60,80,80,78,78,64,64,76,82); AlignNumbers(detail,2,3,4,5,6,7,8,9,10);
        detailPage.Controls.Add(detail);
        var chartLayout=Rows(chartPage,34,-100);
        var chartNote=Note("选择「联动明细」中的一行，查看该标的与参照标的的滚动相关。");
        chartLayout.Controls.Add(chartNote,0,0);
        var chartHolder=PanelIn(chartLayout,1);
        ViewTabs(inner,new[]{"相关矩阵","联动明细","滚动相关"},matrixPage,detailPage,chartPage);
        CorrelationStudy study=null;
        Action<string> drawChart=other=>{
            chartHolder.Controls.Clear();
            if(study==null||other==null||other==selectedSymbol) return;
            DateTime[] dates; double[] values;
            CorrelationStudy.Rolling(market,selectedSymbol,other,from.Value.Date,to.Value.Date,60,out dates,out values);
            if(dates.Length<2) { chartHolder.Controls.Add(Note("样本不足，无法计算滚动相关。")); return; }
            chartNote.Text=selectedSymbol+" 与 "+other+" 的 60 日滚动相关 · "+dates.Length+" 个点";
            chartHolder.Controls.Add(new Plot(dates,"F2",new[]{new PlotLine("滚动相关",values,Theme.Accent)},null,new[]{0.0}));
        };
        detail.SelectionChanged+=(o,e)=>{
            if(detail.SelectedRows.Count==0) return;
            string other=Convert.ToString(detail.SelectedRows[0].Cells[0].Value);
            drawChart(other);
        };
        Action render=()=>{
            if(study==null) return;
            cardsHolder.Controls.Clear();
            var refPair=study.Symbols.Where(x=>!string.Equals(x,selectedSymbol,StringComparison.OrdinalIgnoreCase))
                .Select(x=>study.Pair(selectedSymbol,x)).Where(x=>x!=null).OrderByDescending(x=>double.IsNaN(x.Correlation)?-2:x.Correlation).ToArray();
            var top=refPair.FirstOrDefault();
            double avg=refPair.Where(x=>!double.IsNaN(x.Correlation)).Select(x=>x.Correlation).DefaultIfEmpty(double.NaN).Average();
            double same=refPair.Where(x=>!double.IsNaN(x.SameDirection)).Select(x=>x.SameDirection).DefaultIfEmpty(double.NaN).Average();
            Cards(cardsHolder,"标的数",study.Symbols.Length.ToString(),"参照标的",IndexData.Label(selectedSymbol),
                "平均相关性",Num(avg),"同向概率",Pct(same));
            matrix.SuspendLayout(); matrix.Rows.Clear();
            foreach(string row in study.Symbols) {
                var cells=new List<object>{row};
                foreach(string col in study.Symbols) { var pair=study.Pair(row,col); cells.Add(pair==null?"—":Num(pair.Correlation,"F2")); }
                matrix.Rows.Add(cells.ToArray());
            }
            matrix.ResumeLayout();
            detail.SuspendLayout(); detail.Rows.Clear();
            foreach(var pair in refPair) {
                detail.Rows.Add(pair.B,IndexData.Name(pair.B),pair.Samples,Num(pair.Correlation,"F2"),Pct(pair.SameDirection),Pct(pair.UpGivenUp),Pct(pair.DownGivenDown),
                    Num(pair.Beta,"F2"),Num(pair.R2,"F2"),pair.LeadLag.ToString("+0;-0;0"),Num(pair.LeadLagCorr,"F2"));
            }
            detail.ResumeLayout();
            SetStatus("相关性：参照 "+selectedSymbol+"  ·  "+study.Symbols.Length+" 个标的  ·  区间 "+Data.Day(from.Value.Date)+" ~ "+Data.Day(to.Value.Date)+
                "  ·  样本按两两共同交易日计算");
            if(top!=null) drawChart(top.B);
        };
        tools.Controls.Add(ButtonOf("计算相关性",async ()=>await Work(()=>CorrelationStudy.Run(market,symbols,from.Value.Date,to.Value.Date,selectedSymbol),result=>{
            study=result; render();
        }),true,105));
        Field(tools,"开始",from); Field(tools,"结束",to);
        var note=Note("相关系数用日收益的 Pearson r；同向概率剔除零收益；B↑|A↑ 是 A 上涨时 B 也上涨的条件概率；最佳滞后 >0 表示参照标的领先。");
        page.Controls.Add(note,0,1);
    }
}
}

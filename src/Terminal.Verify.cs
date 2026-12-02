using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PositionLab {
partial class Terminal {
    internal void VerifyUi(string folder) {
        verifying=true;
        Exception failure=null;
        Shown+=async (o,e)=>{
            try { await ExerciseUi(folder); }
            catch(Exception error) { failure=error; }
            finally { Close(); }
        };
        Application.Run(this);
        if(failure!=null) throw failure;
    }

    async Task ExerciseUi(string folder) {
        Func<string,Task> click=async label=>{
            var button=Children(this).OfType<Button>().FirstOrDefault(b=>b.Text==label);
            if(button==null) throw new Exception("UI button not found: "+label);
            button.PerformClick();
            var watch=System.Diagnostics.Stopwatch.StartNew();
            while(busy&&watch.ElapsedMilliseconds<15000) await Task.Delay(12);
            if(busy) throw new Exception("UI action timed out: "+label);
        };
        Action<string> capture=file=>{
            Refresh();
            using(var img=new Bitmap(Width,Height)) {
                DrawToBitmap(img,new Rectangle(0,0,Width,Height));
                img.Save(Path.Combine(folder,file),System.Drawing.Imaging.ImageFormat.Png);
            }
        };
        capture("factors.png");
        Verify.WriteStatementFixture(Path.Combine(folder,"statements-demo.csv"));
        statements=StatementBook.Load(Path.Combine(folder,"statements-demo.csv"));
        statementAsOf=market["DEMO-A"].Bars.Last().Date;
        foreach(string mode in FactorCharts.Tabs) {
            await click(mode);
            var plot=Children(this).OfType<Plot>().Single();
            if(plot.Width<200||plot.Height<110) throw new Exception("Invalid factor chart layout: "+mode);
            capture("chart-"+Array.IndexOf(FactorCharts.Tabs,mode)+".png");
        }
        var rangeButton=Children(this).OfType<Button>().Single(b=>(b.AccessibleName??"").StartsWith("图表范围"));
        ((ToolStripMenuItem)rangeButton.ContextMenuStrip.Items[0]).PerformClick();
        if(!rangeButton.Text.Contains("60")||chartRange!=60) throw new Exception("Chart range did not update.");
        await click("展开明细");
        if(Children(this).OfType<Plot>().Single().Visible) throw new Exception("Expanded factor table did not hide the chart.");
        await click("返回图表"); await click("日 K 线");
        await click("相关性与概率"); await click("拟合与验证");
        if(!status.Text.Contains("匹配")) throw new Exception("Model page did not render: "+status.Text);
        if(!status.Text.Contains("财报推导")) throw new Exception("Statement contexts were not used by the model: "+status.Text);
        capture("probability.png");
        await click("滚动验证");
        var foldTable=Children(this).OfType<DataGridView>().FirstOrDefault(g=>string.Equals(Convert.ToString(g.Columns[0].HeaderText),"训练截至",StringComparison.Ordinal));
        if(foldTable==null||foldTable.Rows.Count<3) throw new Exception("Walk-forward table did not render: "+(foldTable==null?"missing":"rows="+foldTable.Rows.Count));
        capture("walkforward.png");
        await click("因子与系数");
        await click("分析基本面");
        if(!status.Text.Contains("基本面相关")) throw new Exception("Fundamental analysis did not run: "+status.Text);
        var fundTable=Children(this).OfType<DataGridView>().FirstOrDefault(g=>string.Equals(Convert.ToString(g.Columns[0].HeaderText),"指标",StringComparison.Ordinal));
        if(fundTable==null||fundTable.Rows.Count<8) throw new Exception("Fundamental table did not render: "+(fundTable==null?"missing":"rows="+fundTable.Rows.Count));
        if(Children(this).OfType<Plot>().SingleOrDefault(p=>p.Visible)==null) throw new Exception("Fundamental rolling chart did not render.");
        capture("probability-fundamentals.png");
        await click("策略审计与回测"); await click("未来函数审计");
        var scopeButton=Children(this).OfType<Button>().Single(b=>(b.AccessibleName??"").StartsWith("回测范围"));
        ((ToolStripMenuItem)scopeButton.ContextMenuStrip.Items[1]).PerformClick();
        if(!scopeButton.Text.Contains("全部标的")) throw new Exception("Scope switch did not update: "+scopeButton.Text);
        await click("运行回测");
        if(!status.Text.Contains("基准")) throw new Exception("Backtest page did not render: "+status.Text);
        if(!status.Text.Contains("3 个标的")) throw new Exception("Multi-symbol backtest did not use every symbol: "+status.Text);
        capture("strategy.png");
        await click("成交记录"); capture("fills.png");
        await click("标的明细");
        var symbolTable=Children(this).OfType<DataGridView>().FirstOrDefault(g=>string.Equals(Convert.ToString(g.Columns[1].HeaderText),"初始资金",StringComparison.Ordinal));
        if(symbolTable==null||symbolTable.Rows.Count<3) throw new Exception("Per-symbol table did not render: "+(symbolTable==null?"missing":"rows="+symbolTable.Rows.Count));
        capture("symbols.png");
        await click("对比策略");
        if(!status.Text.Contains("策略对比")) throw new Exception("Strategy comparison did not run: "+status.Text);
        capture("compare.png");
        var helpDialog=BuildFunctionHelpDialog();
        var helpGrid=Children(helpDialog).OfType<DataGridView>().FirstOrDefault(g=>g.Columns.Count==4&&string.Equals(Convert.ToString(g.Columns[0].HeaderText),"函数",StringComparison.Ordinal));
        if(helpGrid==null||helpGrid.Rows.Count<FunctionHelp.Docs.Length) throw new Exception("Function help dialog did not render: "+(helpGrid==null?"missing table":"rows="+helpGrid.Rows.Count));
        helpDialog.Dispose();
        await click("持仓透视"); await click("加载演示持仓"); await click("分析组合");
        if(!status.Text.Contains("共 3 笔")) throw new Exception("Portfolio page did not render: "+status.Text);
        capture("positions.png");
        await click("配置与风格"); capture("risk.png");
        await click("财报基本面");
        var seasonTable=Children(this).OfType<DataGridView>().FirstOrDefault(g=>g.Columns.Count>1&&string.Equals(Convert.ToString(g.Columns[1].HeaderText),"估计可见日",StringComparison.Ordinal));
        if(seasonTable==null||seasonTable.Rows.Count<8) throw new Exception("Statement page did not render: "+(seasonTable==null?"missing table":"rows="+seasonTable.Rows.Count));
        await click("趋势图");
        if(Children(this).OfType<Plot>().SingleOrDefault(p=>p.Visible)==null) throw new Exception("Statement trend chart did not render.");
        await click("接入概率模型");
        if(!status.Text.Contains("财报模型")) throw new Exception("Statement model did not run: "+status.Text);
        capture("fundamentals.png");
        await click("标的联动"); await click("计算相关性");
        var corrMatrix=Children(this).OfType<DataGridView>().FirstOrDefault(g=>string.Equals(Convert.ToString(g.Columns[0].HeaderText),"标的",StringComparison.Ordinal)&&g.Columns.Count>2);
        if(corrMatrix==null||corrMatrix.Rows.Count<3) throw new Exception("Correlation matrix did not render: "+(corrMatrix==null?"missing":"rows="+corrMatrix.Rows.Count));
        capture("correlation.png");
        await click("联动明细");
        var corrDetail=Children(this).OfType<DataGridView>().FirstOrDefault(g=>g.Columns.Count==11&&string.Equals(Convert.ToString(g.Columns[0].HeaderText),"标的",StringComparison.Ordinal));
        if(corrDetail==null||corrDetail.Rows.Count<2) throw new Exception("Correlation detail did not render.");
        await click("滚动相关");
        if(Children(this).OfType<Plot>().SingleOrDefault(p=>p.Visible)==null) throw new Exception("Correlation rolling chart did not render.");
        capture("correlation-rolling.png");
        await click("参数调试");
        var sweepTable=Children(this).OfType<DataGridView>().FirstOrDefault(g=>g.Columns.Count==5&&string.Equals(Convert.ToString(g.Columns[0].HeaderText),"参数",StringComparison.Ordinal));
        if(sweepTable==null) throw new Exception("Parameter sweep page did not render.");
        capture("sweep.png");
        await click("数据与声明"); capture("help.png");
        Size=MinimumSize;
        await click("因子工作台"); capture("minimum.png");
        await click("展开明细"); capture("minimum-factors-table.png"); await click("返回图表");
        await click("相关性与概率"); await click("拟合与验证"); capture("minimum-probability.png");
        await click("策略审计与回测");
        foreach(var control in Children(this).Where(c=>c is DateTimePicker||c is TextBox))
            if(!control.Parent.ClientRectangle.Contains(control.Bounds)) throw new Exception("Backtest field is clipped at minimum size.");
        await click("运行回测"); await click("成交记录"); capture("minimum-fills.png");
        await click("持仓透视"); await click("分析组合"); capture("minimum-positions.png");
        await click("财报基本面"); capture("minimum-fundamentals.png");
        await click("数据与声明"); capture("minimum-help.png");
        Verify.WritePdf(Path.Combine(folder,"statement-pdf.pdf"));
        statements=StatementBook.Load(Path.Combine(folder,"statement-pdf.pdf"));
        statementAsOf=statements.Available[statements.Count-1];
        ShowPage(4);
        var pdfTable=Children(this).OfType<DataGridView>().FirstOrDefault(g=>string.Equals(Convert.ToString(g.Columns[0].HeaderText),"报告期",StringComparison.Ordinal)&&g.Columns.Count>1);
        if(pdfTable==null||pdfTable.Rows.Count<2) throw new Exception("PDF statement page did not render: "+(pdfTable==null?"missing table":"rows="+pdfTable.Rows.Count));
        capture("fundamentals-pdf.png");
        await click("历史对比");
        var compareTable=Children(this).OfType<DataGridView>().FirstOrDefault(g=>g.Columns.Count==6&&string.Equals(Convert.ToString(g.Columns[0].HeaderText),"科目",StringComparison.Ordinal));
        if(compareTable==null||compareTable.Rows.Count<5) throw new Exception("Historical comparison did not render: "+(compareTable==null?"missing table":"rows="+compareTable.Rows.Count));
        capture("fundamentals-compare.png");
    }

    static IEnumerable<Control> Children(Control root) {
        foreach(Control child in root.Controls) {
            yield return child;
            foreach(var grandchild in Children(child)) yield return grandchild;
        }
    }

}
}

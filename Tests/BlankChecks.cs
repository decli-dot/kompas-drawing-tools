using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using KompasDrawingTools;
using Wall=KompasDrawingTools.RoundBlank.Wall;

internal static partial class Program
{
    private static void CheckBlankAndAnalysis(string dir)
    {
        // Annulus with an edge break at the outside and at the bore.
        var ring=new[]{
            new Wall(0,0,0,50,9,50), new Wall(0,0,10,49,9,50),
            new Wall(0,0,1,12,10,12), new Wall(0,0,0,13,1,12)
        };
        double volume=Math.PI*(9*(50*50-12*12)+(50*50+50*49+49*49-13*13-13*12-12*12)/3d)*1e-9;
        var plain=RoundBlank.Analyze(ring,new[]{0d,10d},volume)!;
        Check(plain!=null && !plain.Stepped && plain.Depth==10 && plain.Diameter==100 &&
            plain.Chamfers==2 && plain.Openings==1 && plain.Flag==ExportOptions.RemoveChamfers,"Bevelled disc");
        var edges=new[]{
            new Wall(0,0,0,25,4,25),new Wall(0,0,4,50,9,50),new Wall(0,0,9,50,10,49),
            new Wall(0,0,10,12,0,12),new Wall(35,0,10,4,4,4)
        };
        double[] levels={10,0,4};
        double v=Math.PI*(4*625+5*2500+(2500+2450+2401)/3d-144*10-16*6)*1e-9;
        var step=RoundBlank.Analyze(edges,levels,v)!;
        Check(step!=null && step.Stepped && step.Flag==ExportOptions.MaxThickness && step.Depth==10 &&
            step.Diameter==100 && step.Openings==2 && step.Profile.Flat.Geometry.Count==3,"Outer thickness and thin flange bore");
        Check(RoundBlank.Analyze(edges.Reverse().ToArray(),levels,v)!.Key==step!.Key,"Wall traversal order");
        Check(RoundBlank.Analyze(edges,levels,v*.9)==null && RoundBlank.Analyze(edges,levels,null)==null,
            "Reject incomplete volume evidence");
        edges[4]=new Wall(35,0,10,4,5,4);
        Check(RoundBlank.Analyze(edges,new[]{0d,4d,5d,10d},v+16*Math.PI*1e-9)==null,"Do not pierce a blind bolt hole");
        edges[4]=new Wall(35,0,10,4,4,4);
        edges[2]=new Wall(0,0,9,50,10,48);
        Check(RoundBlank.Analyze(edges,levels,v-49*Math.PI*1e-9)==null,"Do not interpret a taper as an edge break");

        string part=Path.Combine(dir,"Колесо.m3d");
        File.WriteAllText(part,"synthetic");
        var data=new AssemblyComposition();
        var root=data.Add(new ComponentRow{ Kind=ComponentKind.Product,Name="Test" });
        var row=data.Add(new ComponentRow { Kind=ComponentKind.Part, Name="Ступень", Marking="R-1",
            Material="Лист 10", ModelThickness=10, Blank=step, FileName=part, FileTime=File.GetLastWriteTimeUtc(part),
            Amount=new MaterialAmount(1,v) },root).Item;
        var other=data.Add(new ComponentRow { Kind=ComponentKind.Part, Name="Диск", Marking="R-2",
            Material="Лист 10", Blank=plain, FileName=part, FileTime=row.FileTime },root).Item;
        var tube=data.Add(new ComponentRow { Kind=ComponentKind.Part, Name="Труба", Marking="R-3",
            Material="Труба 60х3", TubeFeatures=(1,0) },root).Item;
        data.Add(new ComponentRow{ Kind=ComponentKind.Body, Name="В сборке", Problem="Проверка",
            FileName=Path.Combine(dir,"owner.a3d"), FileTime=row.FileTime },root);
        Check(!row.CanDxf && !other.CanDxf && row.Warning.Contains("Макс. толщина") &&
            !(new ExportChoice(row,false,true)).Selected,"Default must not guess machining stock");
        using var host=new Form { ClientSize=new Size(700,580), Opacity=0, ShowInTaskbar=false };
        var tabs=new TabControl{ Dock=DockStyle.Fill };
        var page=new AssemblyPage(autosave:false);
        host.Controls.Add(tabs);
        tabs.TabPages.Add(page);
        host.Show();
        page.Display(data);
        var grid=Descendants(page).OfType<AssemblyGrid>().Single();
        DataGridViewRow Line(ComponentRow r) => grid.Rows.Cast<DataGridViewRow>().Single(
            line=>line.Tag is ComponentNode n && n.Item==r);
        var line=Line(row);
        Check(line.Cells[0].ReadOnly && !line.Cells["maximum"].ReadOnly &&
            !Line(other).Cells["sheetChamfers"].ReadOnly && Line(other).Cells["chamfers"].ReadOnly &&
            !Line(tube).Cells["chamfers"].ReadOnly && Line(tube).Cells["sheetChamfers"].ReadOnly &&
            line.Cells["angles"].ReadOnly,"Conditional availability");
        grid.Columns["chamfers"].HeaderCell.ContextMenuStrip.Items[1].PerformClick();
        Check(Line(tube).Cells["chamfers"].Value is true && !other.PrepareBlank && !other.CanDxf,
            "Removing tube chamfers must not enable sheet DXF");
        line.Cells["maximum"].Value=true;
        grid.Columns["sheetChamfers"].HeaderCell.ContextMenuStrip.Items[1].PerformClick();
        grid.Columns["chamfers"].HeaderCell.ContextMenuStrip.Items[2].PerformClick();
        Check(Line(tube).Cells["chamfers"].Value is false && Line(other).Cells["sheetChamfers"].Value is true,
            "Clearing tube chamfers must preserve sheet chamfers");
        Check(row.CanDxf && other.CanDxf && !line.Cells[0].ReadOnly &&
            new ExportChoice(row,false,true).Options==ExportOptions.MaxThickness &&
            new ExportChoice(other,false,true).Options==ExportOptions.RemoveChamfers,"Sheet option routing");
        line.Cells[0].Value=true;
        line.Cells["maximum"].Value=false;
        Check(!row.CanDxf && line.Cells[0].ReadOnly && line.Cells[0].Value is false,"Disable stale selection");
        row.PreviewProblem=@"Bad C:\Private\hidden folder\sample.m3d";
        var analysis=page.Analyze();
        Check(AssemblyAnalysis.Clean("16/13/10 L=27")=="16/13/10 L=27" &&
            !AssemblyAnalysis.Clean(@"Missing \\server\folder\model").Contains("server"),
            "Keep stepped dimensions and redact network paths");
        Check(analysis.Text.Contains("R-1") && analysis.Text.Contains("Предпросмотр") &&
            !analysis.Text.Contains("Private") && !analysis.Text.Contains(dir) && analysis.Models.Count==1 &&
            analysis.Models.Single().Path==part,"Deduplicate problem parts and hide local paths");
        host.Close();
        var none=Array.Empty<ReportAttachment>();
        var text=AssemblyAnalysis.Attach(none,analysis.Text,Array.Empty<AssemblyAnalysis.Model>());
        Check(text.Length==1 && Encoding.UTF8.GetString(text[0].Bytes).Contains("Макс. толщина"),"No model by default");
        Reject(()=>AssemblyAnalysis.Attach(text,analysis.Text,analysis.Models.ToArray()));
        Reject(()=>AssemblyAnalysis.Attach(none,analysis.Text,new[]{
            new AssemblyAnalysis.Model(Path.Combine(dir,"host.a3d"),"",DateTime.UtcNow)}));
        var selected=AssemblyAnalysis.Attach(none,analysis.Text,analysis.Models.ToArray());
        Check(selected.Length==2 && selected[1].Name=="Колесо.m3d","Only chosen part");
        CheckAnalysisDialog(analysis);
        File.WriteAllText(part,"modified");
        File.SetLastWriteTimeUtc(part,row.FileTime.AddMinutes(1));
        Reject(()=>AssemblyAnalysis.Attach(none,analysis.Text,analysis.Models.ToArray()));
        Check(Encoding.UTF8.GetString(selected[1].Bytes)=="synthetic","Selected version retained");
        Console.WriteLine("PASS: round blanks, opt-in controls, assembly analysis and explicit model attachments.");
    }

    private static void CheckAnalysisDialog(AssemblyAnalysis analysis)
    {
        ReportAttachment[]? sent=null;
        using var form=new IssueDialog(true,deliver:(_,_,files,_)=>{
            sent=files; return Task.FromResult(ReportStatus.Accepted);
        },analysis:()=>analysis){Opacity=0,ShowInTaskbar=false};
        form.Show();
        using var timer=new Timer{Interval=30};
        bool initial=false;
        timer.Tick+=(_,_)=>{
            var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Text=="Анализ сборки");
            if (dialog==null) return;
            timer.Stop();
            dialog.Opacity=0;
            var list=Descendants(dialog).OfType<ListView>().Single();
            initial=list.CheckedItems.Count==0;
            list.Items[0].Checked=true;
            Descendants(dialog).OfType<TextBox>().Single().Text="Edited preview";
            Descendants(dialog).OfType<Button>().Single(b=>b.Text=="Добавить в отчёт").PerformClick();
        };
        timer.Start();
        Descendants(form).OfType<Button>().Single(b=>b.Text=="Анализ сборки…").PerformClick();
        var send=Descendants(form).OfType<Button>().Single(b=>b.Text=="Отправить");
        var watch=System.Diagnostics.Stopwatch.StartNew();
        while(!send.Enabled && watch.Elapsed.TotalSeconds<5) { Application.DoEvents(); System.Threading.Thread.Sleep(5); }
        Check(initial && sent==null && send.Enabled,"Analysis must not send or select models automatically");
        send.PerformClick();
        Check(sent?.Length==2 && Encoding.UTF8.GetString(sent[0].Bytes).EndsWith("Edited preview") &&
            sent[1].Name=="Колесо.m3d","Submit exactly the approved report and model to mock transport");
        form.Close();
    }
}

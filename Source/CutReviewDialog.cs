using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

// Decisions are scoped to the displayed projection of ONE position. No
// processing is selected by default, even for two perfectly concentric rims.
internal sealed class CutReviewDialog : Form
{
    private readonly CutReview review;
    private readonly Label status=Caption("",Small);
    private readonly CommandButton apply=new("Применить",style:CommandStyle.Accent);
    private readonly View view;
    private readonly ComboBox? contours;
    private readonly FlatArea.Loop[][] groups;
    private readonly bool hadSelection;
    private readonly string diameters,detail;
    internal CutSelection? Selection { get; private set; }

    internal CutReviewDialog(string detail,CutReview review,bool saved)
    {
        this.review=review;
        this.detail=detail;
        hadSelection=saved;
        Configure(this,"Контуры реза",new Size(860,650),new Size(632,476));
        StartPosition=FormStartPosition.CenterParent;
        ShowInTaskbar=false;
        groups=review.Rings.Where(review.CanEngrave).GroupBy(CutReview.Root)
            .Select(g=>g.ToArray()).OrderByDescending(g=>g.Length>1).ToArray();
        var grid=Grid(1,7);
        grid.Padding=new Padding(16,8,16,12);
        Rows(grid,34,56,review.Bores.Length>0 ? 44 : 1,groups.Length>0 ? 44 : 1,0,44,40);
        Controls.Add(grid);
        grid.Controls.Add(Caption(detail,Section),0,0);
        bool boresOnly=review.Bores.Length>0 && !review.Rings.Any(r=>r.Depth>1 && review.CanEngrave(r));
        string hint=boresOnly
            ? "Выберите диаметр реза по чертежу для каждого размера. Исключённая кромка показана точками."
            : "Выберите группу в списке и задайте обработку. Рамка выделяет гравировку, Shift с рамкой подтверждает рез по КД.";
        grid.Controls.Add(Caption(hint,Body),0,1);
        view=new View(review,UpdateState);
        grid.Controls.Add(view,0,4);
        var sizes=review.Bores.Select(p=>Diameter(p.Inner)+" / "+Diameter(p.Outer)).Distinct().ToArray();
        diameters=string.Join(", ",sizes);
        if (sizes.Length>0)
        {
            var choose=Grid(3,1);
            choose.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            choose.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,142));
            FixedLastColumn(choose,142);
            string Pair((FlatArea.Loop Inner,FlatArea.Loop Outer) p)=>Diameter(p.Inner)+" / "+Diameter(p.Outer);
            ComboBox? group=null;
            if (sizes.Length==1)
                choose.Controls.Add(Caption($"Отверстий {review.Bores.Length} · {diameters} мм",Strong),0,0);
            else
            {
                group=Choice();
                group.BackColor=Input;
                group.ForeColor=Ink;
                group.AccessibleName="Кромки отверстий, мм";
                group.Items.AddRange(sizes.Cast<object>().ToArray());
                group.SelectedIndex=0;
                choose.Controls.Add(new InputField(group,group.AccessibleName) { Margin=new Padding(0,6,8,6) },0,0);
            }
            void Offer(string title,int index,bool smaller)
            {
                var command=new CommandButton(title) { Dock=DockStyle.Fill, Margin=new Padding(3) };
                command.Click+=(_,_)=>
                {
                    foreach (var bore in review.Bores)
                        if (group==null || Pair(bore)==group.SelectedItem as string) review.Diameter(bore,smaller);
                    UpdateState();
                    if (groups.Any(g=>g.Any(review.Pending))) FocusNextGroup();
                };
                choose.Controls.Add(command,index,0);
            }
            Offer("Меньший Ø",1,true);
            Offer("Больший Ø",2,false);
            grid.Controls.Add(choose,0,2);
        }
        if (groups.Length>0)
        {
            var chooser=Grid(3,1);
            chooser.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            chooser.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,142));
            FixedLastColumn(chooser,142);
            contours=Choice();
            contours.AccessibleName="Группа контуров и обработка";
            contours.BackColor=Input;
            contours.ForeColor=Ink;
            contours.SelectedIndexChanged+=(_,_)=>{
                if (contours.SelectedIndex>=0) view.Highlight(groups[contours.SelectedIndex]);
            };
            chooser.Controls.Add(new InputField(contours,contours.AccessibleName) { Margin=new Padding(0,6,8,6) },0,0);
            void Mark(string title,int column,bool engrave)
            {
                var button=new CommandButton(title) { Dock=DockStyle.Fill,Margin=new Padding(3) };
                button.Click+=(_,_)=>{
                    if (contours.SelectedIndex<0) return;
                    review.Mark(groups[contours.SelectedIndex],engrave);
                    UpdateState();
                    FocusNextGroup();
                };
                chooser.Controls.Add(button,column,0);
            }
            Mark("Гравировка",1,true);
            Mark("Рез по КД",2,false);
            grid.Controls.Add(chooser,0,3);
        }
        var footer=Grid(4,1);
        for (int i=0;i<4;i++) footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,25));
        var fit=new CommandButton("Вписать");
        var reset=new CommandButton("Сбросить");
        var cancel=new CommandButton("Отмена") { DialogResult=DialogResult.Cancel };
        int column=0;
        foreach (var button in new[]{fit,reset,apply,cancel})
        {
            button.Dock=DockStyle.Fill;
            button.Margin=new Padding(3,2,3,2);
            footer.Controls.Add(button,column++,0);
        }
        grid.Controls.Add(status,0,5);
        grid.Controls.Add(footer,0,6);
        fit.Click+=(_,_)=>view.Fit();
        reset.Click+=(_,_)=>{ review.Clear(); UpdateState(); FocusNextGroup(); };
        apply.Click+=(_,_)=>Confirm();
        CancelButton=cancel;
        ActiveControl=cancel;
        UpdateState();
    }

    private static string Diameter(FlatArea.Loop r) => "Ø"+ProductMaterial.Mm(2*r.Circle!.Value.Radius);

    private void FocusNextGroup()
    {
        if (contours==null) return;
        int pending=Array.FindIndex(groups,g=>g.Any(review.Pending));
        if (pending>=0) contours.SelectedIndex=pending;
        contours.Focus();
    }

    private string GroupText(int index)
    {
        var group=groups[index];
        var path=CutReview.Root(group[0]);
        string action=group.Any(review.Pending) ? "Выберите обработку" :
            review.Engrave(path) ? "Гравировка" : "Рез по КД";
        return $"№ {index+1} · {action} · X {ProductMaterial.Mm(path.Points.Min(p=>p.X))} " +
            $"Y {ProductMaterial.Mm(path.Points.Min(p=>p.Y))} мм";
    }

    private void UpdateState()
    {
        if (contours!=null)
        {
            contours.BeginUpdate();
            try
            {
                for (int i=0;i<groups.Length;i++)
                {
                    string label=GroupText(i);
                    if (i>=contours.Items.Count) contours.Items.Add(label);
                    else if (!label.Equals(contours.Items[i])) contours.Items[i]=label;
                }
                if (contours.SelectedIndex<0) contours.SelectedIndex=0;
            }
            finally { contours.EndUpdate(); }
        }
        bool cleared=review.Engraved==0 && review.Excluded==0 && review.Confirmed==0;
        apply.Enabled=cleared ? hadSelection : review.Resolved;
        string prefix=review.Resolved ? "Рез · слой 0" : "Остались вложенные контуры";
        SetLiveText(status,prefix+"   ·   Гравировка "+review.Engraved+"   ·   Исключено кромок "+
            review.Excluded+(review.Excluded>0 ? "   ·   Диаметр реза "+review.SelectedSizes+" мм" : ""));
        status.ForeColor=review.Resolved ? Ink : Error;
        view.Invalidate();
    }

    private void Confirm()
    {
        if (review.Engraved==0 && review.Excluded==0 && review.Confirmed==0)
        {
            if (!hadSelection) return;
            Selection=null;
        }
        else
        {
            string text="Сверьте обработку с чертежом. Решение действует для всех экземпляров этой позиции в текущем составе.\n";
            if (review.Confirmed>0) text+=$"\nВложенных контуров на сквозной рез по КД · {review.Confirmed}. Проверьте, что это не гравировка.";
            if (review.Engraved>0) text+=$"\nНа слой {CuttingDxf.EngravingLayer} перейдёт контуров {review.Engraved}. В рез они не попадут.";
            if (review.Excluded>0) text+=$"\nКромки {diameters} мм. Оставить в DXF только {review.SelectedSizes} мм. Исключено кромок {review.Excluded}.";
            if (!ContentDialog.Ask(this,"Подтвердите обработку",text,"Применить",
                new DialogSubject(detail,"Контуры реза",Symbol.Cut))) return;
            try { Selection=review.Confirm(); }
            catch (UserInputException ex) { SetLiveText(status,ex.Message,true); return; }
        }
        DialogResult=DialogResult.OK;
    }

    private sealed class View : Panel
    {
        private readonly CutReview review;
        private readonly Action changed;
        private readonly double cx,cy,w,h;
        private double zoom=1;
        private PointF pan;
        private Point? anchor;
        private Point cursor;
        private bool moving;
        private FlatArea.Loop[] highlighted=Array.Empty<FlatArea.Loop>();
        private double ScaleFactor => zoom*Math.Max(.001,Math.Min((Width-this.Dp(40))/w,(Height-this.Dp(40))/h));
        internal View(CutReview review,Action changed)
        {
            this.review=review;
            this.changed=changed;
            var points=review.Rings.SelectMany(r=>r.Points).ToArray();
            double x=points.Min(p=>p.X), y=points.Min(p=>p.Y);
            w=points.Max(p=>p.X)-x;
            h=points.Max(p=>p.Y)-y;
            cx=x+w/2;
            cy=y+h/2;
            Dock=DockStyle.Fill;
            DoubleBuffered=ResizeRedraw=true;
            BackColor=Surface;
            AccessibleName="Контуры заготовки. Рез сплошной, гравировка штриховая, исключённые кромки точечные";
            Cursor=Cursors.Cross;
        }

        internal void Fit() { zoom=1; pan=PointF.Empty; Invalidate(); }
        internal void Highlight(FlatArea.Loop[] group)
        {
            if (highlighted==group) return;
            highlighted=group;
            Fit();
        }
        private PointF ScreenPoint((double X,double Y) p,double scale) =>
            new((float)((p.X-cx)*scale+Width*.5+pan.X),(float)((cy-p.Y)*scale+Height*.5+pan.Y));
        private Rectangle Box => Rectangle.FromLTRB(Math.Min(anchor!.Value.X,cursor.X),Math.Min(anchor.Value.Y,cursor.Y),
            Math.Max(anchor.Value.X,cursor.X),Math.Max(anchor.Value.Y,cursor.Y));

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using var cut=new Pen(Ink,this.Dp(1));
            using var warning=new Pen(Error,this.Dp(2));
            using var mark=new Pen(Blue,this.Dp(2)) { DashStyle=DashStyle.Dash };
            using var omit=new Pen(Muted,this.Dp(1)) { DashStyle=DashStyle.Dot };
            double scale=ScaleFactor;
            using var highlight=new Pen(Blend(Surface,Accent,.4f),this.Dp(7));
            foreach (var path in highlighted)
            {
                var outline=path.Points.Select(p=>ScreenPoint(p,scale)).ToArray();
                if (outline.Length>=2) g.DrawLines(highlight,outline);
            }
            foreach (var r in review.Rings)
            {
                var pen=review.Engrave(r) ? mark : review.Exclude(r) ? omit :
                    review.Pending(r) ? warning : cut;
                var points=r.Points.Select(p=>ScreenPoint(p,scale)).ToArray();
                if (points.Length>=2) g.DrawLines(pen,points);
            }
            if (anchor.HasValue && !moving) g.DrawRectangle(mark,Box);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (anchor.HasValue) return;
            double next=Math.Max(1,Math.Min(200,zoom*Math.Pow(1.25,e.Delta/120d)));
            float x=e.X-Width*.5f,y=e.Y-Height*.5f;
            pan=next==1 ? PointF.Empty : new PointF(x+(pan.X-x)*(float)(next/zoom),y+(pan.Y-y)*(float)(next/zoom));
            zoom=next;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button is not (MouseButtons.Left or MouseButtons.Right or MouseButtons.Middle)) return;
            Focus();
            Capture=true;
            moving=e.Button!=MouseButtons.Left;
            anchor=cursor=e.Location;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!anchor.HasValue) return;
            if (moving) pan=new PointF(pan.X+e.X-cursor.X,pan.Y+e.Y-cursor.Y);
            cursor=e.Location;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (anchor==null) return;
            cursor=e.Location;
            Rectangle area=Box;
            anchor=null;
            Capture=false;
            if (moving) return;
            double scale=ScaleFactor;
            var paths=review.Rings.Where(review.CanEngrave);
            if (area.Width+area.Height<this.Dp(6))
            {
                double distance=this.Dp(9);
                FlatArea.Loop? nearest=null;
                foreach (var r in paths)
                for (int i=1;i<r.Points.Count;i++)
                {
                    var a=ScreenPoint(r.Points[i-1],scale);
                    var b=ScreenPoint(r.Points[i],scale);
                    double x=b.X-a.X,y=b.Y-a.Y,u=cursor.X-a.X,v=cursor.Y-a.Y;
                    double t=Math.Max(0,Math.Min(1,(x*u+y*v)/Math.Max(.000001,x*x+y*y)));
                    double d=Math.Sqrt((u-t*x)*(u-t*x)+(v-t*y)*(v-t*y));
                    if (d<distance) { distance=d; nearest=r; }
                }
                if (nearest!=null) review.Mark(new[]{nearest},!review.Engrave(nearest));
            }
            else review.Mark(paths.Where(r=>r.Points.All(p=>area.Contains(Point.Round(ScreenPoint(p,scale))))),
                (ModifierKeys&Keys.Shift)==0);
            changed();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture) { anchor=null; Invalidate(); }
            base.OnMouseCaptureChanged(e);
        }
    }
}

internal sealed partial class AssemblyPage
{
    private void ReviewCut(ComponentRow row)
    {
        var data=composition;
        if (data==null || Busy || !row.CanDxf) return;
        var options=OptionsFor(row);
        Run("Проверка контуров реза…",token=>
        {
            var cad=preview.Worker.Connect();
            var source=row.ForBranch(1);
            source.CutChoice=null;
            return cad.PreviewSheet(data,source,options,details:false,useCache:false,token:token);
        },result=>
        {
            if (data!=composition || closeAfter || result.Preview==null) return;
            CutReview review;
            try
            {
                try { review=new CutReview(result.Preview,row.CutChoice); }
                catch (UserInputException) when (row.CutChoice!=null)
                {
                    review=new CutReview(result.Preview);
                    if (!ContentDialog.Ask(this,"Контуры изменились",
                        "Прежнюю обработку применить нельзя. Проверьте новую развёртку. Прежний выбор заменится только после подтверждения.",
                        "Проверить")) return;
                }
            }
            catch (UserInputException ex) { ContentDialog.Fail(this,"Контуры реза",ex); return; }
            using var dialog=new CutReviewDialog(row.Description,review,row.CutChoice!=null);
            if (dialog.ShowDialog(this)!=DialogResult.OK || row.CutChoice?.Key==dialog.Selection?.Key) return;
            if (!ConfirmLayoutChanges("Изменение контуров реза",row)) return;
            corrections.RemoveAll(e=>e.Includes(row));
            row.CutChoice=dialog.Selection;
            preview.SetItem(null,null);
            data.Flats.Forget(row);
            lastLayout=null;
            InvalidateReports();
            results.Remove(row);
            this.review.Remove(row);
            verified.Remove(row);
            operationIssues.Remove(row);
            notices.RemoveAll(i=>i.Item==row);
            errors.RemoveAll(i=>i.Item==row);
            row.PreviewProblem="";
            row.SheetIssues=Array.Empty<ReviewIssue>();
            row.Dimensions="";
            sizeErrors.Remove(row);
            RefreshPartCheck(row);
            ShowDetail(false);
            Message(row.CutChoice?.Description ?? "Восстановлены контуры из модели. Повторите проверку.");
        });
    }
}

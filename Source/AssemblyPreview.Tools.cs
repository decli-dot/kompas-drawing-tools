using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Numerics;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPreview
{
    internal enum Instrument { None, Measure, Base }
    private Instrument tool;

    private void SetTool(Instrument next)
    {
        bool changed=tool!=next;
        tool=next;
        sheet?.ClearMeasure();
        Cursor = !Ready ? Cursors.Default : next == Instrument.None ? Cursors.Hand : Cursors.Cross;
        if (next != Instrument.None) Focus();
        if (changed) LocateButtons();
        AnnounceTool();
        Invalidate();
    }

    private void ChooseEdge(double[]? edge)
    {
        if (sheet==null) return;
        if (sheet.Datum!=edge) sheet.SetDatum(edge);
        showSizes=bends=true;
        ApplySheetTools();
        SetTool(Instrument.None);
        datum.Focus();
        Fit();
    }

    private void AnnounceTool()
    {
        string text = tool == Instrument.None ? item?.Description ?? "" :
            sheet?.ToolCaption(tool) ?? "Дождитесь загрузки развёртки.";
        if (text == AccessibleDescription) return;
        AccessibleDescription = text;
        if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.DescriptionChange, -1);
    }

    internal bool CancelSheetTool()
    {
        if (tool == Instrument.None || !Flat) return false;
        var previous=tool;
        SetTool(Instrument.None);
        (previous==Instrument.Base ? datum : ruler).Focus();
        return true;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && CancelSheetTool()) return true;
        if (Focused && Flat && tool != Instrument.None && sheet != null &&
            keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.Enter)
        {
            if (sheet.SelectSnap(tool, keyData) && keyData == Keys.Enter) PickSheetPoint();
            AnnounceTool();
            Invalidate();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (Flat && sheet != null && !sheet.KeyboardSnap && sheet.Hover(Point.Empty, Area, tool)) Invalidate();
    }

    private bool HandleSheetClick(MouseEventArgs e)
    {
        if (!Flat || sheet == null || !Area.Contains(e.Location)) return false;
        if (e.Button == MouseButtons.Right) { CancelSheetTool(); return true; }
        if (tool == Instrument.None || e.Button != MouseButtons.Left) return false;
        sheet.Hover(e.Location, Area, tool);
        PickSheetPoint();
        return true;
    }

    private void PickSheetPoint()
    {
        if (sheet?.Pick(tool)==true) ChooseEdge(sheet.Datum);
        AnnounceTool();
        Invalidate();
    }

    internal sealed partial class SheetPicture
    {
        private readonly ExportResult source;
        private readonly CuttingDxf.Curve[] curves;
        private Vector2 mapOrigin;
        private float mapScale, mapDpi;
        internal bool Overall = true, Bends = true;
        internal double[]? Datum { get; private set; }

        // Quick choices must be straight outer cut edges parallel to a bend.
        // A slot or the edge of a hole must never become a suggested base.
        internal double[]? StartEdge { get; private set; }
        internal double[]? EndEdge { get; private set; }
        internal bool HorizontalEdges { get; private set; }
        internal string DatumName => Datum==null ? "Ближайший край" :
            Datum==StartEdge ? StartName : Datum==EndEdge ? EndName : "По кромке";
        internal string StartName => HorizontalEdges ? "Сверху" : "Слева";
        internal string EndName => HorizontalEdges ? "Снизу" : "Справа";

        private void FindOuterEdges(double left,double right,double top,double bottom)
        {
            const double epsilon=1e-6;
            bool searchedX=false,searchedY=false;
            foreach (var axis in curves.Where(c=>c.Style==CuttingDxf.Fold && c.Kind=="LINE"))
            {
                var p=axis.Points;
                bool horizontal=Math.Abs(p[1]-p[3])<epsilon;
                if (horizontal ? searchedY : searchedX || Math.Abs(p[0]-p[2])>=epsilon) continue;
                if (horizontal) searchedY=true;
                else searchedX=true;
                int coord=horizontal ? 1 : 0;
                double Length(double[]? e)=>e==null ? 0 : Math.Abs(e[1-coord]-e[3-coord]);
                foreach (var c in curves)
                {
                    if (c.Style!=CuttingDxf.Cut || c.Kind!="LINE") continue;
                    var e=c.Points;
                    if (Math.Abs(e[coord]-e[coord+2])>=epsilon) continue;
                    if (Math.Abs(e[coord]-(horizontal ? top : left))<epsilon && Length(e)>Length(StartEdge)) StartEdge=e;
                    if (Math.Abs(e[coord]-(horizontal ? bottom : right))<epsilon && Length(e)>Length(EndEdge)) EndEdge=e;
                }
                HorizontalEdges=horizontal;
                if (StartEdge!=null || EndEdge!=null) break;
            }
        }

        private void RestoreDatum(double[] edge)
        {
            // Marking and arrows can change the order of the curves. Match
            // both endpoints in the rotated view, never the old curve index.
            bool Same(double[] p,int i,int j)=>Math.Abs(p[i]-edge[j])<1e-6 && Math.Abs(p[i+1]-edge[j+1])<1e-6;
            foreach (var c in curves)
            {
                if (c.Style!=CuttingDxf.Cut || c.Kind!="LINE") continue;
                if (Same(c.Points,0,0) && Same(c.Points,2,2) || Same(c.Points,0,2) && Same(c.Points,2,0))
                {
                    SetDatum(c.Points);
                    break;
                }
            }
        }

        internal SheetPicture Rotate(int quarterTurns)
        {
            var next = new SheetPicture(source, quarterTurns, report, faces) { IssueIndex = IssueIndex };
            var index = Array.FindIndex(curves,c => ReferenceEquals(c.Points,Datum));
            if (index >= 0) next.SetDatum(next.curves[index].Points);
            return next;
        }
        private static CuttingDxf.Curve Turn(CuttingDxf.Curve c, int count)
        {
            if (count == 0) return c;
            var p = (double[])c.Points.Clone();
            int n = c.Kind is "CIRCLE" or "ARC" ? 2 : p.Length;
            for (int j = 0; j < count; j++)
            for (int i = 0; i < n; i += 2) (p[i], p[i+1]) = (p[i+1], -p[i]);
            if (c.Kind == "ARC") { p[3] -= count * 90; p[4] -= count * 90; }
            return new CuttingDxf.Curve(c.Kind, c.Style, p, c.Weights, c.Knots, c.Role, c.EllipseArea);
        }

        internal void SetDatum(double[]? edge)
        {
            Datum = edge;
            dimensions = new SheetDimensions(curves, edge);
        }

        private readonly struct Snap
        {
            internal readonly Vector2 Point;
            internal readonly double[]? Line;
            internal readonly string Label;
            internal Snap(Vector2 point, string label, double[]? line = null) => (Point, Label, Line) = (point, label, line);
        }

        private Snap? cursor, start, finish;
        private Snap[]? keyboardPoints;
        private int keyboardIndex = -1;
        internal bool KeyboardSnap => keyboardIndex >= 0;
        private int hotBend = -1;
        private Vector2 Map(Vector2 p) => mapOrigin + p * mapScale;
        private static Vector2 At(double[] p, int n = 0) => new((float)p[n], -(float)p[n + 1]);
        private static Vector2 Closest(Vector2 point, Vector2 a, Vector2 b)
        {
            var d = b - a;
            float t = Vector2.Dot(point - a, d) / Math.Max(d.LengthSquared(), 1e-14f);
            return a + d * Math.Max(0, Math.Min(1, t));
        }

        internal bool Hover(Point location, Rectangle area, Instrument mode)
        {
            keyboardIndex = -1;
            int old = hotBend;
            var previous = cursor;
            hotBend = -1;
            cursor = null;
            if (mapScale > 0 && area.Contains(location))
            {
                var pt = (new Vector2(location.X, location.Y) - mapOrigin) / mapScale;
                float best = (mode == Instrument.None ? 6 : 11) * mapDpi;
                int bend = -1;
                void Candidate(Vector2 pos, string name, double[]? line = null, int id = -1)
                {
                    float distance = Vector2.Distance(pt, pos) * mapScale;
                    if (line != null && mode == Instrument.Measure) distance += 4 * mapDpi;
                    if (distance > best) return;
                    best = distance;
                    hotBend = id;
                    if (mode != Instrument.None) cursor = new Snap(pos, name, line);
                }
                foreach (var c in curves)
                {
                    if (c.Style == CuttingDxf.Thin) continue;
                    bool fold = c.Style == CuttingDxf.Fold;
                    if (fold) bend++;
                    if (mode == Instrument.None && !fold || mode == Instrument.Base && fold) continue;
                    var p = c.Points;
                    if (c.Kind == "LINE")
                    {
                        var a = At(p);
                        var b = At(p, 2);
                        Candidate(Closest(pt, a, b), fold ? "Ось гиба" : "Кромка", p, fold ? bend : -1);
                        if (mode != Instrument.Measure) continue;
                        Candidate(a, "Конец"); Candidate(b, "Конец"); Candidate((a + b) / 2, "Середина");
                    }
                    else if (mode == Instrument.Measure && c.Kind is "CIRCLE" or "ARC")
                    {
                        var center = At(p);
                        if (c.Kind == "CIRCLE" && pt != center)
                            Candidate(center + Vector2.Normalize(pt - center) * (float)p[2], "Окружность");
                        Candidate(center, "Центр");
                    }
                }
                if (mode == Instrument.Measure && cursor == null) cursor = new Snap(pt, "Точка");
            }
            if (mode == Instrument.None && HasIssue(hotBend) && !CurrentIssue!.Affects(hotBend + 1))
                IssueIndex = firstIssue[hotBend];
            return old != hotBend || cursor.HasValue || previous.HasValue;
        }

        private IEnumerable<Snap> Snaps(Instrument mode)
        {
            var points = new HashSet<Vector2>();
            foreach (var curve in curves)
            {
                if (curve.Style == CuttingDxf.Thin || mode == Instrument.Base && curve.Style != CuttingDxf.Cut) continue;
                var p = curve.Points;
                if (curve.Kind == "LINE")
                {
                    var a = At(p);
                    var b = At(p, 2);
                    if (a == b) continue;
                    var middle = (a + b) / 2;
                    if (mode == Instrument.Measure)
                    {
                        if (points.Add(a)) yield return new Snap(a, "Конец");
                        if (points.Add(b)) yield return new Snap(b, "Конец");
                        if (points.Add(middle)) yield return new Snap(middle, "Середина");
                    }
                    yield return new Snap(middle, curve.Style == CuttingDxf.Fold ? "Ось гиба" : "Кромка", p);
                }
                else if (mode == Instrument.Measure && curve.Kind is "CIRCLE" or "ARC")
                {
                    var center = At(p);
                    yield return new Snap(center, "Центр");
                    bool arc = curve.Kind == "ARC";
                    for (int i = 0; i < (arc ? 2 : 4); i++)
                    {
                        double angle = (arc ? p[i + 3] : 90 * i) * Math.PI / 180;
                        var point = center + new Vector2((float)Math.Cos(angle), -(float)Math.Sin(angle)) * (float)p[2];
                        if (points.Add(point)) yield return new Snap(point, arc ? "Конец дуги" : "Окружность");
                    }
                }
            }
        }

        internal bool SelectSnap(Instrument mode, Keys key)
        {
            keyboardPoints ??= Snaps(mode).ToArray();
            int count = keyboardPoints.Length;
            if (count == 0) return false;
            if (finish != null) start = finish = null;
            bool back = key is Keys.Left or Keys.Up;
            if (key == Keys.Home || keyboardIndex < 0 && !back && key != Keys.End) keyboardIndex = 0;
            else if (key == Keys.End || keyboardIndex < 0) keyboardIndex = count - 1;
            else if (key != Keys.Enter) keyboardIndex = (keyboardIndex + count + (back ? -1 : 1)) % count;
            cursor = keyboardPoints[keyboardIndex];
            hotBend = -1;
            return true;
        }

        internal void ClearMeasure()
        {
            start = finish = cursor = null;
            keyboardPoints = null;
            keyboardIndex = hotBend = -1;
        }
        internal bool Pick(Instrument mode)
        {
            if (cursor is not Snap current) return false;
            if (mode == Instrument.Base && current.Line != null) { SetDatum(current.Line); return true; }
            if (start == null || finish != null) { start = current; finish = null; }
            else finish = current;
            return false;
        }

        private (Vector2 A, Vector2 B)? Measurement()
        {
            if (start is not Snap a || (finish ?? cursor) is not Snap b) return null;
            Vector2 x = a.Point, y = b.Point;
            if (a.Line != null && b.Line != null)
            {
                var u = At(a.Line); var v = At(a.Line,2);
                var p = At(b.Line); var q = At(b.Line,2);
                float Cross(Vector2 l,Vector2 r) => l.X*r.Y-l.Y*r.X;
                float d = Cross(v-u,q-p);
                if (Math.Abs(d)>1e-8)
                {
                    float t = Cross(p-u,q-p)/d, s = Cross(p-u,v-u)/d;
                    if (t>=0 && t<=1 && s>=0 && s<=1)
                        return (u+t*(v-u),u+t*(v-u));
                }
                var projection = Closest(x,p,q);
                return new[] { (x,projection), (u,Closest(u,p,q)), (v,Closest(v,p,q)),
                    (Closest(p,u,v),p), (Closest(q,u,v),q) }.OrderBy(pair=>Vector2.DistanceSquared(pair.Item1,pair.Item2)).First();
            }
            if (a.Line != null) x = Closest(y, At(a.Line), At(a.Line, 2));
            if (b.Line != null) y = Closest(x, At(b.Line), At(b.Line, 2));
            return (x, y);
        }

        internal string? ToolCaption(Instrument tool)
        {
            const string keys = "Стрелки · Enter — выбор · Esc — выход";
            string selection = KeyboardSnap && cursor is Snap snap ?
                $"{snap.Label} {keyboardIndex+1}/{keyboardPoints!.Length} · X {ProductMaterial.Dimension(snap.Point.X)} · Y {ProductMaterial.Dimension(-snap.Point.Y)}" :
                cursor?.Label ?? "";
            if (tool == Instrument.Base) return (keyboardPoints?.Length == 0 ? "Нет прямых кромок" :
                selection.Length == 0 ? "Укажите прямую кромку" : selection) + "\n" + keys;
            if (tool == Instrument.Measure)
            {
                if (Measurement() is { } pair)
                {
                    var d = Vector2.Abs(pair.A - pair.B);
                    return $"{ProductMaterial.Dimension(d.Length())} мм · ΔX {ProductMaterial.Dimension(d.X)} · ΔY {ProductMaterial.Dimension(d.Y)}\n" +
                        (finish == null ? selection : "Новая пара — щелчок или стрелки · Esc — выход");
                }
                return (selection.Length == 0 ? "Выберите две точки, кромки или центры" : selection) + "\n" + keys;
            }
            if (hotBend >= 0 && report?.Locations[hotBend] is { } b)
            {
                string caption = $"Гиб {hotBend+1} · {b.Direction} {b.Angle}° · R {Radius(b)} мм";
                return report.RollDiameters[hotBend] is double d
                    ? caption + $"\nВальцовка · внутренний Ø{ProductMaterial.Mm(d)} мм" : caption;
            }
            return null;
        }

        internal static string Radius(KompasAssembly.BendLocation b) =>
            b.InnerRadius is double r ? ProductMaterial.Mm(r) : "н/д";

        // Slide the printed number along its own axis so the white background
        // of a nearby number does not erase it.
        internal static Vector2 BendTag(Vector2 a,Vector2 b,SizeF size,float dpi,List<RectangleF> placed)
        {
            float width=size.Width+6*dpi, height=size.Height+4*dpi;
            var anchor=Vector2.Lerp(a,b,.3f);
            RectangleF Box(Vector2 p) => new(p.X-width/2,p.Y-height/2,width,height);
            var box=Box(anchor);
            if(placed.Any(r=>r.IntersectsWith(box)))
            {
                float length=Vector2.Distance(a,b);
                float step=Math.Max(1,Math.Min(width,height)/2);
                var direction=(b-a)/Math.Max(1,length);
                for(float shift=step;shift<length*.66f;shift+=step)
                {
                    var candidate=Box(anchor+direction*shift);
                    if(placed.Any(r=>r.IntersectsWith(candidate)))
                    {
                        if(shift>=length*.26f) continue;
                        candidate=Box(anchor-direction*shift);
                        if(placed.Any(r=>r.IntersectsWith(candidate))) continue;
                    }
                    box=candidate;
                    break;
                }
            }
            placed.Add(box);
            return new Vector2(box.X+width/2,box.Y+height/2);
        }

        private void DrawTools(Graphics g, Rectangle area, float dpi, bool printing)
        {
            using var highlight = new Pen(Color.FromArgb(229, 88, 26), 2.6f * dpi);
            using var fill = new SolidBrush(printing ? Color.White : Subtle);
            using var ink = new SolidBrush(printing ? Color.FromArgb(19, 75, 110) : Ink);
            void Line(Vector2 a, Vector2 b)
            {
                var x = Map(a); var y = Map(b);
                g.DrawLine(highlight, x.X, x.Y, y.X, y.Y);
            }
            void Spot(Vector2 p)
            {
                var x = Map(p);
                g.DrawEllipse(highlight, x.X - 4*dpi, x.Y - 4*dpi, 8*dpi, 8*dpi);
            }
            var tagFont=printing ? Small : ScaledFont(Small,(int)Math.Round(dpi*96));
            void Tag(string text, Vector2 center)
            {
                var size = g.MeasureString(text, tagFont);
                var pt = new PointF(center.X - size.Width/2, center.Y - size.Height/2);
                g.FillRectangle(fill, pt.X, pt.Y, size.Width, size.Height);
                g.DrawString(text, tagFont, ink, pt);
            }
            if (Datum != null) Line(At(Datum), At(Datum, 2));
            if (cursor?.Line is double[] edge) Line(At(edge), At(edge, 2));
            if (cursor is Snap c && finish == null) Spot(c.Point);
            if (start is Snap s && finish == null) Spot(s.Point);
            if (Measurement() is { } m)
            {
                Line(m.A, m.B); Spot(m.A); Spot(m.B);
                Tag(ProductMaterial.Dimension(Vector2.Distance(m.A, m.B)) + " мм", Map((m.A+m.B)/2) - new Vector2(0, 14*dpi));
            }
            var tags = printing ? new List<RectangleF>() : null;
            int index = 0;
            foreach (var curve in curves.Where(c => c.Style == CuttingDxf.Fold))
            {
                var a = At(curve.Points); var b = At(curve.Points, 2);
                if (printing)
                {
                    bool narrow = Math.Min(bounds.Width,bounds.Height)*mapScale < 95*dpi;
                    string number="Г"+(index+1);
                    Vector2 anchor;
                    if (narrow && Vector2.Distance(a,b)*mapScale > 130*dpi)
                    {
                        Vector2 start = Map(a), end = Map(b);
                        if (start.X+start.Y > end.X+end.Y) (start,end)=(end,start);
                        anchor = Vector2.Lerp(start,end,.15f+.7f*(index+1)/(source.Bends.Count+1));
                        // Put numbers outside the entire strip and its overall
                        // dimension, including for bends close to its centre.
                        var middle = Map(Center(bounds));
                        var label = anchor;
                        if (Math.Abs(end.X-start.X)>Math.Abs(end.Y-start.Y))
                            label.Y=middle.Y + (anchor.Y < middle.Y ? -1 : 1)*(bounds.Height*mapScale/2+59*dpi);
                        else
                            label.X=middle.X + (anchor.X < middle.X ? -1 : 1)*(bounds.Width*mapScale/2+59*dpi);
                        using var guide = new Pen(Color.SteelBlue,dpi);
                        g.DrawLine(guide,anchor.X,anchor.Y,label.X,label.Y);
                        g.FillEllipse(ink,anchor.X-2*dpi,anchor.Y-2*dpi,4*dpi,4*dpi);
                        anchor=label;
                    }
                    else anchor=BendTag(Map(a),Map(b),g.MeasureString(number,tagFont),dpi,tags!);
                    Tag(number,anchor);
                }
                else if (hotBend == index && cursor == null)
                {
                    if (!HasIssue(index)) Line(a, b);
                    if (source.Solid != null && report?.Locations[index] is { } location)
                    {
                        int side = (int)Math.Min(186*dpi, Math.Min(area.Width*.44, area.Height*.45));
                        if (side > 48)
                        {
                            bool left = Map((a+b)/2).X > area.Left + area.Width/2;
                            var first = Map(new Vector2(bounds.Left, bounds.Top));
                            var last = Map(new Vector2(bounds.Right, bounds.Bottom));
                            float beside = left ? first.X - area.Left : area.Right - last.X;
                            int free = (int)(Math.Max(beside, first.Y - area.Top) - 12*dpi);
                            if (free >= 68*dpi) side=Math.Min(side,free);
                            var rect = new Rectangle(left ? area.Left : area.Right-side, area.Top, side, side);
                            DrawSolid(g, rect, source.Solid, location, dpi, HasIssue(index));
                        }
                    }
                }
                index++;
            }
        }

        internal static void DrawSolid(Graphics g, Rectangle area, PreviewMesh mesh, KompasAssembly.BendLocation? focus,
            float dpi, bool hasIssue = false)
        {
            var view = MeshRenderer.InitialView(mesh);
            var (pivot, span) = MeshRenderer.Fit(mesh, view);
            if (area.Width > area.Height)
            {
                // Rotate the projection in its plane for long channels. Keep
                // the original attitude if the extra space would be negligible.
                var original = view;
                float Scale(Vector2 size) => Math.Min(area.Width/size.X, area.Height/size.Y);
                float best = Scale(span)*1.12f;
                for (int i=-5;i<=6;i++)
                {
                    if (i==0) continue;
                    var candidate = original * Matrix4x4.CreateRotationZ(i*(float)Math.PI/12);
                    var fit = MeshRenderer.Fit(mesh,candidate);
                    if (Scale(fit.Span)<=best) continue;
                    best = Scale(fit.Span);
                    view = candidate;
                    (pivot,span)=fit;
                }
            }
            using var image = MeshRenderer.Draw(mesh, area.Size, view, pivot, span, Vector2.Zero, 1, Color.White, false);
            g.DrawImage(image, area);
            if (focus == null) return;
            float scale = .91f * Math.Min(area.Width / span.X, area.Height / span.Y);
            PointF Project(Vector3 p)
            {
                var xy = Vector3.Transform(p - pivot, view);
                return new PointF(area.X + area.Width/2 + xy.X*scale, area.Y + area.Height/2 - xy.Y*scale);
            }
            using var mark = new Pen(hasIssue ? BendError : Color.OrangeRed, 4*dpi);
            g.DrawLine(mark, Project(focus.From), Project(focus.To));
        }
    }
}

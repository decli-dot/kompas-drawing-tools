using System;
using System.Drawing;
using System.Linq;
using System.Numerics;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPreview
{
    private readonly CommandButton ruler = new("Линейка");
    private readonly CommandButton viewTools = new("Вид ▾");
    private readonly ContextMenuStrip tools = new() { Renderer = new ChoiceMenuRenderer() };
    internal enum Instrument { None, Measure, Base }
    private Instrument tool;
    private bool overall = true, bends = true, holes;
    private int turns;
    private ExportOptions? previewOverride;
    private ExportOptions PreviewOptions => Flat ? previewOverride ?? sheetOptions : sheetOptions;

    private void ConfigureSheetTools()
    {
        Controls.Add(ruler);
        Controls.Add(viewTools);
        Disposed += (_, _) => tools.Dispose();
        ruler.Click += (_, _) => SetTool(tool == Instrument.Measure ? Instrument.None : Instrument.Measure);
        viewTools.Click += (_, _) =>
        {
            tools.Items.Clear();
            void Add(string label, bool active, Action change)
            {
                var entry = new ToolStripMenuItem(label) { Checked = active };
                entry.Click += (_, _) => change();
                tools.Items.Add(entry);
            }
            void Layer(Action change)
            {
                change();
                ApplySheetTools();
                showDimensions.Checked = true;
                Redraw();
            }
            void Annotation(ExportOptions option)
            {
                previewOverride = AssemblyPage.SetAnnotation(PreviewOptions,option,!AssemblyPage.EnabledFor(PreviewOptions,option));
                sheet = null;
                SetTool(Instrument.None);
                turns = 0;
                SwitchPreview();
            }
            Add("Повернуть на 90°", false, () =>
            {
                if (sheet == null) return;
                turns = (turns + 1) % 4;
                sheet = sheet.Rotate(turns);
                ApplySheetTools();
                Fit();
            });
            Add("Выбрать базу по кромке", tool == Instrument.Base, () => SetTool(Instrument.Base));
            Add("Ближайший край", sheet?.Datum == null, () => { sheet?.SetDatum(null); SetTool(Instrument.None); Fit(); });
            tools.Items.Add(new ToolStripSeparator());
            Add("Габаритные размеры", overall, () => Layer(() => overall = !overall));
            Add("Размеры гибов", bends, () => Layer(() => bends = !bends));
            Add("Диаметры отверстий", holes, () => Layer(() => holes = !holes));
            tools.Items.Add(new ToolStripSeparator());
            if (item!=null && item.AvailableOptions.HasFlag(ExportOptions.BendAngles))
            {
                Add("Стрелки и углы гиба", PreviewOptions.HasFlag(ExportOptions.BendAngles), () => Annotation(ExportOptions.BendAngles));
                Add("Подписывать также 90°", PreviewOptions.HasFlag(ExportOptions.RightAngles), () => Annotation(ExportOptions.RightAngles));
            }
            if (item!=null && item.AvailableOptions.HasFlag(ExportOptions.HideChamferLines))
                Add("Линии фасок", AssemblyPage.EnabledFor(PreviewOptions,ExportOptions.HideChamferLines),
                    () => Annotation(ExportOptions.HideChamferLines));
            Add("Маркировка в предпросмотре", PreviewOptions.HasFlag(ExportOptions.Mark), () => Annotation(ExportOptions.Mark));
            if (previewOverride.HasValue)
                Add("Как при выгрузке", false, () => { sheet = null; ResetSheetTools(); SwitchPreview(); });
            tools.Show(viewTools, 0, viewTools.Height);
        };
    }

    private void LocateSheetTools()
    {
        viewTools.Visible = ruler.Visible = Flat;
        if (!Flat) return;
        bool stack = Width < Px(342);
        int buttons = Math.Min(Width - Px(8), Px(153));
        int w = Math.Min(Width - (stack ? Px(4) : buttons + Px(12)), Px(192));
        int x = (Width - (stack ? w : w + buttons + Px(8))) / 2;
        int y = Area.Top - DimensionRowHeight - Px(2);
        showDimensions.Font = this.UiFont(w < Px(185) ? Small : Body);
        showDimensions.SetBounds(x, y, w, Px(28));
        x = stack ? (Width - buttons) / 2 : x + w + Px(8);
        if (stack) y += Px(31);
        ruler.Font = viewTools.Font = this.UiFont(Small);
        ruler.SetBounds(x, y, buttons * 55 / 100, Px(28));
        viewTools.SetBounds(ruler.Right + Px(3), y, buttons - ruler.Width - Px(3), Px(28));
    }

    private void ApplySheetTools()
    {
        if (sheet == null) return;
        sheet.Overall = overall;
        sheet.Bends = bends;
        sheet.Holes = holes;
    }

    private void ResetSheetTools()
    {
        turns = 0;
        previewOverride = null;
        SetTool(Instrument.None);
    }

    private void SetTool(Instrument next)
    {
        tool = next;
        ruler.CurrentTab = next == Instrument.Measure;
        sheet?.ClearMeasure();
        Cursor = next == Instrument.None ? Cursors.Hand : Cursors.Cross;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (Flat && sheet != null && sheet.Hover(Point.Empty, Area, tool)) Invalidate();
    }

    private bool HandleSheetClick(MouseEventArgs e)
    {
        if (!Flat || sheet == null || !Area.Contains(e.Location)) return false;
        if (e.Button == MouseButtons.Right) { SetTool(Instrument.None); return true; }
        if (tool == Instrument.None || e.Button != MouseButtons.Left) return false;
        sheet.Hover(e.Location, Area, tool);
        if (sheet.Pick(tool))
        {
            showDimensions.Checked = true;
            bends = true;
            ApplySheetTools();
            SetTool(Instrument.None);
            Fit();
        }
        Invalidate();
        return true;
    }

    internal sealed partial class SheetPicture
    {
        private readonly ExportResult source;
        private readonly CuttingDxf.Curve[] curves;
        private Vector2 mapOrigin;
        private float mapScale, mapDpi;
        internal bool Overall = true, Bends = true, Holes;
        internal double[]? Datum { get; private set; }

        internal SheetPicture Rotate(int quarterTurns)
        {
            var next = new SheetPicture(source, quarterTurns, report) { IssueIndex = IssueIndex };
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
                        Candidate(center, "Центр · Ø" + ProductMaterial.Dimension(p[2] * 2));
                    }
                }
                if (mode == Instrument.Measure && cursor == null) cursor = new Snap(pt, "Точка");
            }
            if (mode == Instrument.None && HasIssue(hotBend) && !CurrentIssue!.Affects(hotBend + 1))
                IssueIndex = firstIssue[hotBend];
            return old != hotBend || cursor.HasValue || previous.HasValue;
        }

        internal void ClearMeasure() { start = finish = cursor = null; hotBend = -1; }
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
            if (tool == Instrument.Base) return "Укажите прямую кромку. ПКМ — отмена";
            if (tool == Instrument.Measure)
            {
                if (Measurement() is { } pair)
                {
                    var d = Vector2.Abs(pair.A - pair.B);
                    return $"{ProductMaterial.Dimension(d.Length())} мм · ΔX {ProductMaterial.Dimension(d.X)} · ΔY {ProductMaterial.Dimension(d.Y)}\n" +
                        (finish == null ? cursor?.Label : "Новая пара — щелчок · ПКМ — выход");
                }
                return (cursor?.Label ?? "Линейка") + "\nВыберите две точки, кромки или центры";
            }
            if (hotBend >= 0 && report?.Locations[hotBend] is { } b)
            {
                string caption = $"Гиб {hotBend+1} · {b.Direction} {b.Angle}° · R {Radius(b)} мм";
                return report.RollDiameters[hotBend] is double d
                    ? caption + $"\nВальцовка · внутренний Ø{ProductMaterial.Mm(d)} мм" : caption;
            }
            return Datum != null ? "Выбрана базовая кромка · Сброс через «Вид»" : null;
        }

        internal static string Radius(KompasAssembly.BendLocation b) =>
            b.InnerRadius is double r ? ProductMaterial.Mm(r) : "н/д";

        private void DrawTools(Graphics g, Rectangle area, float dpi, bool dimensionsVisible, bool printing)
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
            void Tag(string text, Vector2 center)
            {
                var size = g.MeasureString(text, Small);
                var pt = new PointF(center.X - size.Width/2, center.Y - size.Height/2);
                g.FillRectangle(fill, pt.X, pt.Y, size.Width, size.Height);
                g.DrawString(text, Small, ink, pt);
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
            if (Holes && dimensionsVisible)
            {
                var occupied = new System.Collections.Generic.List<RectangleF>();
                using var leader = new Pen(Muted,dpi);
                // Keep a small hole visible even when its diameter is shorter
                // than the text. Prefer a free space inside the blank.
                var first = Map(new Vector2(bounds.Left,bounds.Top));
                var last = Map(new Vector2(bounds.Right,bounds.Bottom));
                var limits = RectangleF.Intersect(area,RectangleF.FromLTRB(first.X,first.Y,last.X,last.Y));
                bool Clear(RectangleF rect)
                {
                    if (!limits.Contains(rect) || occupied.Any(x=>x.IntersectsWith(rect))) return false;
                    foreach (var stroke in strokes)
                    for (int j=1;j<stroke.Points.Length;j++)
                    {
                        var a = Map(new Vector2(stroke.Points[j-1].X,stroke.Points[j-1].Y));
                        var b = Map(new Vector2(stroke.Points[j].X,stroke.Points[j].Y));
                        if (Math.Min(a.X,b.X) <= rect.Right && Math.Max(a.X,b.X) >= rect.Left &&
                            Math.Min(a.Y,b.Y) <= rect.Bottom && Math.Max(a.Y,b.Y) >= rect.Top) return false;
                    }
                    return true;
                }
                foreach (var circle in curves.Where(d => d.Kind == "CIRCLE"))
                {
                    var p = circle.Points;
                    var center = Map(At(p));
                    if (!area.Contains(Point.Round(new PointF(center.X, center.Y)))) continue;
                    string text = "Ø" + ProductMaterial.Dimension(p[2]*2);
                    var size = g.MeasureString(text, Small);
                    var label = new RectangleF(center.X-size.Width/2,center.Y-size.Height/2,size.Width,size.Height);
                    label.Inflate(1.5f*dpi,1.5f*dpi);
                    float radius = (float)p[2]*mapScale;
                    if (radius > new Vector2(label.Width,label.Height).Length()/2 && Clear(label))
                    {
                        occupied.Add(label);
                        Tag(text,center);
                        continue;
                    }
                    foreach (var direction in new[]{Vector2.UnitY,-Vector2.UnitY,Vector2.UnitX,-Vector2.UnitX})
                    {
                        float offset = (direction.X==0 ? label.Height : label.Width)/2;
                        var delta = direction*(radius+8*dpi+offset);
                        var box = label;
                        box.Offset(delta.X,delta.Y);
                        if (!Clear(box)) continue;
                        var a = center + direction*radius;
                        var b = a + direction*8*dpi;
                        g.DrawLine(leader,a.X,a.Y,b.X,b.Y);
                        occupied.Add(box);
                        Tag(text,center+delta);
                        break;
                    }
                }
            }
            int index = 0;
            foreach (var curve in curves.Where(c => c.Style == CuttingDxf.Fold))
            {
                var a = At(curve.Points); var b = At(curve.Points, 2);
                if (printing)
                {
                    bool narrow = Math.Min(bounds.Width,bounds.Height)*mapScale < 95*dpi;
                    var anchor = Map(a + .3f*(b-a));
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
                    Tag("Г" + (index+1), anchor);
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

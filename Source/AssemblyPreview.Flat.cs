using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Numerics;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPreview
{
    private readonly CommandButton showModel = new("Модель");
    private readonly CommandButton showSheet = new("Развёртка");
    private readonly CommandButton locate = new("К надписи", style: CommandStyle.Quiet);
    private bool preferSheet;
    private SheetPicture? sheet;
    private ExportOptions sheetOptions;
    internal bool Flat => preferSheet && item?.CanDxf == true;
    internal event Action<ComponentRow, ReviewIssue>? SheetStatus;
    internal event Action<ComponentRow, bool>? SheetLayersReady;

    private void ConfigureSheet()
    {
        Controls.Add(showModel);
        Controls.Add(showSheet);
        Controls.Add(locate);
        Controls.Add(afterTube);
        Controls.Add(diffTube);
        ConfigureBendNotice();
        ConfigureSheetTools();
        afterTube.Click += (_, _) => SelectTube(1);
        diffTube.Click += (_, _) => SelectTube(2);
        showModel.Click += (_, _) =>
        {
            if (TubeMode != 0) SelectTube(0);
            else if (Flat) { preferSheet = false; SetTool(Instrument.None); SwitchPreview(); }
        };
        showSheet.Click += (_, _) =>
        {
            if (Flat && Ready) return;
            // Re-enter through the model/version checks even when this row stayed selected.
            sheet = null;
            preferSheet = true;
            SwitchPreview();
        };
        locate.Click += (_, _) =>
        {
            if (sheet == null || !Flat) return;
            (zoom, pan) = sheet.FocusLabel(Area, PreviewScale, DimensionsVisible);
            Redraw();
        };
    }

    private void SwitchPreview(bool keepView=false)
    {
        Cancel();
        Capture = false;
        note = "";
        attempted = false;
        if (!keepView) ResetView();
        Schedule();
    }

    private void LocateSheetButtons()
    {
        bool available = item?.CanDxf == true;
        showSheet.Visible = available;
        showModel.Visible = available || item?.CanIges == true;
        LocateTubeButtons();
        LocateSheetTools();
        if (available && !Flat)
        {
            int width=Math.Min(Width-Px(12),Px(399));
            int x=(Width-width)/2;
            PlaceTabs(x,Area.Top-Px(35),width,Px(30));
        }
    }

    // Model-space curves are sampled once on the STA worker. The view transform
    // only converts millimetres to pixels and flips Y for the screen.
    internal sealed partial class SheetPicture
    {
        private readonly List<(int Style, bool Marking, bool Angle, bool Chamfer, PointF[] Points)> strokes = new();
        private readonly PointF[][] faces;
        private readonly int rotation;
        private SheetDimensions dimensions;
        private readonly RectangleF bounds, label;
        internal bool HasLabel => label.Width > 0;
        internal readonly bool HasFolds;
        internal bool HasChamfers => source.Preview!.HasChamferLines;
        internal bool ShowChamfers=true;
        internal readonly string Caption, Warning;

        internal SheetPicture(ExportResult result, ComponentRow row, int turn=0, double[]? datum=null)
            : this(result, turn, result.BendReport(row))
        {
            if (datum!=null) RestoreDatum(datum);
        }

        internal SheetPicture(ExportResult result, int turn = 0) : this(result, turn, null) { }

        private SheetPicture(ExportResult result, int turn, BendRules.Report? report, PointF[][]? cachedFaces=null)
        {
            var flat = result.Preview!;
            source = result;
            this.report = report;
            rotation=turn;
            faces=cachedFaces ?? (report==null ? null : FlatArea.Trace(flat)?.Where(r=>r.Path.Points.Count>2)
                .Select(r=>r.Path.Points.Select(p=>new PointF((float)p.X,(float)-p.Y)).ToArray()).ToArray())
                ?? Array.Empty<PointF[]>();
            firstIssue = report == null ? Array.Empty<int>() : Enumerable.Range(1, report.Locations.Length)
                .Select(number => Array.FindIndex(report.Issues, issue => issue.Affects(number))).ToArray();
            curves = flat.Geometry.Select(c => Turn(c, turn)).ToArray();
            dimensions = new SheetDimensions(curves, null);
            HasFolds=result.HasFolds==true;
            double left=double.MaxValue, bottom=left, right=double.MinValue, top=right;
            foreach (var c in curves)
            {
                // Use the cut alone for datum choices. Annotation strokes can
                // extend beyond it and PointF loses precision on long sheets.
                var points = SheetLayout.Sample(c).Select(p =>
                {
                    if (HasFolds && c.Style==CuttingDxf.Cut)
                    {
                        left=Math.Min(left,p.X); right=Math.Max(right,p.X);
                        bottom=Math.Min(bottom,p.Y); top=Math.Max(top,p.Y);
                    }
                    return new PointF((float)p.X,(float)-p.Y);
                }).ToArray();
                if (points.Length > 1) strokes.Add((c.Style,c.Marking,c.Style==CuttingDxf.Thin && c.Role==CuttingDxf.Detail.None,c.Chamfer,points));
            }
            RectangleF Range(bool marks)
            {
                float x = float.MaxValue, y = x, u = float.MinValue, v = u;
                foreach (var stroke in strokes)
                {
                    if (marks && !stroke.Marking) continue;
                    foreach (var p in stroke.Points)
                    {
                        x = Math.Min(x, p.X); y = Math.Min(y, p.Y);
                        u = Math.Max(u, p.X); v = Math.Max(v, p.Y);
                    }
                }
                return u > x && v > y ? RectangleF.FromLTRB(x, y, u, v) : RectangleF.Empty;
            }
            bounds = Range(false);
            label = Range(true);
            if (bounds.IsEmpty) throw new UserInputException("Нет геометрии для предпросмотра.");
            if (HasFolds) FindOuterEdges(left,right,top,bottom);
            Warning = string.Join(" · ", result.Warnings);
            var info = result.Notes.FirstOrDefault(n => n.StartsWith("Маркировка", StringComparison.Ordinal));
            Caption = result.Dimensions + " мм";
            if (HasFolds) Caption += "  ·  Гибов " + strokes.Count(s => s.Style == CuttingDxf.Fold);
            if (Warning.Length > 0) Caption += "\n" + Warning;
            else
            {
                if (info != null) Caption += "\n" + string.Join(" · ", info.Split('·').Take(3).Select(s => s.Trim()));
                Caption += "\nСКМ — сдвиг · Колесо — масштаб";
            }
        }

        private static Vector2 Center(RectangleF r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);
        internal (float Zoom, Vector2 Pan) FocusLabel(Rectangle area, float dpi, bool showDimensions)
        {
            float fit = Scale(area, dpi, showDimensions);
            float amount = Math.Min(500, .85f * Math.Min(area.Width / label.Width, area.Height / label.Height) / fit);
            return (amount, (Center(bounds) - Center(label)) * (fit * amount));
        }

        internal void Draw(Graphics g, Rectangle area, float zoom, Vector2 pan, float dpi, bool showDimensions, bool printing = false)
        {
            ReducedDimensions=false;
            float scale = Scale(area, dpi, showDimensions, printing) * zoom;
            var origin = Center(area) + pan - Center(bounds) * scale;
            mapOrigin = origin;
            mapScale = scale;
            mapDpi = dpi;
            var state = g.Save();
            g.SetClip(area, CombineMode.Intersect);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var cut = new Pen(printing ? Color.FromArgb(26, 56, 77) : Blue, 1.6f * dpi);
            Color fold=SystemInformation.HighContrast ? Ink : Blend(Positive,Tube,.5f);
            using var bend = new Pen(printing ? Color.SteelBlue : fold, dpi) { DashPattern = new float[] { 10, 4, 2, 4, 2, 4 } };
            using var angle = new Pen(printing ? Color.Black : fold, dpi);
            using var problem = new Pen(BendError, 2 * dpi) { DashPattern = new float[] { 6, 2, 1, 2, 1, 2 } };
            using var selected = new Pen(Color.FromArgb(65, BendError), 7 * dpi);
            using var thin = new Pen(printing ? Color.Black : Ink, dpi);
            using var mark = new Pen(printing ? Color.Black : Blend(Accent, Ink, .60f), dpi);
            using var matrix = new Matrix(scale, 0, 0, scale, origin.X, origin.Y);
            if (!printing && faces.Length!=0 && !SystemInformation.HighContrast)
            {
                // Alternate fill keeps all internal cutouts visible. Rotation
                // reuses the original closed rings, including arcs and slots.
                using var path=new GraphicsPath(FillMode.Alternate);
                foreach (var face in faces) path.AddPolygon(face);
                using var transform=matrix.Clone();
                transform.Rotate(90*rotation,MatrixOrder.Prepend);
                path.Transform(transform);
                using var tint=new SolidBrush(Blend(Subtle,Blue,.14f));
                g.FillPath(tint,path);
            }
            int index = -1;
            foreach (var stroke in strokes)
            {
                if (stroke.Chamfer && !ShowChamfers) continue;
                var points = (PointF[])stroke.Points.Clone();
                matrix.TransformPoints(points);
                if (stroke.Style == CuttingDxf.Fold) index++;
                if (!printing && stroke.Style == CuttingDxf.Fold && HasIssue(index))
                {
                    if (CurrentIssue!.Affects(index + 1)) g.DrawLines(selected, points);
                    g.DrawLines(problem, points);
                }
                else g.DrawLines(stroke.Style == CuttingDxf.Cut ? cut : stroke.Style == CuttingDxf.Fold ? bend :
                    stroke.Marking ? mark : stroke.Angle ? angle : thin, points);
            }
            if (showDimensions && !printing) DrawDimensions(g, area, scale, pan, dpi, false);
            DrawTools(g, area, dpi, printing);
            if (showDimensions && printing) DrawDimensions(g, area, scale, pan, dpi, true);
            g.Restore(state);
        }
    }
}

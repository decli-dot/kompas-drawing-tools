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
    private readonly OptionCheck showDimensions = new("Показывать размеры") { Checked = true, Dock = DockStyle.None };
    private int DimensionRowHeight => !Flat ? 0 : this.Dp(Width < this.Dp(342) ? 62 : 32);
    private bool preferSheet;
    private SheetPicture? sheet;
    private ExportOptions sheetOptions;
    internal bool Flat => preferSheet && item?.CanDxf == true;
    internal event Action<ComponentRow, string>? SheetStatus;

    private void ConfigureSheet()
    {
        Controls.Add(showModel);
        Controls.Add(showSheet);
        Controls.Add(locate);
        Controls.Add(showDimensions);
        Controls.Add(afterTube);
        Controls.Add(diffTube);
        ConfigureSheetTools();
        afterTube.Click += (_, _) => SelectTube(1);
        diffTube.Click += (_, _) => SelectTube(2);
        showDimensions.CheckedChanged += (_, _) =>
        {
            // Fit the whole blank to the available space, but keep a manually
            // zoomed or panned view at the same scale and position.
            var area = Area;
            if (Flat && sheet != null && (zoom != 1 || pan != Vector2.Zero) && area.Width > 0 && area.Height > 0)
            {
                float dpi = DeviceDpi / 96f;
                bool visible = showDimensions.Checked;
                zoom *= sheet.Scale(area, dpi, !visible) / sheet.Scale(area, dpi, visible);
            }
            Invalidate();
        };
        showModel.Click += (_, _) =>
        {
            if (TubeMode != 0) SelectTube(0);
            else if (Flat) { preferSheet = false; SwitchPreview(); }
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
            (zoom, pan) = sheet.FocusLabel(Area, DeviceDpi / 96f, showDimensions.Checked);
            Redraw();
        };
    }

    private void SwitchPreview()
    {
        Cancel();
        Capture = false;
        note = "";
        attempted = false;
        ResetView();
        Schedule();
    }

    private void LocateSheetButtons()
    {
        bool available = item?.CanDxf == true;
        showSheet.Visible = available;
        showModel.Visible = available || item?.CanIges == true;
        showDimensions.Visible = Flat;
        LocateTubeButtons();
        LocateSheetTools();
        locate.Visible = Flat && sheet?.HasLabel == true && Width >= this.Dp(285);
        if (!available) return;
        int top = Area.Top - this.Dp(35) - DimensionRowHeight;
        showModel.Style = Flat ? CommandStyle.Standard : CommandStyle.Accent;
        showSheet.Style = Flat ? CommandStyle.Accent : CommandStyle.Standard;
        int width = Math.Min(Width - this.Dp(12), this.Dp(399));
        int labelWidth = locate.Visible ? this.Dp(94) : 0;
        int first = Math.Max(1, (width - labelWidth) * 42 / 100);
        showModel.Font = showSheet.Font = width < this.Dp(190) ? Small : Body;
        int left = (Width - width) / 2;
        showModel.SetBounds(left, top, first, this.Dp(30));
        showSheet.SetBounds(showModel.Right + this.Dp(2), top, Math.Max(1, width - first - labelWidth - this.Dp(2)), this.Dp(30));
        locate.SetBounds(showSheet.Right, top, labelWidth, this.Dp(30));
    }

    // Model-space curves are sampled once on the STA worker. The view transform
    // only converts millimetres to pixels and flips Y for the screen.
    internal sealed partial class SheetPicture
    {
        private readonly List<(int Style, bool Marking, PointF[] Points)> strokes = new();
        private SheetDimensions dimensions;
        private readonly RectangleF bounds, label;
        internal bool HasLabel => label.Width > 0;
        internal readonly string Caption, CompactCaption, Warning;

        internal SheetPicture(ExportResult result, int turn = 0)
        {
            var flat = result.Preview!;
            source = result;
            curves = flat.Geometry.Select(c => Turn(c, turn)).ToArray();
            dimensions = new SheetDimensions(curves, null);
            foreach (var c in curves)
            {
                var points = SheetLayout.Sample(c).Select(p => new PointF((float)p.X, (float)-p.Y)).ToArray();
                if (points.Length > 1) strokes.Add((c.Style, c.Marking, points));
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
            Warning = string.Join(" · ", result.Warnings);
            var info = result.Notes.FirstOrDefault(n => n.StartsWith("Маркировка", StringComparison.Ordinal));
            string bends = "Гибов " + strokes.Count(s => s.Style == CuttingDxf.Fold);
            Caption = result.Dimensions + " мм  ·  " + bends;
            CompactCaption = result.Dimensions + " мм\n" + bends;
            if (Warning.Length > 0) CompactCaption += "\nСм. предупреждение";
            else if (info != null) CompactCaption += "\nТекст " + string.Join(" · ", info.Split('·').Skip(1).Take(2).Select(s => s.Trim()));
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
            float scale = Scale(area, dpi, showDimensions) * zoom;
            var origin = Center(area) + pan - Center(bounds) * scale;
            mapOrigin = origin;
            mapScale = scale;
            var state = g.Save();
            g.SetClip(area, CombineMode.Intersect);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var cut = new Pen(printing ? Color.FromArgb(26, 56, 77) : Accent, 1.6f * dpi);
            using var bend = new Pen(printing ? Color.SteelBlue : Muted, dpi) { DashPattern = new float[] { 10, 4, 2, 4, 2, 4 } };
            using var thin = new Pen(printing ? Color.Black : Ink, dpi);
            using var mark = new Pen(printing ? Color.Black : Blend(Accent, Ink, .60f), dpi);
            using var matrix = new Matrix(scale, 0, 0, scale, origin.X, origin.Y);
            foreach (var stroke in strokes)
            {
                var points = (PointF[])stroke.Points.Clone();
                matrix.TransformPoints(points);
                g.DrawLines(stroke.Style == CuttingDxf.Cut ? cut : stroke.Style == CuttingDxf.Fold ? bend :
                    stroke.Marking ? mark : thin, points);
            }
            if (showDimensions && !printing) DrawDimensions(g, area, scale, pan, dpi, false);
            DrawTools(g, area, dpi, showDimensions, printing);
            if (showDimensions && printing) DrawDimensions(g, area, scale, pan, dpi, true);
            g.Restore(state);
        }
    }
}

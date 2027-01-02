using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace KompasDrawingTools;

// Print the same sheet and mesh as the viewer, on white paper independent of
// desktop theme and installed print drivers. PDF page sizes are in points.
internal static class ShopPdf
{
    private static readonly Color Navy = Color.FromArgb(22, 51, 72);
    private static readonly Color Blue = Color.FromArgb(0, 105, 130);
    private static readonly Color Wash = Color.FromArgb(233, 243, 246);
    private static readonly Color Grey = Color.FromArgb(82, 103, 116);
    private static readonly Color Alert = Color.FromArgb(151, 61, 15);

    private sealed class Page : IDisposable
    {
        internal readonly Bitmap Bitmap;
        internal readonly Graphics G;
        internal Page(bool large)
        {
            int factor = large ? 3 : 2;
            Bitmap = new Bitmap(1240*factor,877*factor,PixelFormat.Format24bppRgb);
            Bitmap.SetResolution(96,96);
            G = Graphics.FromImage(Bitmap);
            G.Clear(Color.White);
            G.ScaleTransform(factor,factor);
            G.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            G.SmoothingMode = SmoothingMode.AntiAlias;
        }

        internal void Text(string text, float x, float y, float w, float h, float size, Color color, bool bold = false, bool right = false)
        {
            using var ink = new SolidBrush(color);
            using var fmt = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = right ?
                StringAlignment.Far : StringAlignment.Near, Trimming = StringTrimming.EllipsisCharacter };
            for (float s = size; s >= 8; s--)
            {
                using var font = new Font("Segoe UI",s,bold ? FontStyle.Bold : FontStyle.Regular,GraphicsUnit.Pixel);
                if (s > 8 && G.MeasureString(text,font,(int)w,fmt).Height > h+1) continue;
                G.DrawString(text,font,ink,new RectangleF(x,y,w,h),fmt);
                break;
            }
        }
        internal void Box(int x,int y,int w,int h,Color color)
        {
            using var brush = new SolidBrush(color);
            G.FillRectangle(brush,x,y,w,h);
        }
        internal void Head(string title,string code,string info, ComponentRow product,int page,int total)
        {
            Box(40,36,6,76,Blue);
            Text(title.ToUpperInvariant(),60,31,550,27,14,Blue,true);
            Text(code,58,58,1128,52,30,Navy,true);
            Text(info,40,118,1160,44,16,Grey);
            Box(40,166,1160,2,Navy);
            Box(40,806,1160,1,Grey);
            Text(ExportFiles.Stem(product),40,810,850,34,13,Grey);
            Text($"{DateTime.Now:dd.MM.yyyy}    /    Лист {page} из {total}",880,810,320,34,13,Grey,false,true);
        }
        internal byte[] Encode()
        {
            G.Flush();
            using var bytes = new MemoryStream();
            using var p = new EncoderParameters(1);
            p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 95L);
            Bitmap.Save(bytes, ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid), p);
            return bytes.ToArray();
        }
        public void Dispose() { G.Dispose(); Bitmap.Dispose(); }
    }

    internal sealed class Pages : IReportDocument
    {
        internal readonly bool Large;
        internal readonly int Count;
        internal readonly Func<int,byte[]> Image;
        internal Pages(bool large,int count,Func<int,byte[]> image) => (Large,Count,Image)=(large,count,image);
        public void Save(string path,CancellationToken token) => Write(path,Large,Count,i=>
        {
            token.ThrowIfCancellationRequested();
            return Image(i);
        });
    }

    internal static void Card(string path, ProductionItem item, ComponentRow product, bool large) =>
        CardPages(item,product,large).Save(path,default);

    internal static Pages CardPages(ProductionItem item,ComponentRow product,bool large)
    {
        var result = item.Layout!;
        var row = item.Row;
        const int perPage = 8;
        int count = (result.Bends.Count+perPage-1)/perPage;
        return new Pages(large,count,index =>
        {
            using var p = new Page(large);
            string thickness = row.ModelThickness is double mm ? ProductMaterial.Mm(mm)+" мм" : "н/д";
            p.Head("Карта гибов",row.ExportMarking + "   " + row.DisplayName,
                row.FullMaterial.Replace("\n","  /  ") + $"     ·     Толщина модели {thickness}     ·     {row.Quantity} шт.",product,index+1,count);
            p.Text("РАЗВЁРТКА   /   мм",40,178,300,28,14,Blue,true);
            p.Text(result.Dimensions+" мм",360,178,390,28,16,Navy,true,true);
            p.Box(769,187,1,564,Wash);
            var limits = result.Preview!.Geometry.Where(c => c.Style == CuttingDxf.Cut).SelectMany(SheetLayout.Sample).ToList();
            bool turn = limits.Max(a => a.Y)-limits.Min(a => a.Y) > 1.35*(limits.Max(a => a.X)-limits.Min(a => a.X));
            var picture = new AssemblyPreview.SheetPicture(result,turn ? 1 : 0);
            picture.Draw(p.G,new Rectangle(42,221,710,520),1,Vector2.Zero,1,true,true);
            p.Text("ИЗОМЕТРИЯ",790,178,390,28,14,Blue,true);
            AssemblyPreview.SheetPicture.DrawSolid(p.G,new Rectangle(800,208,380,154),result.Solid!,null,1);
            p.Text("ГИБЫ   /   внутренний угол",790,367,401,26,14,Blue,true);
            p.Box(790,400,410,32,Navy);
            void Cells(int y,string id,string direction,string angle,string radius,Color color,bool bold)
            {
                p.Text(id,800,y,54,31,14,color,bold);
                p.Text(direction,854,y,126,31,14,color,bold);
                p.Text(angle,988,y,72,31,14,color,bold,true);
                p.Text(radius,1065,y,119,31,14,color,bold,true);
            }
            Cells(400,"Ось","Направление","Угол","R внутр., мм",Color.White,true);
            int start = index*perPage;
            for (int j = 0; j < perPage && start+j < result.Bends.Count; j++)
            {
                var b = result.Bends[start+j];
                int y = 432+j*32;
                if (j%2==0) p.Box(790,y,410,32,Wash);
                Cells(y,"Г"+(start+j+1),b.Direction,b.Angle+"°",AssemblyPreview.SheetPicture.Radius(b),Navy,false);
            }
            p.Text("Вовнутрь — к наблюдателю. Наружу — от него.\nНомера обозначают оси, порядок операций не задан.",790,693,409,54,13,Grey);
            p.Box(40,756,1160,40,Wash);
            string note = item.Issues.Count > 0 ? "Проверить  ·  " + string.Join("  ·  ",item.Issues) :
                (row.Unfold ? "Развёртка по модели" : "Авторазвёртка · проверьте сторону листа") +
                (turn ? "  ·  Вид повёрнут на 90°" : "") + "  ·  Масштаб изображения произвольный";
            p.Text(note,51,756,1138,40,14,item.Issues.Count > 0 ? Alert : Navy,true);
            return p.Encode();
        });
    }

    internal static void Report(string path, ProductionBatch batch) => ReportPages(batch).Save(path,default);

    // Only exception and warning messages need filtering. Preserve the part's
    // designation, engineering fractions and the other fields of the finding.
    private const string InspectionPath=@"(?:[a-z]:[\\/]|\\\\|(?<!\w)//(?=[^\s/]+/)|\bfile:[\\/]|/users/|/home/)";
    private static readonly Regex InspectionReference=new(
        @"(?<link>(?:\b(?:https?|ftp)://|\bmailto:)[^\s""<>«»]+)|"+
        // IO errors often quote a path and give the reason after the closing quote.
        @"(?<=[""'«])"+InspectionPath+@"[^\r\n]*?(?=[""'»](?:[\s.,:)]|$))|"+
        // A middle dot can be part of a directory name as well as a field separator.
        InspectionPath+@"(?: · (?=[^""<>·\r\n]*\\)|(?! · )[^""<>\r\n])*",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    private static string InspectionMessage(string message) => InspectionReference.Replace(message,
        match=>match.Groups["link"].Success ? "[ссылка скрыта]" : AssemblyAnalysis.Clean(match.Value));

    internal static (ComponentRow? Row,ReviewIssue Issue)[] InspectionRows(ProductionBatch batch)
    {
        var general=batch.Output.Warnings.Where(w=>!string.IsNullOrWhiteSpace(w)).Distinct()
            .Select(text=>(Row:(ComponentRow?)null,Issue:new ReviewIssue(InspectionMessage(text))));
        var positions=batch.Review().SelectMany(r=>r.Issues.Select(issue=>(Row:(ComponentRow?)r.Item.Row,
            Issue:new ReviewIssue(InspectionMessage(issue.Text),issue.Level))))
            .OrderBy(t=>t.Issue.Level);
        return general.Concat(positions).ToArray();
    }

    internal static Pages ReportPages(ProductionBatch batch)
    {
        var lines=InspectionRows(batch).ToList();
        int affected=lines.Where(t=>t.Row!=null).Select(t=>t.Row).Distinct().Count();
        bool limited=lines.Any(t=>t.Row==null);
        var counts = new ReviewCounts(lines.Select(t=>t.Issue));
        var plan = batch.Plan;
        int checks = Math.Max(1,(lines.Count+9)/10);
        int count = checks + ((plan?.Groups.Count ?? 0)+9)/10;
        return new Pages(false,count,index =>
        {
            using var p = new Page(false);
            if (plan != null && index>=checks)
            {
                p.Head("Потребность в прокате",ExportFiles.Stem(batch.Product),
                    plan.Summary+"     ·     "+plan.Parameters,batch.Product,index+1,count);
                p.Box(40,190,1160,34,Navy);
                p.Text("Материал и стандарт",52,190,650,34,15,Color.White,true);
                p.Text("Заготовок",718,190,105,34,15,Color.White,true);
                p.Text("Потребность",850,190,330,34,15,Color.White,true);
                int y=224;
                foreach (var group in plan.Groups.Skip(10*(index-checks)).Take(10))
                {
                    if ((y-224)%110==0) p.Box(40,y,1160,55,Wash);
                    p.Text(group.Material,52,y,650,54,15,Navy);
                    p.Text(group.Pieces+" шт.",718,y,115,54,15,Navy);
                    p.Text(group.Sheet ? $"{group.Count} × {group.Format} мм" : group.BarSizes,
                        850,y,336,54,16,Blue,true);
                    y+=55;
                }
                return p.Encode();
            }
            p.Head(limited ? "Проверка изделия · есть ограничения" : "Проверка изделия",ExportFiles.Stem(batch.Product)+(batch.Product.Variant=="" ? "" : " · "+batch.Product.Variant),
                $"Проверено позиций {batch.Items.Count} · С замечаниями {affected}     |     "+counts.Summary+
                    (plan==null ? "" : "\n"+plan.Summary),
                batch.Product,index+1,count);
            p.Box(40,190,1160,34,Navy);
            p.Text("Категория",52,190,150,34,15,Color.White,true);
            p.Text("Позиция",214,190,310,34,15,Color.White,true);
            p.Text("Сообщение",540,190,646,34,15,Color.White,true);
            if (lines.Count == 0) p.Text("Замечаний нет",52,260,1100,40,19,Blue,true);
            for (int j=0;j<10 && j+10*index<lines.Count;j++)
            {
                var entry = lines[j+10*index];
                int y=224+55*j;
                if (j%2==0) p.Box(40,y,1160,55,Wash);
                Color color = entry.Issue.Level switch
                {
                    IssueLevel.Error => Color.FromArgb(166,38,44),
                    IssueLevel.Warning => Alert,
                    _ => Blue
                };
                p.Text(entry.Issue.Caption,52,y,150,54,15,color,true);
                p.Text(entry.Row?.Description ?? "Всё изделие",214,y,310,54,15,Navy,true);
                p.Text(entry.Issue.Text,540,y,646,54,15,Navy);
            }
            return p.Encode();
        });
    }

    private static void Write(string path,bool large,int pages,Func<int,byte[]> image)
    {
        using var file = File.Create(path);
        var offsets = new List<long> { 0 };
        void Ascii(string value)
        {
            var b = Encoding.ASCII.GetBytes(value);
            file.Write(b,0,b.Length);
        }
        void Obj(string data)
        {
            offsets.Add(file.Position);
            Ascii($"{offsets.Count-1} 0 obj\n{data}\nendobj\n");
        }
        Ascii("%PDF-1.4\n");
        Obj("<< /Type /Catalog /Pages 2 0 R >>");
        Obj("<< /Type /Pages /Count "+pages+" /Kids [" +
            string.Join(" ",Enumerable.Range(0,pages).Select(i => (3+i*3)+" 0 R")) + "] >>");
        int w=large ? 1191 : 842, h=large ? 842 : 595, factor=large ? 3 : 2;
        for (int i=0;i<pages;i++)
        {
            var jpeg = image(i);
            int n = 3+3*i;
            Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {w} {h}] /Resources << /XObject << /Im {n+2} 0 R >> >> /Contents {n+1} 0 R >>");
            string paint = $"q {w} 0 0 {h} 0 0 cm /Im Do Q\n";
            Obj($"<< /Length {paint.Length} >>\nstream\n{paint}endstream");
            offsets.Add(file.Position);
            Ascii($"{n+2} 0 obj\n<< /Type /XObject /Subtype /Image /Width {1240*factor} /Height {877*factor} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n");
            file.Write(jpeg,0,jpeg.Length);
            Ascii("\nendstream\nendobj\n");
        }
        long xref = file.Position;
        Ascii($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        foreach (long offset in offsets.Skip(1)) Ascii($"{offset:0000000000} 00000 n \n");
        Ascii($"trailer\n<< /Root 1 0 R /Size {offsets.Count} >>\nstartxref\n{xref}\n%%EOF\n");
    }
}

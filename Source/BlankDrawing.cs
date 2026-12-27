using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace KompasDrawingTools;

// A file name only narrows the search. Compare the first sheet's actual
// designation and title, never infer a revision from a date or folder name.
internal sealed class BlankDrawing
{
    internal readonly string Path,Code,Title;
    internal readonly bool Archive,Engraving,Printing;
    internal readonly string MaterialKey;
    internal readonly string? FullPath;
    internal readonly DateTime Stamp;
    internal readonly double? Gauge,Kg;

    internal BlankDrawing(string path,bool archive,string mark,string title,string material,string weight,bool engraving,
        bool printing=false,string? fullPath=null,DateTime stamp=default)
    {
        Path=path;
        Archive=archive;
        Code=Number(mark);
        Title=Letters(title);
        Engraving=engraving;
        Printing=printing;
        MaterialKey=Regex.Replace(material.Trim(),@"\s+"," ").ToUpperInvariant();
        FullPath=fullPath;
        Stamp=stamp;
        var stock=new ProductMaterial(material);
        Gauge=stock.Sheet ? stock.Thickness : null;
        var value=Regex.Match(weight.Trim(),@"^(\d+(?:[.,]\d+)?)\s*(кг|г)?$",RegexOptions.IgnoreCase);
        if (value.Success && double.TryParse(value.Groups[1].Value.Replace(',','.'),NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,out double n) && n>0 && n<double.PositiveInfinity)
            Kg=value.Groups[2].Value.Equals("г",StringComparison.OrdinalIgnoreCase) ? n/1000 : n;
    }

    // An affirmative manufacturing instruction is required. A material name,
    // a filename or a mention of a printer in a note is not evidence.
    internal static bool PrintInstruction(string text)
    {
        const RegexOptions flags=RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
        const string process=@"3\s*[- ]?\s*[dд][\s-]*";
        const string verb=@"(?:изготовить|изготавливать|выполнить|выполнять|печатать|напечатать)";
        const string method=@"(?:(?:методом|способом|пут[её]м|по технологии)\s+"+process+@"печати|на\s+"+process+@"принтере)";
        var plain=Regex.Replace(text.Replace('‑','-').Replace('–','-').Replace('—','-'),@"\s+"," ").Trim();
        bool found=false;
        foreach (Match statement in Regex.Matches(plain,@"(?<text>[^.!?]+)(?<end>[.!?]*)"))
        {
            string line=statement.Groups["text"].Value;
            if (!Regex.IsMatch(line,process+@"(?:печат|принтер)",flags)) continue;
            if (statement.Groups["end"].Value.Contains("?")) return false;
            var value=Regex.Replace(line.Trim(),@"^\d+\s*[\)]?\s*","");
            if (!Regex.IsMatch(value,@"^(?:(?:деталь|изделие|заготовку)\s+)?(?:следует\s+)?"+verb+
                @"\s+"+method+@"$",flags)) return false;
            found=true;
        }
        return found;
    }

    internal static bool PrintCandidate(ComponentRow row) =>
        row.IsItem && row.Kind==ComponentKind.Part && !row.Sheet && !row.NoDrawing &&
        row.Problem=="" && !row.SourceChanged && !row.MissingLink && !row.PartiallyLoaded && row.Material!="" &&
        row.Manual==null &&
        row.ExportMarking!="" && !BlankTypes.DrawingSuffix.IsMatch(row.ExportMarking) &&
        row.SheetIssue=="" && row.BeamIssue=="" && row.MissingTubeStock=="" &&
        BlankTypes.For(row)==BlankKind.Unknown;

    internal static void ResolvePrint(ProductionItem item,IEnumerable<BlankDrawing> candidates,bool incomplete)
    {
        var row=item.Row;
        if (!PrintCandidate(row)) return;
        var matches=candidates.Where(d=>!d.Archive && d.Matches(row)).ToArray();
        if (!matches.Any(d=>d.Printing)) return;
        if (incomplete || matches.Length!=1 || matches[0].MaterialKey!=row.MaterialKey)
        {
            item.TechnologyIssue="Проверьте 3D-печать. Нужен один актуальный чертёж с тем же обозначением, наименованием и материалом";
            item.Issues.Add(item.TechnologyIssue);
            return;
        }
        item.PrintDrawing=matches[0];
        item.Issues.Add("3D-печать по ТТ · "+matches[0].Path,IssueLevel.Recommendation);
    }

    internal void CheckFile()
    {
        if (FullPath!=null && (!File.Exists(FullPath) || File.GetLastWriteTimeUtc(FullPath)!=Stamp))
            throw new AssemblySourceException("Изменился чертёж с указанием 3D-печати. Пересчитайте заготовки · "+Path);
    }

    private static string Letters(string value) => Regex.Replace(value,@"[^\p{L}\d]","").ToUpperInvariant();
    private static string Number(string value) => Regex.Replace(ExportFiles.CleanMarking(value),@"\s+","").ToUpperInvariant();
    internal static bool Candidate(string path,ComponentRow row)
    {
        string stem=System.IO.Path.GetFileNameWithoutExtension(path);
        if (stem.Equals(System.IO.Path.GetFileNameWithoutExtension(row.FileName),StringComparison.OrdinalIgnoreCase)) return true;
        string code=Letters(row.ExportMarking);
        return code.Length>=3 && Letters(stem).StartsWith(code,StringComparison.Ordinal);
    }

    internal bool Matches(ComponentRow row) => Title!="" && Code!="" &&
        (Code==Number(row.ExportMarking) || Code==Number(row.Marking)) && Title==Letters(row.DisplayName);

    private static bool Different(double a,double b) => Math.Abs(a-b)>Math.Max(.01,.05*Math.Max(a,b));

    internal static IEnumerable<ReviewIssue> Compare(ComponentRow row,IEnumerable<BlankDrawing> candidates)
    {
        var matches=candidates.Where(d=>d.Matches(row)).OrderBy(d=>d.Archive).ThenBy(d=>d.Path).ToArray();
        if (matches.Length==0) yield break;
        string Label(BlankDrawing d) => (d.Archive ? "Архив · " : "")+d.Path;
        string? Difference(Func<BlankDrawing,double?> read,double? model,string unit,Func<double,double,bool> different)
        {
            var known=matches.Where(d=>read(d).HasValue).ToArray();
            if (known.Length==0) return null;
            var values=known.Select(d=>read(d)!.Value).ToList();
            if (model is double actual) values.Add(actual);
            if (!different(values.Min(),values.Max())) return null;
            return (model is double m ? "Модель "+ProductMaterial.Mm(m)+unit+". " : "")+
                string.Join(" · ",known.Select(d=>ProductMaterial.Mm(read(d)!.Value)+unit+" ("+Label(d)+")"));
        }
        if (Difference(d=>d.Gauge,row.ModelThickness ?? row.Spec.Thickness," мм",(a,b)=>b-a>.0001) is string gauges)
            yield return new ReviewIssue("Разная толщина по КД. Сверьте редакцию перед раскроем. "+gauges);
        if (Difference(d=>d.Kg,row.Amount.Kg," кг",Different) is string masses)
            yield return new ReviewIssue("Расходится масса детали по КД. Сверьте основную надпись. "+masses);
        if (matches.FirstOrDefault(d=>d.Engraving && !d.Archive) is { } engraving)
            yield return new ReviewIssue("В ТТ упомянута гравировка. Сверьте контуры реза и слой "+
                CuttingDxf.EngravingLayer+" · "+Label(engraving));
    }
}

internal sealed partial class KompasAssembly
{
    // Opening an associated CDW can modify the in-memory assembly. The product
    // check and technology lookup read each drawing once, in a private session.
    internal void CheckBlankDrawings(AssemblyComposition data,ProductionBatch batch,CancellationToken token,
        Action<string> status,bool checkSheets=true)
    {
        string product=data.Product.FileName;
        if (string.IsNullOrEmpty(product) || !Path.IsPathRooted(product) || !File.Exists(product)) return;
        string root=Path.GetDirectoryName(product)!;
        var items=batch.Items.Where(i=>checkSheets && i.Row.IsItem && i.Row.Spec.Sheet && i.Row.ExportMarking.Length>0 ||
            BlankDrawing.PrintCandidate(i.Row)).ToArray();
        if (items.Length==0) return;
        var index=new SpecificationDrawings();
        index.Scan(root,token,includeArchive:checkSheets);
        var unverified=new HashSet<ProductionItem>();
        var files=index.Drawings.Where(file=>items.Any(i=>(!file.Archive || i.Row.Spec.Sheet) && BlankDrawing.Candidate(file.Path,i.Row))).ToArray();
        var drawings=new List<BlankDrawing>();
        var skipped=new List<string>();
        if (index.Inaccessible>0) skipped.Add($"Недоступно папок · {index.Inaccessible}");
        if (files.Length>0)
        {
            status("Открытие отдельного сеанса для сверки штампов CDW…");
            using var activeDocs=application.RequireObject("Documents");
            try
            {
                using var session=NewPrivateSession();
                using var docs=session.application.RequireObject("Documents");
                int count=0;
                foreach (var file in files)
                {
                    token.ThrowIfCancellationRequested();
                    status($"Сверка штампов CDW · {++count} из {files.Length}");
                    string relative=file.Path.Substring(root.TrimEnd('\\','/').Length+1);
                    try
                    {
                        using var open=activeDocs.GetObject("Item",file.Path);
                        if (open?.GetBool("Changed")==true)
                            throw new UserInputException("открыт с изменениями");
                        drawings.Add(session.ReadBlankDrawing(docs,file.Path,relative,file.Archive,token));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UserInputException or COMException
                        && !AssemblyUnavailableException.Shared(ex))
                    {
                        foreach (var item in items.Where(i=>BlankDrawing.Candidate(file.Path,i.Row)))
                        {
                            if (!file.Archive) unverified.Add(item);
                            item.Issues.Add("Штамп CDW не проверен · "+relative+" · "+ex.Message);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is COMException or UserInputException or AssemblyUnavailableException)
            {
                skipped.Add("Отдельный сеанс КОМПАСа · "+ex.Message);
            }
        }
        foreach (var item in items)
        {
            if (item.Row.Spec.Sheet) item.Issues.AddRange(BlankDrawing.Compare(item.Row,drawings));
            else BlankDrawing.ResolvePrint(item,drawings,skipped.Count>0 || unverified.Contains(item));
        }
        if (skipped.Count>0)
        {
            batch.Output.Warnings.Add("Сверка штампов CDW неполная · "+string.Join(" · ",skipped.Take(3))+
                (skipped.Count>3 ? $" · ещё {skipped.Count-3}" : ""));
        }
    }

    internal void CheckOutputSources(AssemblyComposition data,CancellationToken token,IEnumerable<ProductionItem> items)
    {
        CheckOutputSources(data,token);
        CheckPrintSources(items);
    }

    internal void CheckPrintSources(IEnumerable<ProductionItem> items)
    {
        var sources=items.Select(i=>i.PrintDrawing).OfType<BlankDrawing>().Distinct().ToArray();
        if (sources.Length==0) return;
        using var docs=application.RequireObject("Documents");
        foreach (var drawing in sources)
        {
            drawing.CheckFile();
            using var doc=docs.GetObject("Item",drawing.FullPath!);
            if (doc?.GetBool("Changed")==true)
                throw new AssemblySourceException("Есть несохранённые изменения в чертеже с указанием 3D-печати · "+drawing.Path);
        }
    }

    private BlankDrawing ReadBlankDrawing(ComDispatch docs,string path,string label,bool archive,CancellationToken token)
    {
        if (owner?.StillPrivate!=true) throw new AssemblyUnavailableException("Сеанс для сверки чертежей изменился.");
        var time=File.GetLastWriteTimeUtc(path);
        using var doc=docs.Call("Open",path,false,true) as ComDispatch ??
            throw new UserInputException("Не удалось открыть чертёж");
        if (doc.GetBool("Visible") || !path.Equals(doc.Get<string>("PathName"),StringComparison.OrdinalIgnoreCase))
            throw new UserInputException("КОМПАС вернул другой документ");
        return WithCleanup(()=>
        {
            if (!doc.GetBool("ReadOnly")) throw new UserInputException("Не подтверждено открытие только для чтения");
            using var sheets=doc.RequireObject("LayoutSheets");
            using var first=sheets.RequireObject("Item",0);
            using var stamp=first.RequireObject("Stamp");
            string Field(int index)
            {
                using var cell=stamp.RequireObject("Text",index);
                return cell.Get<string>("Str");
            }
            using var drawing=As(doc,"IDrawingDocument");
            using var demand=drawing.RequireObject("TechnicalDemand");
            bool engraving=false;
            var requirements=new List<string>();
            if (demand.GetBool("IsCreated"))
            {
                using var text=demand.RequireObject("Text");
                int lines=text.GetInt("Count");
                for (int i=0;i<lines;i++)
                {
                    token.ThrowIfCancellationRequested();
                    using var line=text.RequireObject("TextLine",i);
                    int count=line.GetInt("Count");
                    string value="";
                    for (int j=0;j<count;j++)
                    {
                        using var part=line.RequireObject("TextItem",j);
                        // Read plain words, not the template editor’s symbol/numbering protocol.
                        value+=part.Get<string>("Str");
                    }
                    requirements.Add(value);
                    engraving|=Regex.IsMatch(value,@"гравир|гравёр",RegexOptions.IgnoreCase);
                }
            }
            var result=new BlankDrawing(label,archive,Field(2),Field(1),Field(3),Field(5),engraving,
                BlankDrawing.PrintInstruction(string.Join(". ",requirements)),path,time);
            if (File.GetLastWriteTimeUtc(path)!=time) throw new UserInputException("Чертёж изменился во время чтения");
            return result;
        },()=>
        {
            if (owner?.StillPrivate!=true || doc.GetBool("Visible") || !Convert.ToBoolean(doc.Call("Close",0)))
                throw new UserInputException("Не удалось закрыть чертёж после сверки");
        });
    }
}

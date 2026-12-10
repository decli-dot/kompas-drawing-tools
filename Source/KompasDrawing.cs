using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

internal sealed class KompasDrawing : IDisposable
{
    private const int DrawingDocumentType = 1;
    private const int CompanyCellId = 9;
    private const int AuthorCellId = 110;
    private const int TechnicalDemandStyle = 2;
    private const int PlainTextComponent = 0;
    private const int NumberedParagraph = 1;
    private const int RestartNumbering = 2;
    private const int UnnumberedParagraph = 3;
    private const int CenterAlignment = 1;
    private const double ParagraphIndent = 12.5;
    private const double DefaultTextHeight = 5.0;
    private const double DefaultLineStep = 7.0;
    private const double TextEdgeAllowance = 1.0;

    private readonly ComDispatch document;
    private readonly ITypeLib typeLibrary;

    private KompasDrawing(ComDispatch document, ITypeLib typeLibrary)
    {
        this.document = document;
        this.typeLibrary = typeLibrary;
    }

    internal string Name => document.Get<string>("Name");

    internal static KompasDrawing Connect()
    {
        using ComDispatch application = ConnectApplication();
        ComDispatch document = application.GetObject("ActiveDocument") ??
            throw new UserInputException("Открой в КОМПАСе чертёж, который нужно заполнить.");

        try
        {
            if (document.GetInt("DocumentType") != DrawingDocumentType)
                throw new UserInputException("Активный документ должен быть чертежом КОМПАСа (*.cdw).");
            return new KompasDrawing(document, application.GetTypeLibrary());
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    private static ComDispatch ConnectApplication()
    {
        ComDispatch? application = ComDispatch.FromRunningObject("KOMPAS.Application.7");
        if (application != null)
            return application;

        using ComDispatch? api5 = ComDispatch.FromRunningObject("KOMPAS.Application.5");
        return api5?.Call("ksGetApplication7") as ComDispatch ??
            throw new UserInputException("Открой КОМПАС‑3D v23 и чертёж. Запускай обе программы от одного пользователя с одинаковыми правами.");
    }

    internal DrawingResult Apply(DrawingOptions options)
    {
        if (!document.GetBool("Active") || document.GetBool("ReadOnly"))
            throw new UserInputException("Активный чертёж изменился или стал доступен только для чтения.");

        var report = new DrawingResult();
        using var undo = TryOpenUndoContainer(report);
        try
        {
            if (options.Author != null || options.Company != null)
                ApplyBlock(report, "Основная надпись", () => WriteStamp(options));

            if (options.Roughness != null)
                ApplyBlock(report, "Неуказанная шероховатость", () => WriteRoughness(options.Roughness));

            if (options.Template != null)
                ApplyBlock(report, "Технические требования", () =>
                    WriteTechnicalDemand(options.Template, options.HasTechnicalCharacteristic, report));
        }
        finally
        {
            if (undo != null)
            {
                try { undo.Set("UndoContainer", false); }
                catch (COMException ex)
                {
                    report.Errors.Add("История отмены КОМПАСа: " + ex.Message);
                }
            }
        }
        return report;
    }

    private ComDispatch? TryOpenUndoContainer(DrawingResult report)
    {
        ComDispatch? undo = null;
        try
        {
            undo = document.QueryInterface(ComDispatch.FindInterface(typeLibrary, "IKompasDocument2D1"));
            if (undo.GetBool("EnableUndo") && !undo.GetBool("UndoContainer"))
            {
                undo.Set("UndoContainer", true);
                report.UndoGrouped = true;
                return undo;
            }
        }
        catch (COMException) { }
        catch (UserInputException) { }
        undo?.Dispose();
        return null;
    }

    private static void ApplyBlock(DrawingResult report, string label, Action apply)
    {
        try
        {
            apply();
            report.Completed.Add(label);
        }
        catch (COMException ex) { report.Errors.Add(label + " — " + ex.Message); }
        catch (UserInputException ex) { report.Errors.Add(label + " — " + ex.Message); }
    }

    private void WriteStamp(DrawingOptions options)
    {
        using ComDispatch sheets = document.RequireObject("LayoutSheets");
        if (sheets.GetInt("Count") == 0)
            throw new UserInputException("В чертеже нет листов с оформлением.");

        using ComDispatch sheet = sheets.RequireObject("Item", 0);
        using ComDispatch stamp = sheet.GetObject("Stamp") ??
            throw new UserInputException("У первого листа нет основной надписи.");
        using ComDispatch? author = options.Author != null ? stamp.RequireObject("Text", AuthorCellId) : null;
        using ComDispatch? company = options.Company != null ? stamp.RequireObject("Text", CompanyCellId) : null;

        author?.Set("Str", options.Author!);
        company?.Set("Str", options.Company!);
        RequireSuccess(stamp.Call("Update"), "обновление основной надписи");
        if ((author != null && Compact(author.Get<string>("Str")) != Compact(options.Author!)) ||
            (company != null && Compact(company.Get<string>("Str")) != Compact(options.Company!)))
            throw new UserInputException("КОМПАС не подтвердил заполнение выбранных граф.");
    }

    private void WriteRoughness(Roughness setting)
    {
        using var drawing = OpenDrawingInterface();
        try
        {
            using ComDispatch roughness = drawing.RequireObject("SpecRough");
            roughness.Set("AutoPlacement", true);
            roughness.Set("SignType", (int)setting.Sign);
            roughness.Set("AddSign", setting.Brackets);
            roughness.Set("Text", setting.Text);
            RequireSuccess(roughness.Call("Update"), "обновление неуказанной шероховатости");
            VerifyRoughness(drawing, setting);
        }
        catch (Exception primary) when (primary is COMException || primary is UserInputException)
        {
            try
            {
                KompasLegacyDrawing.CreateRoughness(document, setting);
                VerifyRoughness(drawing, setting);
            }
            catch (Exception fallback) when (fallback is COMException || fallback is UserInputException)
            {
                throw NativeWriteError(primary, fallback);
            }
        }
    }

    private static void VerifyRoughness(ComDispatch drawing, Roughness setting)
    {
        using ComDispatch stored = drawing.RequireObject("SpecRough");
        if (!stored.GetBool("IsCreated") || Compact(stored.Get<string>("Text")) != Compact(setting.Text) ||
            stored.GetInt("SignType") != (int)setting.Sign || stored.GetBool("AddSign") != setting.Brackets)
            throw new UserInputException("Обозначение с выбранными параметрами не найдено в чертеже.");
    }

    private void WriteTechnicalDemand(DemandTemplate template, bool heading, DrawingResult report)
    {
        var lines = new List<DemandParagraph>();
        if (heading)
            lines.Add(new DemandParagraph("Технические требования", null, 0));
        lines.AddRange(template.GetParagraphs());

        using var drawing = OpenDrawingInterface();
        using var legacy = new KompasLegacyDrawing(document);
        using var sheet = OpenFirstSheet();
        using var format = sheet.RequireObject("Format");
        int sheetFormat = format.GetInt("Format");
        SheetRectangle usableSheet = ReadSheetBounds(sheet);
        _ = TechnicalDemandLayout.ForSheet(sheetFormat, usableSheet, DefaultTextHeight);

        try
        {
            using var demand = drawing.RequireObject("TechnicalDemand");
            demand.Set("AutoPlacement", true);
            ReplaceWithNumberedParagraphs(demand, lines, heading);
        }
        catch (Exception primary) when (primary is COMException || primary is UserInputException)
        {
            try
            {
                using var demand = drawing.RequireObject("TechnicalDemand");
                legacy.CreateTechnicalDemandText(demand, lines);
            }
            catch (Exception fallback) when (fallback is COMException || fallback is UserInputException)
            {
                throw NativeWriteError(primary, fallback);
            }
        }

        double height;
        using (var demand = drawing.RequireObject("TechnicalDemand"))
        using (var text = demand.RequireObject("Text"))
            height = MeasureTechnicalDemand(text, legacy, lines, heading);
        SheetRectangle target = TechnicalDemandLayout.ForSheet(sheetFormat, usableSheet, height);

        CommitFrame(drawing, legacy, target);
        using (var demand = drawing.RequireObject("TechnicalDemand"))
        {
            // Geometry updates can rebuild the text. The final mutation writes native list paragraphs.
            if (demand.GetBool("AutoPlacement"))
                demand.Set("AutoPlacement", false);
            ReplaceWithNumberedParagraphs(demand, lines, heading);
        }
        VerifyTechnicalDemand(drawing, lines, heading);
        SheetRectangle saved = VerifyPlacement(drawing, legacy, target);

        report.Notes.Add($"ТТ · А{sheetFormat} · левая {saved.Left:0.##}, правая {saved.Right:0.##}, " +
            $"нижняя {saved.Bottom:0.##}, верхняя {saved.Top:0.##} мм.");
    }

    private static void ReplaceWithNumberedParagraphs(ComDispatch demand, IReadOnlyList<DemandParagraph> lines, bool heading)
    {
        using var text = demand.RequireObject("Text");
        try
        {
            if (text.GetInt("Count") > 0)
                RequireSuccess(text.Call("Clear"), "очистка содержимого ТТ");
            text.Set("Style", TechnicalDemandStyle);

            bool firstNumbered = true;
            for (int i = 0; i < lines.Count; i++)
            {
                using var line = text.Call("Add") as ComDispatch ??
                    throw new UserInputException("КОМПАС не создал абзац ТТ.");
                DemandParagraph paragraph = lines[i];
                FormatParagraph(line, paragraph, heading && i == 0, firstNumbered);
                using var item = line.Call("Add") as ComDispatch ??
                    throw new UserInputException("КОМПАС не создал текст абзаца ТТ.");
                item.Set("ItemType", PlainTextComponent);
                item.Set("NewLine", true);
                item.Set("Str", paragraph.Text);
                RequireSuccess(item.Call("Update"), $"запись текста абзаца {i + 1}");
                ApplyNativeListLevel(line, paragraph, firstNumbered);
                if (paragraph.Number != null)
                    firstNumbered = false;
            }
            CommitTechnicalDemand(demand);
        }
        catch (Exception error) when (error is COMException || error is UserInputException)
        {
            // Restore the complete template if the installed API rejects incremental paragraph creation.
            using var restored = demand.RequireObject("Text");
            restored.Set("Style", TechnicalDemandStyle);
            restored.Set("Str", string.Join("\r\n", lines.Select(line => line.Text)));
            if (restored.GetInt("Count") != lines.Count)
                throw new UserInputException("КОМПАС не создал отдельные абзацы ТТ.");

            bool firstNumbered = true;
            for (int i = 0; i < lines.Count; i++)
            {
                using var line = restored.RequireObject("TextLine", i);
                using (var item = line.RequireObject("TextItem", 0))
                {
                    if (!item.GetBool("NewLine"))
                    {
                        item.Set("NewLine", true);
                        RequireSuccess(item.Call("Update"), $"обновление начала абзаца {i + 1}");
                    }
                }
                FormatParagraph(line, lines[i], heading && i == 0, firstNumbered);
                if (lines[i].Number != null)
                    firstNumbered = false;
            }
            CommitTechnicalDemand(demand);
        }
    }

    private static void FormatParagraph(ComDispatch line, DemandParagraph paragraph, bool heading, bool firstNumbered)
    {
        line.Set("Style", TechnicalDemandStyle);
        line.Set("LeftEdge", 0.0);
        line.Set("IndentedLine", heading ? 0.0 : ParagraphIndent);
        if (heading)
            line.Set("Align", CenterAlignment);
        ApplyNativeListLevel(line, paragraph, firstNumbered);
    }

    private static void ApplyNativeListLevel(ComDispatch line, DemandParagraph paragraph, bool firstNumbered)
    {
        line.Set("Level", paragraph.Number == null ? 0 : paragraph.Level);
        line.Set("Numbering", paragraph.Number == null ? UnnumberedParagraph :
            firstNumbered ? RestartNumbering : NumberedParagraph);
    }

    private static void VerifyTechnicalDemand(ComDispatch drawing, IReadOnlyList<DemandParagraph> lines, bool heading)
    {
        using ComDispatch stored = drawing.RequireObject("TechnicalDemand");
        VerifyCreated(stored);

        using ComDispatch text = stored.RequireObject("Text");
        if (text.GetInt("Count") != lines.Count)
            throw new UserInputException("Число абзацев ТТ в чертеже отличается от числа абзацев шаблона.");

        bool firstNumbered = true;
        for (int i = 0; i < lines.Count; i++)
        {
            using ComDispatch line = text.RequireObject("TextLine", i);
            DemandParagraph expected = lines[i];
            int numbering = line.GetInt("Numbering");
            double indent = line.Get<double>("IndentedLine");
            bool numbered = numbering == NumberedParagraph || (firstNumbered && numbering == RestartNumbering);
            if (Compact(line.Get<string>("Str")) != Compact(expected.Text) ||
                (expected.Number != null && (!numbered || line.GetInt("Level") != expected.Level)) ||
                (expected.Number == null && numbering != UnnumberedParagraph && numbering != 0) ||
                !SheetRectangle.Close(indent, heading && i == 0 ? 0.0 : ParagraphIndent))
                throw new UserInputException($"КОМПАС не подтвердил текст, уровень списка или красную строку в абзаце {i + 1}.");
            if (expected.Number != null)
                firstNumbered = false;
        }
    }

    private static void VerifyCreated(ComDispatch demand)
    {
        if (!demand.GetBool("IsCreated"))
            throw new UserInputException("КОМПАС не отобразил блок технических требований в чертеже.");
    }

    private static void CommitTechnicalDemand(ComDispatch demand)
    {
        RequireSuccess(demand.Call("Update"), "обновление технических требований");
        VerifyCreated(demand);
    }

    private static void CommitFrame(ComDispatch drawing, KompasLegacyDrawing legacy, SheetRectangle target)
    {
        try
        {
            using var demand = drawing.RequireObject("TechnicalDemand");
            var currentBounds = legacy.ReadTechnicalDemandBounds();
            if (demand.Get<object>("BlocksGabarits") is Array layout &&
                TechnicalDemandLayout.EncodeLike(layout, currentBounds, target) is Array encoded)
            {
                demand.Set("AutoPlacement", false);
                demand.Set("BlocksGabarits", encoded);
                CommitTechnicalDemand(demand);
                VerifyPlacement(drawing, legacy, target);
                return;
            }
        }
        catch (COMException) { }
        catch (UserInputException) { }

        legacy.SetTechnicalDemandBounds(target);
    }

    private double MeasureTechnicalDemand(ComDispatch text, KompasLegacyDrawing legacy,
        IReadOnlyList<DemandParagraph> lines, bool heading)
    {
        const double nextWidth = TechnicalDemandLayout.Width - TextEdgeAllowance * 2;
        Guid fontInterface = ComDispatch.FindInterface(typeLibrary, "ITextFont");
        double height = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            using ComDispatch paragraph = text.RequireObject("TextLine", i);
            double step = paragraph.Get<double>("Step");
            if (!(step > 0) || double.IsInfinity(step))
                step = DefaultLineStep;
            double glyphHeight = ReadGlyphHeight(paragraph, fontInterface);
            double before = Math.Max(0, paragraph.Get<double>("StepBeforeParagraph"));
            double after = Math.Max(0, paragraph.Get<double>("StepAfterParagraph"));
            double firstWidth = heading && i == 0 ? nextWidth : nextWidth - ParagraphIndent;
            int rows = TechnicalDemandLayout.CountWrappedLines(lines[i].DisplayText, firstWidth, nextWidth,
                part =>
                {
                    double measured = legacy.MeasureText(part, TechnicalDemandStyle);
                    return measured > 0 && !double.IsInfinity(measured) ? measured : part.Length * glyphHeight * .65;
                });
            height += TechnicalDemandLayout.ParagraphHeight(rows, step, glyphHeight, before, after,
                last: i == lines.Count - 1);
        }
        return height;
    }

    private static double ReadGlyphHeight(ComDispatch paragraph, Guid fontInterface)
    {
        try
        {
            using ComDispatch item = paragraph.RequireObject("TextItem", 0);
            using ComDispatch font = item.QueryInterface(fontInterface);
            double height = font.Get<double>("Height");
            if (height > 0 && !double.IsInfinity(height))
                return height;
        }
        catch (COMException) { }
        return DefaultTextHeight;
    }

    private static SheetRectangle VerifyPlacement(ComDispatch drawing, KompasLegacyDrawing legacy, SheetRectangle target)
    {
        using var stored = drawing.RequireObject("TechnicalDemand");
        var saved = legacy.ReadTechnicalDemandBounds();
        if (saved.Count != 1)
            throw new UserInputException($"КОМПАС разместил ТТ в нескольких рамках ({saved.Count}). Для выбранного шаблона проверь формат листа.");
        SheetRectangle frame = saved[0];
        if (stored.GetBool("AutoPlacement") || !frame.MatchesPlacement(target))
            throw new UserInputException($"КОМПАС вернул другие границы ТТ. Левая {frame.Left:0.##}, " +
                $"правая {frame.Right:0.##}, нижняя {frame.Bottom:0.##}, верхняя {frame.Top:0.##} мм.");
        return frame;
    }

    private ComDispatch OpenFirstSheet()
    {
        using ComDispatch sheets = document.RequireObject("LayoutSheets");
        if (sheets.GetInt("Count") == 0)
            throw new UserInputException("В чертеже нет листов с оформлением.");
        return sheets.RequireObject("Item", 0);
    }

    private static SheetRectangle ReadSheetBounds(ComDispatch sheet)
    {
        using var left = new ComDispatch.OutDouble();
        using var top = new ComDispatch.OutDouble();
        using var right = new ComDispatch.OutDouble();
        using var bottom = new ComDispatch.OutDouble();
        RequireSuccess(sheet.Call("GetPlaceInsideFrames", left, top, right, bottom), "чтение поля первого листа");
        return new SheetRectangle(left.Value, bottom.Value, right.Value, top.Value);
    }

    private static string Compact(string value) => Regex.Replace(value, @"\s+", "");

    private ComDispatch OpenDrawingInterface() =>
        document.QueryInterface(ComDispatch.FindInterface(typeLibrary, "IDrawingDocument"));

    private static UserInputException NativeWriteError(Exception api7, Exception api5) =>
        new UserInputException("API 7 — " + api7.Message + Environment.NewLine + "API 5 — " + api5.Message);

    private static void RequireSuccess(object? result, string operation)
    {
        if (result == null || !Convert.ToBoolean(result, CultureInfo.InvariantCulture))
            throw new UserInputException("КОМПАС не подтвердил операцию «" + operation + "».");
    }

    public void Dispose()
    {
        document.Dispose();
        Marshal.ReleaseComObject(typeLibrary);
    }
}

internal sealed class DrawingResult
{
    internal List<string> Completed { get; } = new List<string>();
    internal List<string> Errors { get; } = new List<string>();
    internal List<string> Notes { get; } = new List<string>();
    internal bool UndoGrouped { get; set; }
}

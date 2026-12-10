using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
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
    private const int UnnumberedParagraph = 3;
    private const int CenterAlignment = 1;
    private const int JustifiedAlignment = 3;
    private const double ParagraphIndent = 12.5;

    private readonly ComDispatch document;
    private readonly ITypeLib typeLibrary;

    private KompasDrawing(ComDispatch document, ITypeLib typeLibrary)
    {
        this.document = document;
        this.typeLibrary = typeLibrary;
    }

    internal string Name => document.Get<string>("Name");
    internal string PathName => document.Get<string>("PathName");
    internal bool Active => document.GetBool("Active");
    internal object EventSource => document.RuntimeObject;
    internal KompasDrawing Retain() => new KompasDrawing(document.Retain(), document.GetTypeLibrary());

    internal static KompasDrawing FromEventSource(object source)
    {
        var doc = ComDispatch.FromRuntimeObject(source);
        try { return new KompasDrawing(doc, doc.GetTypeLibrary()); }
        catch { doc.Dispose(); throw; }
    }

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
        // v23 can return false even when both cells were committed. Read the stamp again.
        stamp.Call("Update");
        using var stored = sheet.RequireObject("Stamp");
        bool Matches(int id, string? value)
        {
            if (value == null) return true;
            using var cell = stored.RequireObject("Text", id);
            return cell.Get<string>("Str") == value;
        }
        if (!Matches(AuthorCellId, options.Author) || !Matches(CompanyCellId, options.Company))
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

        SheetRectangle available = ReadDemandArea(out string sheetDescription);

        using var drawing = OpenDrawingInterface();
        using var demand = drawing.RequireObject("TechnicalDemand");
        using var text = demand.RequireObject("Text");
        bool existed = demand.GetBool("IsCreated");
        bool wasAutomatic = demand.GetBool("AutoPlacement");
        double[]? oldBounds = existed && !wasAutomatic ? TechnicalDemandLayout.ReadBounds(demand) : null;

        // A native copy also retains special signs, links and paragraph formatting on rollback.
        using var scratch = existed ? CreateHiddenDrawing() : null;
        try
        {
            using var copy = scratch?.QueryInterface(ComDispatch.FindInterface(typeLibrary, "IDrawingDocument"));
            using var copyDemand = copy?.RequireObject("TechnicalDemand");
            using var oldText = copyDemand?.RequireObject("Text");
            if (oldText != null)
                RequireSuccess(oldText.Call("Assign", text), "копирование прежних ТТ");

            try
            {
                demand.Set("AutoPlacement", false);
                demand.Set("BlocksGabarits", available.Coordinates);
                WriteParagraphs(text, lines, heading);
                RequireSuccess(demand.Call("Update"), "запись технических требований");
                SheetRectangle frame = TechnicalDemandLayout.Fit(demand, available);

                using var stored = drawing.RequireObject("TechnicalDemand");
                VerifyParagraphs(stored, lines, heading);
                double[] saved = TechnicalDemandLayout.ReadBounds(stored);
                if (stored.GetBool("AutoPlacement") || !frame.Matches(saved))
                    throw new UserInputException("КОМПАС изменил размещение технических требований.");
                report.DemandFrame = new DemandFrame(frame, text.GetInt("Count"));
                report.Notes.Add($"ТТ · {sheetDescription} · левая {saved[0]:0.##}, правая {saved[2]:0.##}, " +
                    $"нижняя {saved[1]:0.##}, верхняя {saved[3]:0.##} мм.");
            }
            catch (Exception error) when (error is COMException || error is UserInputException)
            {
                if (oldText != null)
                {
                    RequireSuccess(text.Call("Assign", oldText), "восстановление прежнего текста");
                    demand.Set("AutoPlacement", wasAutomatic);
                    if (oldBounds != null)
                        demand.Set("BlocksGabarits", oldBounds);
                    RequireSuccess(demand.Call("Update"), "восстановление прежних ТТ");
                }
                else if (demand.GetBool("IsCreated"))
                    RequireSuccess(demand.Call("Delete"), "отмена вставки ТТ");
                throw;
            }
        }
        finally { scratch?.Call("Close", 0); }
    }

    private static ComDispatch CreateHiddenDrawing()
    {
        using var application = ConnectApplication();
        using var documents = application.RequireObject("Documents");
        return documents.Call("Add", DrawingDocumentType, false) as ComDispatch ??
            throw new UserInputException("КОМПАС не создал временный документ для копирования прежних ТТ.");
    }

    internal void RefitEditedDemand(DemandFrame previous)
    {
        if (document.GetBool("ReadOnly")) return;
        using var drawing = OpenDrawingInterface();
        using var demand = drawing.RequireObject("TechnicalDemand");
        if (!demand.GetBool("IsCreated") || demand.GetBool("AutoPlacement")) return;
        double[] bounds = TechnicalDemandLayout.ReadBounds(demand);
        var available = ReadDemandArea(out _);
        // Changing sheet size can translate a manual frame with the title block.
        var onCurrentSheet = available.WithHeight(previous.Rectangle.Height);
        if (!previous.Rectangle.MatchesFirstPage(bounds) && !onCurrentSheet.MatchesFirstPage(bounds)) return;
        using var text = demand.RequireObject("Text");
        int rows = text.GetInt("Count");
        if (previous.Rows == rows && onCurrentSheet.Matches(bounds) && onCurrentSheet.Top <= available.Top)
        {
            previous.Rectangle = onCurrentSheet;
            return;
        }
        try
        {
            previous.Rectangle = TechnicalDemandLayout.Fit(demand, available);
            previous.Rows = text.GetInt("Count");
        }
        catch (Exception e) when (e is COMException || e is UserInputException)
        {
            demand.Set("BlocksGabarits", bounds);
            RequireSuccess(demand.Call("Update"), "восстановление границ ТТ");
            throw;
        }
    }

    private static void WriteParagraphs(ComDispatch text, IReadOnlyList<DemandParagraph> lines, bool heading)
    {
        if (text.GetInt("Count") > 0)
            RequireSuccess(text.Call("Clear"), "очистка содержимого ТТ");
        text.Set("Style", TechnicalDemandStyle);
        for (int i = 0; i < lines.Count; i++)
        {
            var paragraph = lines[i];
            bool title = heading && i == 0;
            using var line = text.Call("Add") as ComDispatch ??
                throw new UserInputException("КОМПАС не создал абзац ТТ.");
            using var item = line.Call("Add") as ComDispatch ??
                throw new UserInputException("КОМПАС не создал текст абзаца ТТ.");
            item.Set("ItemType", PlainTextComponent);
            item.Set("NewLine", true);
            item.Set("Str", paragraph.Text);
            RequireSuccess(item.Call("Update"), $"запись текста абзаца {i + 1}");
            line.Set("Style", TechnicalDemandStyle);
            line.Set("Level", paragraph.Number == null ? 0 : paragraph.Level);
            line.Set("Numbering", paragraph.Number == null ? UnnumberedParagraph : NumberedParagraph);
            line.Set("Align", title ? CenterAlignment : JustifiedAlignment);
            line.Set("LeftEdge", 0.0);
            line.Set("IndentedLine", title ? 0.0 : ParagraphIndent);
        }
    }

    private static void VerifyParagraphs(ComDispatch demand, IReadOnlyList<DemandParagraph> expected, bool heading)
    {
        if (!demand.GetBool("IsCreated"))
            throw new UserInputException("КОМПАС не создал технические требования.");
        using var text = demand.RequireObject("Text");
        int index = -1;
        var content = new StringBuilder();
        void CheckText()
        {
            if (index >= 0 && !string.Equals(content.ToString(), expected[index].Text, StringComparison.Ordinal))
                throw new UserInputException($"Текст абзаца {index + 1} в чертеже отличается от шаблона.");
        }
        int rows = text.GetInt("Count");
        for (int row = 0; row < rows; row++)
        {
            using var line = text.RequireObject("TextLine", row);
            int items = line.GetInt("Count");
            for (int j = 0; j < items; j++)
            {
                using var item = line.RequireObject("TextItem", j);
                // Automatic wrapping yields another ITextLine, with NewLine=false on its first item.
                if (j == 0 && item.GetBool("NewLine"))
                {
                    CheckText();
                    content.Clear();
                    if (++index >= expected.Count)
                        throw new UserInputException("В чертеже появились лишние абзацы ТТ.");
                    var paragraph = expected[index];
                    int numbering = line.GetInt("Numbering");
                    bool listOK = paragraph.Number == null ? numbering == 0 || numbering == UnnumberedParagraph :
                        numbering == NumberedParagraph && line.GetInt("Level") == paragraph.Level;
                    double indent = heading && index == 0 ? 0.0 : ParagraphIndent;
                    if (!listOK || !SheetRectangle.Close(line.Get<double>("IndentedLine"), indent))
                        throw new UserInputException($"КОМПАС изменил нумерацию или красную строку абзаца {index + 1}.");
                }
                content.Append(item.Get<string>("Str"));
            }
        }
        CheckText();
        if (index + 1 != expected.Count)
            throw new UserInputException("Число абзацев ТТ в чертеже отличается от шаблона.");
    }

    private ComDispatch OpenFirstSheet()
    {
        using ComDispatch sheets = document.RequireObject("LayoutSheets");
        if (sheets.GetInt("Count") == 0)
            throw new UserInputException("В чертеже нет листов с оформлением.");
        return sheets.RequireObject("Item", 0);
    }

    private SheetRectangle ReadDemandArea(out string description)
    {
        using var sheet = OpenFirstSheet();
        using var format = sheet.RequireObject("Format");
        int size = format.GetInt("Format");
        if (size < 0 || size > 4)
            throw new UserInputException("Для размещения ТТ выбери формат первого листа от А4 до А0.");
        int multiple = format.GetInt("FormatMultiplicity");
        string designation = multiple > 1 ? $"А{size}×{multiple}" : $"А{size}";
        string orientation = format.GetBool("VerticalOrientation") ? "книжный" : "альбомный";
        description = $"{designation}, {orientation}";

        using var left = new ComDispatch.OutDouble();
        using var top = new ComDispatch.OutDouble();
        using var right = new ComDispatch.OutDouble();
        using var bottom = new ComDispatch.OutDouble();
        RequireSuccess(sheet.Call("GetPlaceInsideFrames", left, top, right, bottom), "чтение поля первого листа");
        return TechnicalDemandLayout.AvailableFrame(new SheetRectangle(left.Value, bottom.Value, right.Value, top.Value));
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
    internal DemandFrame? DemandFrame { get; set; }
    internal List<string> Completed { get; } = new List<string>();
    internal List<string> Errors { get; } = new List<string>();
    internal List<string> Notes { get; } = new List<string>();
    internal bool UndoGrouped { get; set; }
}

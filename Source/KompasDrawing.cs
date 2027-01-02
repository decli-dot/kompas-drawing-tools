using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

internal sealed partial class KompasDrawing : IDisposable
{
    private const int DrawingDocumentType = 1;
    private const int TechnicalDemandStyle = 2;
    private const int MiddleTextSize = 2; // ksTextMiddle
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
    internal DrawingTarget Target()
    {
        string marking = "";
        try
        {
            using var sheet = OpenFirstSheet();
            using var stamp = sheet.GetObject("Stamp");
            using var cell = stamp?.GetObject("Text", 2);
            marking = cell?.Get<string>("Str") ?? "";
        }
        catch (COMException) { }
        catch (UserInputException) { }
        return new DrawingTarget(document.GetInt("Reference"), PathName, Name, marking);
    }
    internal bool Active => document.GetBool("Active");
    internal object EventSource => document.RuntimeObject;
    internal KompasDrawing Retain()
    {
        var retained = document.Retain();
        try { return new KompasDrawing(retained, retained.GetTypeLibrary()); }
        catch { retained.Dispose(); throw; }
    }

    internal static KompasDrawing FromEventSource(object source)
    {
        var doc = ComDispatch.FromRuntimeObject(source);
        try { return new KompasDrawing(doc, doc.GetTypeLibrary()); }
        catch { doc.Dispose(); throw; }
    }

    internal static KompasDrawing Connect()
    {
        using ComDispatch application = ConnectApplication();
        return Connect(application);
    }

    internal static KompasDrawing Connect(ComDispatch application)
    {
        ComDispatch document = application.GetObject("ActiveDocument") ??
            throw DrawingConnectionException.ForDocument(null)!;

        try
        {
            if (DrawingConnectionException.ForDocument(document.GetInt("DocumentType")) is { } issue) throw issue;
            return new KompasDrawing(document, application.GetTypeLibrary());
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    internal static ComDispatch ConnectApplication() => RunningEditor() ??
        throw DrawingConnectionException.Disconnected();

    internal static ComDispatch? VisibleEditor(ComDispatch? app) =>
        app != null && app.GetBool("Visible") ? app.Retain() : null;

    internal static ComDispatch? RunningEditor()
    {
        using var application = ComDispatch.FromRunningObject("KOMPAS.Application.7");
        var editor = VisibleEditor(application);
        if (editor != null) return editor;
        using ComDispatch? api5 = ComDispatch.FromRunningObject("KOMPAS.Application.5");
        using var associated = api5?.Call("ksGetApplication7") as ComDispatch;
        return VisibleEditor(associated);
    }

    internal DrawingResult Apply(DrawingOptions options, Action? verify = null, DrawingTarget? target = null)
    {
        void CheckTarget()
        {
            EnsureWritable();
            if (target != null && !target.Matches(document.GetInt("Reference"), PathName))
                throw new UserInputException("Активный чертёж изменился. Проверьте документ и подтвердите заполнение заново.");
        }
        CheckTarget();
        var report = new DrawingResult();
        using var backup = new DrawingBackup(document, typeLibrary, report);
        var changes = new DrawingChanges();
        try
        {
            // Start with the block most likely to fail (page overflow). Never
            // touch the stamp or roughness when the requirements cannot fit.
            if (options.Template != null)
                PrepareDemand(changes, backup, options.Template, options.HasTechnicalCharacteristic, report);
            if (options.StampFields().Any())
                PrepareStamp(changes, backup, options, report);
            if (options.Roughness != null)
                PrepareRoughness(changes, options.Roughness);

            backup.ReturnTo(document);
            CheckTarget();
        }
        catch (Exception error)
        {
            report.Record("Подготовка чертежа прервана до записи", error);
            return report;
        }

        using var undo = TryOpenUndoContainer();
        try
        {
            changes.Apply(report, () =>
            {
                CheckTarget();
                verify?.Invoke();
            }, beforeWrite: CheckTarget);
        }
        finally
        {
            if (undo != null)
                report.Cleanup("История отмены КОМПАСа", () =>
                {
                    undo.Set("UndoContainer", false);
                    if (undo.GetBool("UndoContainer"))
                        throw new UserInputException("КОМПАС не закрыл группу команд.");
                    report.UndoGrouped = true;
                });
        }
        return report;
    }

    private void EnsureWritable()
    {
        if (!document.GetBool("Active") || document.GetBool("ReadOnly"))
            throw new UserInputException("Активный чертёж изменился или стал доступен только для чтения.");
    }

    private ComDispatch? TryOpenUndoContainer()
    {
        ComDispatch? undo = null;
        try
        {
            undo = document.QueryInterface(ComDispatch.FindInterface(typeLibrary, "IKompasDocument2D1"));
            if (undo.GetBool("EnableUndo") && !undo.GetBool("UndoContainer"))
            {
                undo.Set("UndoContainer", true);
                return undo;
            }
        }
        catch (COMException) { }
        catch (UserInputException) { }
        undo?.Dispose();
        return null;
    }

    private void PrepareStamp(DrawingChanges changes, DrawingBackup backup, DrawingOptions options, DrawingResult report)
    {
        using var sheet = OpenFirstSheet();
        using var stamp = sheet.GetObject("Stamp") ??
            throw new UserInputException("У первого листа нет основной надписи.");
        var fields = options.StampFields().ToArray();
        var original = new (string Value, ComDispatch? Copy)[fields.Length];
        for (int i = 0; i < fields.Length; i++)
        {
            using var cell = stamp.RequireObject("Text", fields[i].Id);
            string value = cell.Get<string>("Str");
            // Assign retains formatting and links. Blank cells need no scratch
            // text. Do not strip formatting from an already correct field.
            original[i] = (value, value != fields[i].Value && cell.GetInt("Count") > 0
                ? backup.Copy(cell, fields[i].Id) : null);
        }

        bool modified = fields.Where((field, i) => field.Value != original[i].Value).Any();
        var buffer = modified ? backup.StampBuffer() : null;

        void Write(bool restore)
        {
            using var first = OpenFirstSheet();
            object? update = true;
            if (buffer != null)
            {
                using var current = first.RequireObject("Stamp");
                var cells = new List<ComDispatch>();
                try
                {
                    foreach (var field in fields) cells.Add(current.RequireObject("Text", field.Id));
                    for (int i = 0; i < fields.Length; i++)
                    {
                        if (original[i].Value == fields[i].Value) continue;
                        if (restore && original[i].Copy != null)
                            RequireSuccess(cells[i].Call("Assign", original[i].Copy), "возврат графы «" + fields[i].Label + "»");
                        else
                        {
                            // Assign gives a native per-cell acknowledgement,
                            // unlike simply putting a string via IDispatch.
                            RequireSuccess(buffer.Call("Assign", cells[i]), "подготовка графы «" + fields[i].Label + "»");
                            buffer.Set("Str", restore ? original[i].Value : fields[i].Value);
                            RequireSuccess(cells[i].Call("Assign", buffer), "запись графы «" + fields[i].Label + "»");
                        }
                    }
                    update = current.Call("Update");
                }
                finally { foreach (var cell in cells) cell.Dispose(); }
            }

            using var savedSheet = OpenFirstSheet();
            using var stored = savedSheet.RequireObject("Stamp");
            for (int i = 0; i < fields.Length; i++)
            {
                using var cell = stored.RequireObject("Text", fields[i].Id);
                string expected = restore ? original[i].Value : fields[i].Value;
                if (cell.Get<string>("Str") != expected || update is false && !StampLinesMatch(cell, expected))
                    throw new UserInputException("КОМПАС не подтвердил запись в графу «" + fields[i].Label + "».");
            }
            // v23 can return false despite successful Assign on every cell
            // and persisted values after reopen. Require both readbacks above
            // and a dirty document for new writes. Never accept null.
            if (update is false && (restore || document.GetBool("Changed")))
            {
                if (!restore) report.Notes.Insert(0, "КОМПАС не подтвердил обновление штампа. Графы сверены по строкам.");
            }
            else RequireSuccess(update, "обновление основной надписи");
        }

        changes.Add("Основная надпись", () => Write(false), () => Write(true));
    }

    private static bool StampLinesMatch(ComDispatch cell, string expected)
    {
        var text = new StringBuilder();
        int count = cell.GetInt("Count");
        for (int i = 0; i < count; i++)
        {
            using var line = cell.RequireObject("TextLine", i);
            text.Append(line.Get<string>("Str"));
        }
        return text.ToString() == expected.Replace("\r", "").Replace("\n", "");
    }

    private void PrepareRoughness(DrawingChanges changes, Roughness setting)
    {
        using var drawing = OpenDrawingInterface();
        using var rough = drawing.RequireObject("SpecRough");
        bool existed = rough.GetBool("IsCreated");
        bool automatic = existed && rough.GetBool("AutoPlacement");
        int sign = existed ? rough.GetInt("SignType") : 0;
        string text = existed ? rough.Get<string>("Text") : "";
        bool brackets = existed && rough.GetBool("AddSign");
        double x = existed && !automatic ? rough.Get<double>("X") : 0;
        double y = existed && !automatic ? rough.Get<double>("Y") : 0;
        double distance = existed ? rough.Get<double>("Distance") : 0;

        void Restore()
        {
            using var doc = OpenDrawingInterface();
            using (var current = doc.RequireObject("SpecRough"))
            {
                if (existed)
                {
                    current.Set("AutoPlacement", automatic);
                    current.Set("SignType", sign);
                    current.Set("Text", text);
                    current.Set("AddSign", brackets);
                    current.Set("Distance", distance);
                    if (!automatic) { current.Set("X", x); current.Set("Y", y); }
                    RequireSuccess(current.Call("Update"), "восстановление неуказанной шероховатости");
                }
                else if (current.GetBool("IsCreated"))
                    RequireSuccess(current.Call("Delete"), "удаление нового знака шероховатости");
            }
            using var old = doc.RequireObject("SpecRough");
            if (old.GetBool("IsCreated") != existed || existed &&
                (old.GetInt("SignType") != sign || old.Get<string>("Text") != text || old.GetBool("AddSign") != brackets ||
                 old.GetBool("AutoPlacement") != automatic || !SheetRectangle.Close(old.Get<double>("Distance"), distance) ||
                 !automatic && (!SheetRectangle.Close(old.Get<double>("X"), x) || !SheetRectangle.Close(old.Get<double>("Y"), y))))
                throw new UserInputException("Знак или его положение отличаются от исходных.");
        }
        changes.Add("Неуказанная шероховатость", () => WriteRoughness(setting), Restore);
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

    private void PrepareDemand(DrawingChanges changes, DrawingBackup backup,
        DemandTemplate template, bool heading, DrawingResult report)
    {
        var lines = new List<DemandParagraph>();
        if (heading)
            lines.Add(new DemandParagraph("Технические требования", null, 0));
        lines.AddRange(template.GetParagraphs());
        SheetRectangle available = ReadDemandArea(out string sheetDescription);
        using var drawing = OpenDrawingInterface();
        using var demand = drawing.RequireObject("TechnicalDemand");
        bool existed = demand.GetBool("IsCreated");
        bool wasAutomatic = existed && demand.GetBool("AutoPlacement");
        double[]? oldBounds = existed && !wasAutomatic ? TechnicalDemandLayout.ReadBounds(demand) : null;
        using var text = demand.RequireObject("Text");
        var original = existed ? CaptureParagraphs(text) : null;
        var oldText = existed ? backup.Copy(text) : null;

        void Write()
        {
            using var doc = OpenDrawingInterface();
            using var current = doc.RequireObject("TechnicalDemand");
            using var body = current.RequireObject("Text");
            current.Set("AutoPlacement", false);
            current.Set("BlocksGabarits", available.Coordinates);
            WriteParagraphs(body, lines, heading);
            RequireSuccess(current.Call("Update"), "запись технических требований");
            SheetRectangle frame = TechnicalDemandLayout.Fit(current, available);
            using var stored = doc.RequireObject("TechnicalDemand");
            VerifyParagraphs(stored, lines, heading);
            double[] saved = TechnicalDemandLayout.ReadBounds(stored);
            if (stored.GetBool("AutoPlacement") || !frame.Matches(saved))
                throw new UserInputException("КОМПАС изменил размещение технических требований.");
            report.DemandFrame = new DemandFrame(frame, body.GetInt("Count"));
            report.Notes.Add($"ТТ · {sheetDescription} · левая {saved[0]:0.##}, правая {saved[2]:0.##}, " +
                $"нижняя {saved[1]:0.##}, верхняя {saved[3]:0.##} мм.");
        }

        void Restore()
        {
            using var doc = OpenDrawingInterface();
            using (var current = doc.RequireObject("TechnicalDemand"))
            {
                if (oldText != null)
                {
                    using var body = current.RequireObject("Text");
                    RequireSuccess(body.Call("Assign", oldText), "восстановление прежнего текста");
                    current.Set("AutoPlacement", wasAutomatic);
                    if (oldBounds != null) current.Set("BlocksGabarits", oldBounds);
                    RequireSuccess(current.Call("Update"), "восстановление прежних ТТ");
                }
                else if (current.GetBool("IsCreated"))
                    RequireSuccess(current.Call("Delete"), "отмена вставки ТТ");
            }
            using var stored = doc.RequireObject("TechnicalDemand");
            if (stored.GetBool("IsCreated") != existed)
                throw new UserInputException("Изменилось наличие технических требований.");
            if (original == null) return;
            using var restored = stored.RequireObject("Text");
            if (stored.GetBool("AutoPlacement") != wasAutomatic ||
                oldBounds != null && !TechnicalDemandLayout.SameBounds(oldBounds, TechnicalDemandLayout.ReadBounds(stored)) ||
                !original.SequenceEqual(CaptureParagraphs(restored)))
                throw new UserInputException("Текст, нумерация или рамка ТТ отличаются от исходных.");
        }

        changes.Add("Технические требования", Write, Restore);
    }

    // Capture the old document directly, without interpreting foreign markup
    // as a generated template. The native IText copy is the restoration source.
    private static List<(string, int, int, double)> CaptureParagraphs(ComDispatch text)
    {
        var rows = new List<(string, int, int, double)>();
        int count = text.GetInt("Count");
        for (int i = 0; i < count; i++)
        {
            using var row = text.RequireObject("TextLine", i);
            rows.Add((row.Get<string>("Str"), row.GetInt("Numbering"), row.GetInt("Level"),
                Math.Round(row.Get<double>("IndentedLine"), 3)));
        }
        return rows;
    }

    private static ComDispatch CreateHiddenDrawing(ComDispatch owner)
    {
        using var application = owner.RequireObject("Application");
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
        using var text = demand.RequireObject("Text");
        int rows = text.GetInt("Count");
        if (!previous.CanRefit(onCurrentSheet, bounds, rows)) return;
        if (previous.Rows == rows && onCurrentSheet.Matches(bounds) && onCurrentSheet.Top <= available.Top)
        {
            previous.Rectangle = onCurrentSheet;
            return;
        }
        try
        {
            var fitted = TechnicalDemandLayout.Fit(demand, available);
            previous.Rows = text.GetInt("Count");
            previous.Rectangle = fitted;
        }
        catch (Exception primary)
        {
            try
            {
                demand.Set("BlocksGabarits", bounds);
                RequireSuccess(demand.Call("Update"), "восстановление границ ТТ");
                if (!TechnicalDemandLayout.SameBounds(bounds, TechnicalDemandLayout.ReadBounds(demand)))
                    throw new UserInputException("Границы ТТ отличаются от исходных.");
            }
            catch (Exception recovery)
            {
                throw new UserInputException(primary.Message + " Не подтверждено восстановление рамки. " + recovery.Message);
            }
            throw;
        }
    }

    private void WriteParagraphs(ComDispatch text, IReadOnlyList<DemandParagraph> lines, bool heading)
    {
        if (text.GetInt("Count") > 0)
            RequireSuccess(text.Call("Clear"), "очистка содержимого ТТ");
        text.Set("Style", TechnicalDemandStyle);
        Guid? fontId = null;
        for (int i = 0; i < lines.Count; i++)
        {
            var paragraph = lines[i];
            bool title = heading && i == 0;
            using var line = text.Call("Add") as ComDispatch ??
                throw new UserInputException("КОМПАС не создал абзац ТТ.");
            line.Set("Style", TechnicalDemandStyle);
            bool first = true;
            bool restoreFont = false;
            string? baseFont = null;
            foreach (var run in KompasTextRuns.Encode(paragraph.Text))
            {
                using var item = line.Call("Add") as ComDispatch ??
                    throw new UserInputException("КОМПАС не создал текст абзаца ТТ.");
                item.Set("ItemType", run.Type);
                item.Set("NewLine", first);
                if (run.Type == KompasTextRuns.Special) item.Set("Number", KompasTextRuns.RoughnessNumber);
                item.Set("Str", run.Text);
                if (run.Type == KompasTextRuns.Upper) item.Set("SizeFactor", MiddleTextSize);
                if (restoreFont || KompasTextRuns.NeedsFontCheck(run.Text))
                {
                    fontId ??= ComDispatch.FindInterface(typeLibrary, "ITextFont");
                    if (baseFont == null)
                    {
                        // A newly added item has an empty font until its first Update.
                        using var initial = first ? item.Retain() : line.RequireObject("TextItem", 0);
                        using var style = initial.QueryInterface(fontId.Value);
                        baseFont = style.Get<string>("FontName");
                        if (baseFont.Length == 0) baseFont = "GOST type A";
                    }
                    string? replacement = KompasTextRuns.SymbolFont(baseFont, run.Text);
                    if (replacement != null || restoreFont)
                    {
                        using var font = item.QueryInterface(fontId.Value);
                        font.Set("FontName", replacement ?? baseFont);
                    }
                    // The next item inherits the previous font unless explicitly reset.
                    restoreFont = replacement != null;
                }
                RequireSuccess(item.Call("Update"), $"запись текста абзаца {i + 1}");
                first = false;
            }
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
                int kind = item.GetInt("ItemType");
                content.Append(KompasTextRuns.Decode(kind, item.Get<string>("Str"),
                    kind == KompasTextRuns.Special ? item.GetInt("Number") : 0));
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

    internal static void RequireSuccess(object? result, string operation)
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

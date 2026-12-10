using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace KompasDrawingTools;

internal sealed class KompasLegacyDrawing : IDisposable
{
    private const int AutomationApi = 1;
    private const int DocumentObjectType = 124;
    private const int SpecRoughParam = 79;
    private const int SpecRoughTextStyle = 1;
    private const int TextItemParam = 31;
    private const int NewLine = 0x1000;
    private const int TechnicalDemandPart = 1;
    private const int FirstSheet = 1;
    private const int AllParameters = -1;
    private const int MathPointParam = 14;
    private const int RectangleParam = 15;
    private const int RectangleArray = 8;
    private const int TechnicalDemandParam = 78;

    private readonly ComDispatch root;
    private readonly ComDispatch legacy;

    internal KompasLegacyDrawing(ComDispatch drawing)
    {
        root = Connect();
        try { legacy = TransferDocument(root, drawing); }
        catch
        {
            root.Dispose();
            throw;
        }
    }

    internal static void CreateRoughness(ComDispatch drawing, Roughness roughness)
    {
        using var session = new KompasLegacyDrawing(drawing);
        session.WriteRoughness(roughness);
    }

    private void WriteRoughness(Roughness roughness)
    {
        using var parameters = GetParameters(root, SpecRoughParam);
        parameters.Set("style", SpecRoughTextStyle);
        parameters.Set("sign", (byte)roughness.Sign);
        parameters.Set("t", roughness.Brackets);
        parameters.Set("s", roughness.Text);
        RequireSuccess(legacy.Call("ksSpecRough", parameters), "создание объекта «Неуказанная шероховатость»");
    }

    internal void CreateTechnicalDemandText(ComDispatch demand, IReadOnlyList<DemandParagraph> paragraphs)
    {
        using var item = GetParameters(root, TextItemParam);
        using var font = item.Call("GetItemFont") as ComDispatch ??
            throw new UserInputException("КОМПАС не предоставил параметры шрифта технических требований.");

        item.Set("type", (byte)0);
        RequireSuccess(font.Call("SetBitVectorValue", NewLine, true), "подготовка абзаца");
        if (demand.GetBool("IsCreated"))
            RequireSuccess(demand.Call("Delete"), "замена блока технических требований");

        RequireSuccess(legacy.Call("ksOpenTechnicalDemand", null, 0), "открытие блока технических требований");
        try
        {
            foreach (DemandParagraph paragraph in paragraphs)
            {
                item.Set("s", paragraph.Text);
                RequireSuccess(legacy.Call("ksTextLine", item), "запись абзаца технических требований");
            }
        }
        catch
        {
            // A native open block must be closed before the document can be edited again.
            try { legacy.Call("ksCloseTechnicalDemand"); }
            catch (COMException) { }
            throw;
        }

        RequireSuccess(legacy.Call("ksCloseTechnicalDemand"), "запись блока технических требований");
    }

    internal double MeasureText(string text, int style) =>
        Convert.ToDouble(legacy.Call("ksGetTextLength", text, style), CultureInfo.InvariantCulture);

    internal List<SheetRectangle> ReadTechnicalDemandBounds()
    {
        int reference = GetTechnicalDemandReference();
        using var parameters = ReadTechnicalDemandParameters(reference);
        using var rectangles = parameters.Call("GetPGab") as ComDispatch ??
            throw new UserInputException("КОМПАС не предоставил рамки технических требований.");
        int count = Convert.ToInt32(rectangles.Call("ksGetArrayCount"), CultureInfo.InvariantCulture);
        using var rectangle = GetParameters(root, RectangleParam, initialize: false);
        var result = new List<SheetRectangle>();
        for (int i = 0; i < count; i++)
        {
            RequireSuccess(rectangles.Call("ksGetArrayItem", i, rectangle), "чтение рамки технических требований");
            result.Add(ReadRectangle(rectangle));
        }
        return result;
    }

    internal void SetTechnicalDemandBounds(SheetRectangle bounds)
    {
        int reference = GetTechnicalDemandReference();
        using var parameters = ReadTechnicalDemandParameters(reference);
        using var rectangles = root.Call("GetDynamicArray", RectangleArray) as ComDispatch ??
            throw new UserInputException("КОМПАС не создал массив рамок технических требований.");
        try
        {
            using var rectangle = GetParameters(root, RectangleParam, initialize: false);
            using var bottom = GetParameters(root, MathPointParam, initialize: false);
            using var top = GetParameters(root, MathPointParam, initialize: false);
            bottom.Set("x", bounds.Left);
            bottom.Set("y", bounds.Bottom);
            top.Set("x", bounds.Right);
            top.Set("y", bounds.Top);
            RequireSuccess(rectangle.Call("SetpBot", bottom), "задание нижнего угла рамки");
            RequireSuccess(rectangle.Call("SetpTop", top), "задание верхнего угла рамки");
            RequireSuccess(rectangles.Call("ksAddArrayItem", -1, rectangle), "подготовка рамки технических требований");
            RequireSuccess(parameters.Call("SetPGab", rectangles), "задание рамки технических требований");
            RequireSuccess(legacy.Call("ksSetObjParam", reference, parameters, AllParameters), "обновление рамки технических требований");
        }
        finally { rectangles.Call("ksDeleteArray"); }
    }

    private int GetTechnicalDemandReference()
    {
        int reference = Convert.ToInt32(legacy.Call("ksGetReferenceDocumentPartEx", (short)TechnicalDemandPart, FirstSheet),
            CultureInfo.InvariantCulture);
        if (reference == 0)
            throw new UserInputException("Блок технических требований не найден.");
        return reference;
    }

    private ComDispatch ReadTechnicalDemandParameters(int reference)
    {
        var parameters = GetParameters(root, TechnicalDemandParam);
        try
        {
            RequireSuccess(legacy.Call("ksGetObjParam", reference, parameters, AllParameters),
                "чтение параметров технических требований");
            return parameters;
        }
        catch
        {
            parameters.Dispose();
            throw;
        }
    }

    private static SheetRectangle ReadRectangle(ComDispatch rectangle)
    {
        using var lower = rectangle.Call("GetpBot") as ComDispatch ??
            throw new UserInputException("КОМПАС не вернул нижний угол рамки.");
        using var upper = rectangle.Call("GetpTop") as ComDispatch ??
            throw new UserInputException("КОМПАС не вернул верхний угол рамки.");
        return new SheetRectangle(lower.Get<double>("x"), lower.Get<double>("y"),
            upper.Get<double>("x"), upper.Get<double>("y"));
    }

    private static ComDispatch Connect() => ComDispatch.FromRunningObject("KOMPAS.Application.5") ??
        throw new UserInputException("КОМПАС не предоставил доступ к API 5 для записи объекта.");

    private static ComDispatch TransferDocument(ComDispatch application, ComDispatch drawing)
    {
        try
        {
            var transferred = application.Call("TransferInterface", drawing, AutomationApi, 0) as ComDispatch ??
                application.Call("TransferInterface", drawing, AutomationApi, DocumentObjectType) as ComDispatch;
            if (transferred != null)
                return transferred;
        }
        catch (COMException) { }

        using var api7 = application.Call("ksGetApplication7") as ComDispatch;
        using var active = api7?.GetObject("ActiveDocument");
        if (active == null || !active.IsSameObject(drawing))
            throw new UserInputException("Выбранный чертёж недоступен через API 5 КОМПАСа.");

        return application.Call("ActiveDocument2D") as ComDispatch ??
            throw new UserInputException("КОМПАС не предоставил интерфейс активного чертежа.");
    }

    private static ComDispatch GetParameters(ComDispatch application, int type, bool initialize = true)
    {
        var result = application.Call("GetParamStruct", type) as ComDispatch ??
            throw new UserInputException("КОМПАС не создал параметры оформления.");
        try
        {
            if (initialize)
                result.Call("Init");
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static void RequireSuccess(object? result, string operation)
    {
        if (result == null || !Convert.ToBoolean(result, CultureInfo.InvariantCulture))
            throw new UserInputException("КОМПАС не подтвердил операцию «" + operation + "».");
    }

    public void Dispose()
    {
        legacy.Dispose();
        root.Dispose();
    }
}

using System;
using System.Globalization;
using System.Runtime.InteropServices;

namespace KompasDrawingTools;

internal sealed class KompasLegacyDrawing : IDisposable
{
    private const int AutomationApi = 1;
    private const int DocumentObjectType = 124;
    private const int SpecRoughParam = 79;
    private const int SpecRoughTextStyle = 1;

    private readonly ComDispatch root;
    private readonly ComDispatch legacy;

    internal KompasLegacyDrawing(ComDispatch drawing)
    {
        root = Connect();
        try
        {
            using var owner = drawing.RequireObject("Application");
            using var api7 = root.Call("ksGetApplication7") as ComDispatch;
            if (api7 == null || !owner.IsSameObject(api7))
                throw new UserInputException("Для записи через API 5 нужен тот же экземпляр КОМПАСа, в котором открыт чертёж.");
            legacy = TransferDocument(root, drawing);
        }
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

    private static ComDispatch GetParameters(ComDispatch application, int type)
    {
        var result = application.Call("GetParamStruct", type) as ComDispatch ??
            throw new UserInputException("КОМПАС не создал параметры оформления.");
        try
        {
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

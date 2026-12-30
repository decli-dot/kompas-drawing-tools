using System;
using System.Linq;
using System.Runtime.InteropServices;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    private void ReadTubeFeatures(ComDispatch part, ComponentRow row)
    {
        try { row.TubeFeatures = InspectTube(part); }
        catch (Exception ex) when (ex is COMException || ex is UserInputException)
        {
            row.FeatureProblem = "Не удалось проверить фаски и резьбы. Доступен исходный IGES.";
        }
    }

    private (double X,double Y,double Z)? TubeBounds(ComDispatch part)
    {
        using var feature = As(part, "IFeature7");
        foreach (var obj in Objects(feature.GetById(2010, "ResultBodies")))
        {
            using var body = As(obj, "IBody7");
            if (body.GetBool("IsSolid") && BodyBounds(body) is { } b)
                return b;
        }
        return null;
    }

    // These typed collections include renamed operations and operations inside
    // folders. An excluded feature or one beyond the rollback bar is inactive.
    private (int Chamfers, int Threads) InspectTube(ComDispatch part, ExportOptions suppress = ExportOptions.None)
    {
        int Scan(string containerType, string collection, ExportOptions flag)
        {
            using var owner = As(part, containerType, collection);
            using var objects = owner.RequireObject(collection);
            int active = 0;
            for (int i = objects.GetInt("Count") - 1; i >= 0; i--)
            {
                using var operation = objects.RequireObject("Item", i);
                using var feature = As(operation, "IFeature7");
                if (feature.GetBool("Excluded") || feature.GetBool("IsRollBacked")) continue;
                if (!feature.GetBool("Valid") || feature.GetInt("ObjectError") != 0)
                    throw new UserInputException("Проверьте состояние операций трубы.");
                active++;
                if ((suppress & flag) != 0) feature.Set("Excluded", true);
            }
            return active;
        }

        // Work backwards so that a thread referencing a chamfer is handled first.
        int threads = Scan("ISymbols3DContainer", "Threads", ExportOptions.RemoveThreads);
        int chamfers = Scan("IModelContainer", "Chamfers", ExportOptions.RemoveChamfers);
        return (chamfers, threads);
    }

    internal static void VerifyTubeOperations((int Chamfers,int Threads) before,(int Chamfers,int Threads) after,
        ExportOptions options)
    {
        bool chamfers=options.HasFlag(ExportOptions.RemoveChamfers);
        bool threads=options.HasFlag(ExportOptions.RemoveThreads);
        if (after==(chamfers ? 0 : before.Chamfers,threads ? 0 : before.Threads)) return;
        if (threads && !chamfers && after.Chamfers<before.Chamfers)
            throw new TubePreparationException("Вместе с резьбой отключены зависимые фаски. "+
                $"Активных операций фаски было {before.Chamfers}, осталось {after.Chamfers}.",options);
        if (chamfers && !threads && after.Threads<before.Threads)
            throw new TubePreparationException("Вместе с фасками отключены зависимые резьбы. "+
                $"Активных резьб было {before.Threads}, осталось {after.Threads}.",options);
        throw new UserInputException("Не удалось исключить только выбранные операции. Проверьте зависимости модели.");
    }

    // Called only on the privately opened M3D copy, in the chosen embodiment.
    private void SimplifyTube(ComDispatch model, ComDispatch part, ExportChoice choice, ExportResult result)
    {
        var before = choice.Row.TubeFeatures;
        if (InspectTube(part) != before)
            throw new UserInputException("Операции в файле отличаются от сборки. Обновите состав.");
        bool chamfers = choice.Options.HasFlag(ExportOptions.RemoveChamfers);
        bool threads = choice.Options.HasFlag(ExportOptions.RemoveThreads);
        var original = TubeBounds(part);
        InspectTube(part, choice.Options);
        if (!Convert.ToBoolean(model.Call("RebuildDocument")))
            throw new UserInputException("Не удалось перестроить трубу после исключения операций.");
        using var rebuilt = model.RequireObject("TopPart");
        using var feature = As(rebuilt, "IFeature7");
        VerifyTubeOperations(before,InspectTube(rebuilt),choice.Options);
        if (!feature.GetBool("Valid") || feature.GetInt("ObjectError") != 0 ||
            Objects(feature.GetById(2010, "ResultBodies")).Count(IsSolid) != 1)
            throw new UserInputException("После упрощения трубы не подтверждено одно исправное тело. Проверьте зависимости модели.");
        if (chamfers) result.Notes.Add($"Исключено операций фаски при экспорте IGES · {before.Chamfers}");
        if (threads) result.Notes.Add($"Исключено резьб при экспорте IGES · {before.Threads}");
        CheckTubeSize(rebuilt,choice.Row,original,TubeBounds(rebuilt),result);

        bool IsSolid(ComDispatch item)
        {
            using var body = As(item, "IBody7");
            return body.GetBool("IsSolid");
        }
    }
}

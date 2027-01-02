using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    // A saved variant is a named child of one execution. Adjacent indices,
    // the document title and even equal stock lengths are not identities.
    internal static int? TubeBlankIndex(int source,int count,
        Func<int,(bool Variant,bool Own,string Name,bool Same)> read)
    {
        if (source<0 || source>=count) throw InvalidTubeBlank();
        int? found=null;
        for (int i=0;i<count;i++)
        {
            var item=read(i);
            if (!item.Variant || !item.Own || !string.Equals(item.Name.Trim().Replace('ё','е').Replace('Ё','Е'),
                "Развертка",StringComparison.OrdinalIgnoreCase)) continue;
            if (!item.Same || found.HasValue) throw InvalidTubeBlank();
            found=i;
        }
        return found;
    }

    private static UserInputException InvalidTubeBlank() =>
        new("Не подтверждён вариант «Развёртка» выбранного исполнения трубы. Проверьте вариант и перестройте модель.");

    private static int? TubeBlankIndex(ComDispatch manager,int source,CancellationToken token)
    {
        using var parent=manager.RequireObject("Embodiment",source);
        string Number(int index) => ExportFiles.CleanMarking(
            manager.Call("GetEmbodimentMarking",index,7,false) as string ?? "");
        string marking=Number(source);
        bool left=parent.GetBool("LeftHandedCS");
        return TubeBlankIndex(source,manager.GetInt("EmbodimentCount"),i=>
        {
            token.ThrowIfCancellationRequested();
            using var item=manager.RequireObject("Embodiment",i);
            if (!item.GetBool("IsVariant")) return (false,false,"",false);
            using var owner=item.GetObject("Owner");
            if (i!=source && (owner==null || !owner.IsSameObject(parent))) return (true,false,"",false);
            return (true,true,item.Get<string>("VariantName") ?? "",left==item.GetBool("LeftHandedCS") &&
                string.Equals(marking,Number(i),StringComparison.OrdinalIgnoreCase));
        });
    }

    // Always work in a private M3D. KOMPAS can return a previously cached
    // version of the stock immediately after SetCurrentEmbodiment.
    private (int Index,double Length)? SelectTubeBlank(ComDispatch doc,ComDispatch model,
        ComDispatch part,string path,bool privatePart,ComponentRow row,CancellationToken token,Action<ComDispatch>? inspectBlank=null)
    {
        if (!privatePart || doc.GetBool("ReadOnly") || doc.GetBool("Visible") ||
            !string.Equals(doc.Get<string>("PathName"),path,StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path,row.FileName,StringComparison.OrdinalIgnoreCase)) throw InvalidTubeBlank();
        using var versions=As(part,"IEmbodimentsManager");
        int source=versions.GetInt("CurrentEmbodimentIndex");
        int? blank=TubeBlankIndex(versions,source,token);
        if (blank is not int index)
        {
            // A straight tube made from sheet may already have a measured
            // axial span. Never send a bent frame in place of a missing blank.
            if (row.TubeBlank==null && row.MeasuredLengthMm is >0) return null;
            throw InvalidTubeBlank();
        }
        token.ThrowIfCancellationRequested();
        if (index!=source && !Convert.ToBoolean(versions.Call("SetCurrentEmbodiment",index)))
            throw InvalidTubeBlank();
        if (versions.GetInt("CurrentEmbodimentIndex")!=index ||
            !Convert.ToBoolean(model.Call("RebuildDocument"))) throw InvalidTubeBlank();
        token.ThrowIfCancellationRequested();
        SaveCopy(doc,path);
        using var active=model.RequireObject("TopPart");
        using var current=As(active,"IEmbodimentsManager");
        using var feature=As(active,"IFeature7");
        if (current.GetInt("CurrentEmbodimentIndex")!=index || TubeBlankIndex(current,source,token)!=index ||
            !feature.GetBool("Valid") || feature.GetInt("ObjectError")!=0) throw InvalidTubeBlank();
        double? length=null;
        foreach (var obj in Objects(feature.GetById(2010,"ResultBodies")))
        {
            token.ThrowIfCancellationRequested();
            using var body=As(obj,"IBody7");
            if (!body.GetBool("IsSolid")) continue;
            if (length.HasValue || BodyBounds(body) is not { } box ||
                row.Spec.AxialMillimeters(box.X,box.Y,box.Z) is not double span ||
                !(span>0 && span<double.PositiveInfinity))
                throw new UserInputException("Вариант «Развёртка» должен содержать одну прямую трубу с сечением по материалу.");
            length=Math.Round(span,6);
            inspectBlank?.Invoke(body);
        }
        if (length is not >0) throw InvalidTubeBlank();
        return (index,length.Value);
    }

    // Read after grouping so repeated occurrences use a single private copy.
    // A verified second walk can reuse only a measurement of the same source.
    private void ReadTubeBlanks(AssemblyComposition data,AssemblyComposition? previous,
        ComDispatch docs,ComDispatch original,CancellationToken token)
    {
        foreach (var row in data.Rows)
        {
            if (!row.CheckTubeBlank || !row.CanIges) continue;
            token.ThrowIfCancellationRequested();
            try
            {
                var value=data.PreviousTubeBlank(row,previous);
                if (value==null)
                    WithComponentModel(docs,original,row,(doc,model,part,_,path,owned)=>
                        value=SelectTubeBlank(doc,model,part,path,owned,row,token),token:token);
                if (value==null) continue;
                row.TubeBlank=value;
                StockChecks.TubeLength(row,row.DeclaredLengthMm,value.Value.Length);
                row.LengthSource="по варианту «Развёртка»";
                row.CaptionIssue=StockChecks.LengthIssue(row,row.TubeLengthMm);
                StockChecks.CheckTubeVolume(row);
            }
            catch (Exception ex) when (ex is UserInputException or IOException or UnauthorizedAccessException or InvalidCastException ||
                ex is COMException && !AssemblyUnavailableException.Shared(ex))
            {
                row.Problem="Не удалось проверить заготовку трубы. "+ex.Message;
            }
        }
    }
}

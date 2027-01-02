using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace KompasDrawingTools;

// An insertion can bind its own numeric inputs to a single M3D execution.
// Store only finite values for this operation. Never import expressions.
internal sealed class FlatParameters
{
    private readonly Dictionary<string,(int Type,double Value)> values = new(StringComparer.Ordinal);

    internal bool Add(string name, int type, double value)
    {
        if (string.IsNullOrWhiteSpace(name) || values.ContainsKey(name) ||
            double.IsNaN(value) || double.IsInfinity(value)) return false;
        values.Add(name,(type,value));
        return true;
    }

    internal bool Matches(FlatParameters? other)
    {
        if (other == null || values.Count == 0 || values.Count != other.values.Count) return false;
        foreach (var entry in values)
            if (!other.values.TryGetValue(entry.Key,out var value) || value.Type != entry.Value.Type ||
                !Same(value.Value,entry.Value.Value)) return false;
        return true;
    }

    private static bool Same(double a,double b) =>
        Math.Abs(a-b) <= 1e-10 * Math.Max(1,Math.Max(Math.Abs(a),Math.Abs(b)));

    // Only direct numeric inputs of type ksVariableDouble can be overridden.
    // A driven dimension, a formula or a link stays under control of the model.
    internal bool TryValue(string name,int type,double current,out double? update)
    {
        update=null;
        if (!values.TryGetValue(name,out var input) || input.Type!=type ||
            double.IsNaN(current) || double.IsInfinity(current)) return false;
        if (Same(current,input.Value)) return true;
        if (type!=3) return false;
        update=input.Value;
        return true;
    }

    internal static bool Literal(string? expression) =>
        double.TryParse(expression?.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out double n) &&
        !double.IsNaN(n) && !double.IsInfinity(n);

    internal static bool SameVolume(double? expected,double? actual) =>
        expected is >0 and <double.PositiveInfinity && actual is >0 and <double.PositiveInfinity &&
        Math.Abs(actual.Value-expected.Value) <= expected.Value*1e-7;

    internal (bool Plane,double Area)[]? Faces;
    internal bool MatchesFaces((bool Plane,double Area)[] actual) =>
        Faces is { Length: >0 } expected && expected.Length==actual.Length &&
        expected.Zip(actual,(a,b)=>a.Plane==b.Plane && a.Area>0 && b.Area>0 &&
            Math.Abs(a.Area-b.Area)<.0001).All(same=>same);

    internal int Count => values.Count;
}

internal sealed partial class KompasAssembly
{
    internal static bool CanFitFlat(ComponentRow row) =>
        row.Kind==ComponentKind.Part && row.CanDxf && row.Spec.MeasuredSheet && !row.Sheet &&
        row.Occurrence.HasValue && row.PartPath.Length>0 && row.Embodiment==0 && !row.AssemblyMachining &&
        !row.HasBodies && row.ProfileKey!=null && !row.ProfileKey.StartsWith("Chamfer/",StringComparison.Ordinal) &&
        !row.Rectangle && !row.FlangePart && row.Flange==null && row.Blank==null && !row.RolledShell &&
        !row.SourceChanged && !row.PartiallyLoaded && !row.MissingLink &&
        row.ModelThickness is >0 and <double.PositiveInfinity && row.Amount.M3 is >0 and <double.PositiveInfinity;

    private bool OneExecution(ComDispatch part)
    {
        using var versions=As(part,"IEmbodimentsManager");
        return versions.GetInt("EmbodimentCount")==1 && versions.GetInt("CurrentEmbodimentIndex")==0;
    }

    private FlatParameters? ReadFlatInputs(ComDispatch feature,CancellationToken token)
    {
        var inputs=new FlatParameters();
        foreach (var entity in feature.GetOptionalObjects("Variables",true,false))
        {
            token.ThrowIfCancellationRequested();
            using var variable=As(entity,"IVariable7");
            if (!variable.GetBool("External") || !inputs.Add(variable.Get<string>("Name"),
                variable.GetInt("VariableType"),variable.Get<double>("Value"))) return null;
        }
        return inputs.Count==0 ? null : inputs;
    }

    // Opening the hidden working copy changes ActiveDocument. Resolve the live
    // insertion, reference and update stamp before that happens.
    private FlatParameters? FlatInputs(ComDispatch doc,AssemblyComposition tree,ComponentRow row,CancellationToken token)
    {
        FlatParameters? result=null;
        WithCurrentPart(doc,tree,row,token,part =>
        {
            try
            {
                if (!part.GetBool("Detail") || part.GetBool("IsLocal") ||
                    !string.Equals(part.Get<string>("FileName"),WorkingModel(row.FileName),StringComparison.OrdinalIgnoreCase) ||
                    part.Call("IsLocalResultExist",false) is not false || !OneExecution(part) ||
                    !FlatParameters.SameVolume(row.Amount.M3,ReadAmount(part).M3)) return;
                using var feature=As(part,"IFeature7");
                if (feature.GetBool("Valid") && feature.GetInt("ObjectError")==0)
                {
                    var inputs=ReadFlatInputs(feature,token);
                    if (row.Sheet && inputs!=null) inputs.Faces=SheetFaces(feature,token);
                    result=inputs;
                }
            }
            catch (COMException ex) when (!AssemblyUnavailableException.Shared(ex)) { }
            catch (InvalidCastException) { }
        });
        return result;
    }

    private CuttingDxf? ReadSingleFlat(ComDispatch part,ComDispatch feature,ComponentRow check,
        out double? volume,CancellationToken token)
    {
        int count=0;
        volume=null;
        CuttingDxf? flat=null;
        foreach (var obj in Objects(feature.GetById(2010,"ResultBodies")))
        {
            token.ThrowIfCancellationRequested();
            using var solid=As(obj,"IBody7");
            if (!solid.GetBool("IsSolid")) continue;
            count++;
            volume=ReadAmount(solid).M3;
            flat=InspectFlatBody(part,solid,check,volume);
        }
        if (count!=1) throw new UserInputException("Изменилось число тел. Обновите состав.");
        return flat;
    }

    private (bool Plane,double Area)[] SheetFaces(ComDispatch feature,CancellationToken token)
    {
        var faces=new List<(bool Plane,double Area)>();
        foreach (var item in Objects(feature.Get<object>("ModelObjects",6)))
        {
            token.ThrowIfCancellationRequested();
            using var face=As(item,"IFace");
            faces.Add((face.GetBool("IsPlanar"),Convert.ToDouble(face.Call("GetArea",1))));
        }
        return faces.OrderBy(f=>f.Plane).ThenBy(f=>f.Area).ToArray();
    }

    private const string SheetMismatch =
        "Геометрия листовой вставки отличается от файла детали. Проверьте исполнение и внешние переменные.";

    private void FitPrivateSheet(ComDispatch doc,ComDispatch model,ComDispatch part,ComDispatch feature,
        string source,FlatParameters inputs,ComponentRow row,ExportResult result,CancellationToken token)
    {
        if (!ApplyFlatInputs(doc,model,part,feature,source,inputs,row,token))
            throw new UserInputException(SheetMismatch);
        SaveCopy(doc,source);
        using var rebuilt=model.RequireObject("TopPart");
        using var updated=As(rebuilt,"IFeature7");
        var check=row.ForBranch(1);
        check.ModelThickness=null;
        ReadSheet(rebuilt,check,token);
        if (!check.Sheet || check.ModelThickness is not double gauge || Math.Abs(gauge-row.ModelThickness!.Value)>.0001 ||
            !MatchesFlatInputs(rebuilt,updated,inputs,row,token) ||
            !inputs.MatchesFaces(SheetFaces(updated,token)))
            throw new UserInputException(SheetMismatch);
        result.Notes.Add("Копия листовой детали перестроена по переменным вставки. Толщина, объём и площади граней проверены.");
    }

    private bool MatchesFlatInputs(ComDispatch rebuilt,ComDispatch updated,FlatParameters inputs,
        ComponentRow row,CancellationToken token) =>
        OneExecution(rebuilt) && updated.GetBool("Valid") && updated.GetInt("ObjectError")==0 &&
        rebuilt.GetBool("LeftHandedCS")==row.Occurrence?.LeftHanded &&
        inputs.Matches(ReadFlatInputs(updated,token)) &&
        FlatParameters.SameVolume(row.Amount.M3,ReadAmount(rebuilt).M3);

    private bool ApplyFlatInputs(ComDispatch doc,ComDispatch model,ComDispatch part,ComDispatch feature,
        string source,FlatParameters inputs,ComponentRow row,CancellationToken token)
    {
        bool SafeCopy() => AssemblyScratch.CanSavePart(source,ownedPartCopies) && !doc.GetBool("Visible") && !doc.GetBool("ReadOnly") &&
            !string.Equals(source,row.FileName,StringComparison.OrdinalIgnoreCase) &&
            string.Equals(source,doc.Get<string>("PathName"),StringComparison.OrdinalIgnoreCase);
        if (!SafeCopy() || !OneExecution(part)) return false;
        bool left=part.GetBool("LeftHandedCS");
        if (row.Occurrence?.LeftHanded!=left) return false;
        var seen=new HashSet<string>(StringComparer.Ordinal);
        int changes=0;
        // Edit the definition in the private document. The array of exposed
        // values alone can change without rebuilding the underlying solid.
        foreach (var entity in feature.GetOptionalObjects("Variables",false,false))
        {
            token.ThrowIfCancellationRequested();
            using var variable=As(entity,"IVariable7");
            if (!variable.GetBool("External")) continue;
            string name=variable.Get<string>("Name");
            if (!seen.Add(name) || !inputs.TryValue(name,variable.GetInt("VariableType"),
                variable.Get<double>("Value"),out var update)) return false;
            if (!update.HasValue) continue;
            if (variable.GetBool("ReadOnly") || variable.GetBool("Information") ||
                variable.GetOptional("LinkDocumentName") is not (null or "") ||
                variable.GetOptional("LinkVariableName") is not (null or "") ||
                !FlatParameters.Literal(variable.GetOptional("Expression") as string)) return false;
            variable.Set("Expression",update.Value.ToString("R",CultureInfo.InvariantCulture));
            changes++;
        }
        token.ThrowIfCancellationRequested();
        if (changes==0 || seen.Count!=inputs.Count || !SafeCopy() ||
            !Convert.ToBoolean(model.Call("RebuildDocument")) || !SafeCopy()) return false;
        return true;
    }

    private CuttingDxf? FitPrivateFlat(ComDispatch doc,ComDispatch model,ComDispatch part,ComDispatch feature,
        string source,FlatParameters inputs,ComponentRow row,ExportResult result,bool details,CancellationToken token)
    {
        if (!ApplyFlatInputs(doc,model,part,feature,source,inputs,row,token)) return null;
        using var rebuilt=model.RequireObject("TopPart");
        using var updated=As(rebuilt,"IFeature7");
        if (!MatchesFlatInputs(rebuilt,updated,inputs,row,token)) return null;
        var check=row.ForBranch(1);
        var flat=ReadSingleFlat(rebuilt,updated,check,out double? volume,token);
        if (flat==null || check.ProfileKey!=row.ProfileKey || check.Rectangle || check.Blank!=null ||
            check.Flange!=null || !FlatParameters.SameVolume(row.Amount.M3,volume) ||
            check.ModelThickness is not double depth || Math.Abs(depth-row.ModelThickness!.Value)>.0001) return null;
        if (details) result.Solid=SolidMesh(rebuilt,row,token);
        result.Notes.Add("Временная копия перестроена по внешним переменным вставки. Толщина, объём и контур совпадают со сборкой.");
        return flat;
    }
}

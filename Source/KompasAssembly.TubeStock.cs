using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

// The steel specification belongs to the current body. Neither BodyId nor
// the material of a similar profile in a different embodiment is evidence.
internal sealed class TubeStock
{
    internal readonly string Material;
    internal readonly ProductMaterial Spec;
    private readonly double? statedLength;
    internal readonly bool LocalProfile;

    private TubeStock(string material,double? length,bool localProfile)
    {
        LocalProfile=localProfile;
        Material=material;
        Spec=new ProductMaterial(material);
        statedLength=length;
    }

    internal static TubeStock? FromProfile(bool inherited,string profile,string section,string steel,string length)
        => inherited ? Parse(profile,section,steel,length,false) : null;

    // A local material is not evidence for an inherited profile (or vice versa).
    // Accept a local rectangular profile only after checking the steel on this
    // body. The separate B-rep check must then establish a straight tube.
    internal static TubeStock? FromBody(ComponentRow row,string profile,string section,string steel,string length)
    {
        static string Normalize(string s) => Regex.Replace(s.Trim(),@"\s+"," ").ToUpperInvariant();
        if (!row.CreatedByEasySteel || row.Kind!=ComponentKind.Body || !row.IsItem ||
            !row.Spec.FlatCandidate || row.Problem!="" || Normalize(row.Material)!=Normalize(steel)) return null;
        var stock=Parse(profile,section,steel,length,true);
        return stock?.Spec.ProfileSection!=null && stock.statedLength.HasValue ? stock : null;
    }

    private static TubeStock? Parse(string profile,string section,string steel,string length,bool local)
    {
        var prefix=Regex.Match(profile.Trim(),@"^Труб[аы]\b",RegexOptions.IgnoreCase);
        if (!prefix.Success) return null;
        // L in the section designation can describe the supplied blank.
        // Never substitute it for the body's separate length property.
        var size=Regex.Match(section.Trim(),
            @"^(?:(?<round>@130|[Ø⌀Ф])|(?<rect>@131))?\s*(?<size>\d+(?:[.,]\d+)?(?:\s*[xх×*]\s*\d+(?:[.,]\d+)?){1,2})(?:\s+L\s*=\s*(?<nominal>\d+(?:[.,]\d+)?)\s*(?:мм|mm)?)?$",
            RegexOptions.IgnoreCase);
        if (!size.Success) return null;
        string grade=Regex.Replace(steel.Trim(),@"^Сталь\s+","",RegexOptions.IgnoreCase);
        if (grade.Length==0 || grade.Contains(";") || grade.Contains("$") || profile.Contains(";")) return null;
        string suffix=profile.Trim().Substring(prefix.Length).Trim();
        string material="Труба "+size.Groups["size"].Value+(suffix.Length==0 ? "" : " "+suffix)+";"+grade;
        double? mm=KompasAssembly.ProfileMillimetres(length);
        if (length.Trim().Length!=0 && mm==null) return null;
        if (size.Groups["nominal"].Success && (mm==null || KompasAssembly.ProfileMillimetres(size.Groups["nominal"].Value)==null))
            return null;
        var stock=new TubeStock(material,mm,local);
        var spec=stock.Spec;
        if (!spec.Pipe || spec.Grade.Length==0 || spec.SectionAreaMm2 is not (>0 and <double.PositiveInfinity) ||
            size.Groups["round"].Success && !spec.RoundPipe ||
            size.Groups["rect"].Success && spec.ProfileSection==null) return null;
        return stock;
    }

    internal bool Matches(double diameter,double wall) =>
        Spec.OuterDiameter is double d && Spec.WallThickness is double t &&
        Math.Abs(diameter-d)<.001 && Math.Abs(wall-t)<.001;

    // Use independently measured length for the saw, retaining model material
    // and IGES eligibility on the original row.
    internal void Confirm(ComponentRow row,double length,bool straightVerified=false)
    {
        if (LocalProfile && (!straightVerified || statedLength is not double given ||
            Math.Abs(given-length)>.001 || row.Amount.M3 is not (>0 and <double.PositiveInfinity) ||
            StockChecks.CaptionLength(row.BodyName) is double caption && Math.Abs(caption-length)>.001)) return;
        if (!row.CreatedByEasySteel || row.Kind!=ComponentKind.Body || !row.IsItem ||
            !(length>0 && length<double.PositiveInfinity) ||
            statedLength is double mm && ProductMaterial.RoundDimension(mm)!=ProductMaterial.RoundDimension(length)) return;
        row.CuttingTube=this;
        row.MissingTubeStock="";
        StockChecks.TubeLength(row,null,length);
        if (statedLength.HasValue) row.LengthSource="по телу и свойству «Длина профиля»";
    }
}

internal sealed partial class KompasAssembly
{
    private sealed class StockFields : IDisposable
    {
        internal readonly ComponentInspections? Current, Previous;

        internal StockFields(ComponentInspections? current=null,ComponentInspections? previous=null) =>
            (Current,Previous)=(current,previous);

        internal ComDispatch? Length, Billet, Section, Profile, Steel, Grade;
        private readonly Dictionary<string,StockFields> children=new(StringComparer.OrdinalIgnoreCase);
        // Lives for one traversal of this owning document only. A different
        // assembly state, stock file or execution must be inspected again.
        internal readonly Dictionary<string,BeamStock> Beams=new(StringComparer.Ordinal);
        private Action? load;
        internal Action? CloseOwner;

        // A nested A3D can define user properties missing from the top document.
        // Resolve only the current branch, once per owner, and only for a stock
        // candidate. Never borrow a VALUE from an assembly or a sibling body.
        internal StockFields Branch(string path,Action<StockFields> read)
        {
            if (!children.TryGetValue(path,out var nested))
            {
                nested=new StockFields(Current,Previous);
                children.Add(path,nested);
                nested.load=()=>
                {
                    Resolve();
                    nested.Length=Length?.Retain();
                    nested.Section=Section?.Retain();
                    nested.Profile=Profile?.Retain();
                    nested.Steel=Steel?.Retain();
                    nested.Grade=Grade?.Retain();
                    if (Length==null || Section==null || Profile==null || Steel==null && Grade==null)
                        read(nested);
                };
                nested.Billet=Billet?.Retain();
            }
            return nested;
        }

        internal StockFields Resolve()
        {
            load?.Invoke();
            load=null;
            return this;
        }

        internal void Add(ComDispatch property)
        {
            string name=property.Get<string>("Name").Trim();
            switch (name.ToLowerInvariant())
            {
                case "длина профиля": Length??=property.Retain(); break;
                case "сечение": Section??=property.Retain(); break;
                case "наименование профиля гост, ту": Profile??=property.Retain(); break;
                case "наименование или марка металла гост, ту": Steel??=property.Retain(); break;
                case "наименование материала": Grade??=property.Retain(); break;
                default: if (ProductMaterial.BilletField(name)) Billet??=property.Retain(); break;
            }
        }

        public void Dispose()
        {
            // One failed Close must not leave other hidden owners open.
            Exception? failure=null;
            void Release(Action action)
            {
                try { action(); }
                catch (Exception ex) { if (failure==null || AssemblyUnavailableException.Shared(ex)) failure=ex; }
            }
            foreach (var child in children.Values) Release(child.Dispose);
            foreach (var field in new[]{Length,Billet,Section,Profile,Steel,Grade})
                if (field!=null) Release(field.Dispose);
            if (CloseOwner!=null) Release(CloseOwner);
            if (failure!=null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private (string? Key,bool Left) SteelBodyIdentity(ComDispatch part,ComDispatch body,ComponentRow row,
        StockFields fields,(double X,double Y,double Z)? bounds)
    {
        if (fields.Current?.Clean!=true || !row.CreatedByEasySteel || bounds==null ||
            !row.Amount.Kg.HasValue || !row.Amount.M3.HasValue) return default;
        try
        {
            // A cut in the enclosing assembly need not change the nested
            // file. Require an explicit negative result for every insertion.
            if (row.PartPath.Length!=0 && part.Call("IsLocalResultExist",false) is not false) return default;
            bool left=part.GetBool("LeftHandedCS");
            using var feature=As(body,"IFeature7");
            string? key=fields.Current.BodyIdentity(row,body.GetInt("Reference"),
                Convert.ToInt64(feature.Get<object>("UpdateStamp")),left,bounds.Value);
            return (key,left);
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException ||
            ex is COMException && !AssemblyUnavailableException.Shared(ex)) { return default; }
    }

    private void ReadOwnerFields(string path,StockFields fields)
    {
        path = WorkingModel(path);
        using var docs=application.RequireObject("Documents");
        using var existing=docs.GetObject("Item",path);
        using var manager=As(application,"IPropertyMng");
        if (existing!=null)
        {
            ReadStockFields(manager,existing,fields);
            return;
        }
        using var previous=application.GetObject("ActiveDocument");
        if (previous==null) return;
        int messages=application.GetInt("HideMessage");
        WithCleanup(()=>
        {
            application.Set("HideMessage",2);
            ComDispatch? opened;
            try { opened=docs.Call("Open",path,false,true) as ComDispatch; }
            catch (COMException ex) when (!AssemblyUnavailableException.Shared(ex)) { return; }
            using var doc=opened;
            if (doc==null || doc.GetBool("Visible") || doc.IsSameObject(previous) ||
                !string.Equals(path,doc.Get<string>("PathName"),StringComparison.OrdinalIgnoreCase)) return;
            // Keep definitions alive until all descendants have read their
            // own values. KOMPAS invalidates IProperty on closing the owner.
            var owner=doc.Retain();
            var active=previous.Retain();
            fields.CloseOwner=()=>
            {
                using (active)
                using (owner) CloseHidden(owner,active);
            };
            if (doc.GetBool("Active") && !previous.GetBool("Active")) previous.Set("Active",true);
            if (doc.GetBool("ReadOnly") && doc.GetInt("DocumentType") is AssemblyType or PartType)
                ReadStockFields(manager,doc,fields);
        },()=>application.Set("HideMessage",messages));
    }

    private TubeStock? BodyTube(ComDispatch body,ComponentRow row,StockFields fields)
    {
        if (fields.Section==null || fields.Profile==null || fields.Steel==null && fields.Grade==null) return null;
        try
        {
            using var mass=As(body,"IMassInertiaParam7");
            bool inherited=mass.GetBool("SourceData");
            if (!inherited && !row.Spec.FlatCandidate) return null;
            using var keeper=As(body,"IPropertyKeeper");
            string Read(ComDispatch? field) => field==null ? "" : ReadProperty(keeper,field);
            string steel=Read(fields.Steel);
            if (steel=="") steel=Read(fields.Grade);
            string profile=Read(fields.Profile), section=Read(fields.Section), length=Read(fields.Length);
            return inherited ? TubeStock.FromProfile(true,profile,section,steel,length) :
                TubeStock.FromBody(row,profile,section,steel,length);
        }
        catch (COMException ex) when (!AssemblyUnavailableException.Shared(ex)) { return null; }
        catch (InvalidCastException) { return null; }
    }
}

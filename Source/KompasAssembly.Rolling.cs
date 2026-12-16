using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    // v23 exposes "Обечайка" separately from both SheetMetalBodies and
    // "Линейчатая обечайка". A round face or a part name alone is insufficient.
    private void ReadRolledShells(ComDispatch part,ComponentRow owner,List<ComponentRow> bodies,bool detail)
    {
        try
        {
            using var sheet=As(part,"ISheetMetalContainer");
            using var shells=sheet.GetObject("SheetMetalRuledShells");
            if (shells==null) return;
            int count=shells.GetInt("Count");
            for(int i=0;i<count;i++)
            {
                using var operation=shells.RequireObject("Item",i);
                using var feature=As(operation,"IFeature7");
                if (feature.GetBool("Excluded") || feature.GetBool("IsRollBacked")) continue;
                double? gauge=null;
                try
                {
                    using var baseSheet=As(operation,"ISheetMetalBody");
                    gauge=baseSheet.Get<double>("Thickness");
                }
                catch (Exception ex) when (ex is COMException or InvalidCastException) { }
                if (detail && bodies.Count==1) Mark(owner,gauge);
                else
                {
                    foreach (var item in Objects(feature.GetById(2010,"ResultBodies")))
                    {
                        using var solid=As(item,"IBody7");
                        int id=solid.GetInt("FinalBodyId");
                        var target=bodies.Find(b=>b.BodyId==id);
                        if (target!=null) Mark(target,gauge);
                    }
                }
            }
            void Mark(ComponentRow target,double? gauge)
            {
                if (!BendRules.MetalSheet(target)) return;
                target.RolledShell=true;
                target.Sheet=true;
                target.HasBends=false;
                target.Rectangle=false;
                target.ProfileKey=null;
                target.FlatIssue="";
                target.Blank=null;
                target.Flange=null;
                target.Dimensions="";
                target.Unfold=owner.Unfold;
                if (gauge>0) target.ModelThickness=gauge;
                if (owner!=target && detail) owner.Sheet=true;
            }
            if (count==0) return;
            using var partFeature=As(part,"IFeature7");
            foreach (var item in Objects(partFeature.GetById(2010,"ResultBodies")))
            {
                using var solid=As(item,"IBody7");
                if (!solid.GetBool("IsSolid")) continue;
                var target=detail && bodies.Count==1 ? owner : bodies.Find(b=>b.BodyId==solid.GetInt("BodyId"));
                if (target==null || !target.RolledShell) continue;
                target.RollDiameter=MeasureRolling(solid,target.ModelThickness ?? target.Spec.Thickness);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UserInputException)
        {
            // Older containers may not expose this collection. When the operation
            // was identified, a missing diameter is reported by StockChecks.
        }
    }

    internal readonly struct CylinderSkin
    {
        internal readonly double Radius, Span;
        private readonly double[] origin, axis;
        internal CylinderSkin(double r,double[] center,double[] direction,double span=0)
            => (Radius,origin,axis,Span)=(r,center,direction,span);
        internal bool SeamPlane(double[] placement, double thickness)
        {
            double angle = 0, offset = 0;
            for (int i = 0; i < 3; i++)
            {
                angle += placement[8+i] * axis[i];
                offset += placement[8+i] * (origin[i] - placement[12+i]);
            }
            return Math.Abs(angle) < 1e-6 && Math.Abs(offset) <= thickness + .001;
        }
        internal bool Coaxial(CylinderSkin other)
        {
            double dot=0, along=0;
            for (int i=0;i<3;i++)
            {
                dot+=axis[i]*other.axis[i];
                along+=(other.origin[i]-origin[i])*axis[i];
            }
            if (Math.Abs(dot)<1-1e-8) return false;
            for (int i=0;i<3;i++)
                if (Math.Abs(other.origin[i]-origin[i]-along*axis[i])>.01) return false;
            return true;
        }

        // ParamV origins can be on opposite ends. Project both endpoints of
        // the second cylinder onto this axis before taking the stock envelope.
        internal double? AxialSpan(CylinderSkin other)
        {
            if (!(Span>0 && other.Span>0) || !Coaxial(other)) return null;
            double start=0,direction=0;
            for (int i=0;i<3;i++)
            {
                start+=(other.origin[i]-origin[i])*axis[i];
                direction+=axis[i]*other.axis[i];
            }
            double end=start+direction*other.Span;
            double lo=Math.Min(start,end),hi=Math.Max(start,end);
            if (Math.Min(hi,Span)-Math.Max(lo,0)<=.001) return null;
            return Math.Max(hi,Span)-Math.Min(lo,0);
        }
    }

    internal static double? RollingDiameter(List<CylinderSkin> skins,double? gauge)
    {
        if (!(gauge>0)) return null;
        var diameters=(from inner in skins from outer in skins
            where inner.Radius<outer.Radius && Math.Abs(outer.Radius-inner.Radius-gauge.Value)<.001
                && inner.Coaxial(outer)
            select Math.Round(2*inner.Radius,6)).Distinct().ToArray();
        return diameters.Length==1 ? diameters[0] : null;
    }

    private double? MeasureRolling(ComDispatch solid,double? gauge)
        => RollingDiameter(CylinderSkins(solid),gauge);

    // The largest plane of a rolled cylinder is often the annular end.
    // KOMPAS can report Unfold=true there and still project the rolled part.
    // Use the longitudinal seam, then read the rebuilt solid and require a
    // pair of matching flat faces at sheet thickness before accepting any DXF.
    private CuttingDxf UnrollShell(ComDispatch doc, ComDispatch parameters, int? id, ComponentRow row)
    {
        if (doc.GetInt("DocumentType") != PartType || doc.GetBool("Visible") || doc.GetBool("ReadOnly"))
            throw new UserInputException("Для развёртки обечайки нужна отдельная деталь M3D.");
        if (row.RollDiameter is not double diameter || (row.ModelThickness ?? row.Spec.Thickness) is not double gauge)
            throw new UserInputException("Не определены размеры обечайки. Проверьте диаметр и толщину листа.");
        using var model = As(doc, "IKompasDocument3D");
        ComDispatch FindSolid(ComDispatch top)
        {
            using var feature = As(top, "IFeature7");
            foreach (var obj in Objects(feature.GetById(2010, "ResultBodies")))
            {
                using var solid = As(obj, "IBody7");
                if (solid.GetBool("IsSolid") && (id == null || solid.GetInt("BodyId") == id)) return solid.Retain();
            }
            throw new UserInputException("Не найдено тело обечайки. Обновите состав.");
        }
        if (!parameters.GetBool("IsCreated"))
        {
            using var top = model.RequireObject("TopPart");
            using var solid = FindSolid(top);
            var skin = CylinderSkins(solid).Where(s => Math.Abs(2*s.Radius - diameter) < .001)
                .OrderByDescending(s => s.Span).FirstOrDefault();
            using var feature = As(solid, "IFeature7");
            ComDispatch? seam = null;
            double best = double.PositiveInfinity;
            try
            {
                foreach (var obj in Objects(feature.Get<object>("ModelObjects", 6)))
                {
                    using var face = As(obj, "IFace");
                    if (skin.Span <= 0 || !face.GetBool("IsPlanar")) continue;
                    using var surface = face.RequireObject("MathSurface");
                    if (!skin.SeamPlane(Matrix(surface), gauge)) continue;
                    double delta = Math.Abs(Convert.ToDouble(face.Call("GetArea", 1)) - gauge*skin.Span);
                    if (delta >= best) continue;
                    seam?.Dispose();
                    seam = face.Retain();
                    best = delta;
                }
                if (seam == null) throw new UserInputException("Не найдена грань продольного стыка обечайки. Задайте развёртку в модели.");
                parameters.Set("FixedFaces", seam);
                if (!Convert.ToBoolean(parameters.Call("UpdateParam")) || !Convert.ToBoolean(model.Call("RebuildDocument")) ||
                    !parameters.GetBool("IsCreated"))
                    throw new UserInputException("КОМПАС не подтвердил развёртку по стыку обечайки.");
            }
            finally { seam?.Dispose(); }
        }
        parameters.Set("Unfold", true);
        if (!Convert.ToBoolean(model.Call("RebuildDocument")) || !parameters.GetBool("Unfold"))
            throw new UserInputException("КОМПАС не развернул обечайку.");
        using var rebuilt = model.RequireObject("TopPart");
        using var body = FindSolid(rebuilt);
        var check = new ComponentRow { Kind = ComponentKind.Part, Material = row.Material };
        var flat = InspectFlatBody(rebuilt, body, check, ReadAmount(body).M3);
        if (flat == null || check.ProfileKey == null || check.ModelThickness is not double t || Math.Abs(t - gauge) > .0001)
            throw new UserInputException("Не подтверждён плоский контур обечайки. " + check.FlatIssue);
        return flat;
    }

    // A bevel can shorten one cylindrical wall. The caption must not be used
    // to select a length when more than one section matches the stock.
    internal static double? AxialTubeLength(List<CylinderSkin> skins,double d,double t)
    {
        var lengths=(from outer in skins from inner in skins
            where Math.Abs(outer.Radius*2-d)<.001 && Math.Abs(inner.Radius*2-d+2*t)<.001
            let span=outer.AxialSpan(inner)
            where span.HasValue
            select Math.Round(span.Value,6)).Distinct().ToArray();
        return lengths.Length==1 ? lengths[0] : null;
    }

    private double? ObliqueTubeLength(ComDispatch solid,ProductMaterial spec)
    {
        if (!spec.RoundPipe || spec.OuterDiameter is not double d || spec.WallThickness is not double t) return null;
        try
        {
            return AxialTubeLength(CylinderSkins(solid),d,t);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UserInputException) { return null; }
    }

    private List<CylinderSkin> CylinderSkins(ComDispatch solid)
    {
        using var feature=As(solid,"IFeature7");
        var skins=new List<CylinderSkin>();
        foreach (var item in Objects(feature.Get<object>("ModelObjects",6)))
        {
            using var face=As(item,"IFace");
            if (!face.GetBool("IsCylinder")) continue;
            using var surface=face.RequireObject("MathSurface");
            double a=surface.Get<double>("ParamUMin"),b=surface.Get<double>("ParamUMax");
            double v=surface.Get<double>("ParamVMin"),w=surface.Get<double>("ParamVMax");
            if (Math.Abs(w-v)<.001 || Math.Abs(b-a)<.001) continue;
            double[] Point(double u,double t)
            {
                using var x=new ComDispatch.OutDouble();
                using var y=new ComDispatch.OutDouble();
                using var z=new ComDispatch.OutDouble();
                if (!Convert.ToBoolean(surface.Call("GetPoint",u,t,x,y,z)))
                    throw new UserInputException("Не удалось измерить поверхность обечайки.");
                return new[]{x.Value,y.Value,z.Value};
            }
            // Recover the circle centre from a symmetric arc, even when an
            // assembly instance has an arbitrary rotation and the seam is split.
            double u=(a+b)/2, step=Math.Min(Math.PI/2,Math.Abs(b-a)/2);
            var p=Point(u,v); var end=Point(u,w);
            var left=Point(u-step,v); var right=Point(u+step,v);
            var center=new double[3];var axis=new double[3];
            double norm=0, r2=0;
            for(int i=0;i<3;i++)
            {
                double radial=(p[i]-(left[i]+right[i])/2)/(1-Math.Cos(step));
                center[i]=p[i]-radial;
                axis[i]=end[i]-p[i];
                norm+=axis[i]*axis[i];
                r2+=radial*radial;
            }
            if (norm<1e-8 || r2<1e-8) continue;
            for (int i=0;i<3;i++) axis[i]/=Math.Sqrt(norm);
            skins.Add(new CylinderSkin(Math.Sqrt(r2),center,axis,Math.Sqrt(norm)));
        }
        return skins;
    }
}

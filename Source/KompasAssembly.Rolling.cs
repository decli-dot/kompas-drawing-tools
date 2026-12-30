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
            using var sheet=As(part,"ISheetMetalContainer","SheetMetalRuledShells");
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
                var skins=CylinderSkins(solid);
                double? gauge=target.ModelThickness ?? target.Spec.Thickness;
                target.RollDiameter=RollingDiameter(skins,gauge);
                if (target==owner && detail && skins.Count>2 && target.RollDiameter is double diameter && gauge is double t)
                {
                    var sorted=skins.OrderByDescending(c=>c.Radius).ToArray();
                    if (PlainShell(sorted,diameter,t) && sorted.Skip(2).All(h=>sorted[1].CrossDrilled(h)) &&
                        ShellBores(part,solid)==skins.Count-2) target.RollHoles=skins.Count-2;
                }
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
        internal bool CrossDrilled(CylinderSkin hole)
        {
            double dot=0,at=0,radial=0;
            for (int i=0;i<3;i++)
            {
                dot+=axis[i]*hole.axis[i];
                at+=(hole.origin[i]-origin[i])*axis[i];
                radial+=(hole.origin[i]-origin[i])*hole.axis[i];
            }
            if (Math.Abs(dot)>1e-7 || !(hole.Radius>0 && hole.Radius<Radius &&
                at>hole.Radius && at<Span-hole.Radius)) return false;
            for (int i=0;i<3;i++)
                if (Math.Abs(hole.origin[i]-origin[i]-at*axis[i]-radial*hole.axis[i])>.001) return false;
            return true;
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

    // The largest plane of a rolled cylinder is often the annular end.
    // KOMPAS can report Unfold=true there and still project the rolled part.
    // Use the longitudinal seam, then read the rebuilt solid and require a
    // pair of matching flat faces at sheet thickness before accepting any DXF.
    private CuttingDxf UnrollShell(ComDispatch doc, ComDispatch parameters, int? id, ComponentRow row)
    {
        if (doc.GetInt("DocumentType") != PartType || doc.GetBool("Visible") || doc.GetBool("ReadOnly"))
            throw new UserInputException("Для развёртки обечайки нужна отдельная деталь M3D.");
        if ((row.ModelThickness ?? row.Spec.Thickness) is not double gauge || !(gauge>0))
            throw new UserInputException("Не определена толщина листа обечайки.");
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
            ComDispatch? seam = null;
            try
            {
                if (row.RollDiameter is not double diameter) seam=ConePlane(top,solid);
                else
                {
                    var skin = CylinderSkins(solid).Where(s => Math.Abs(2*s.Radius - diameter) < .001)
                        .OrderByDescending(s => s.Span).FirstOrDefault();
                    using var feature = As(solid, "IFeature7");
                    double best = double.PositiveInfinity;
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
        if (row.RollDiameter==null) return ConicalFlat(body,gauge);
        var check = new ComponentRow { Kind = ComponentKind.Part, Material = row.Material };
        var flat = InspectFlatBody(rebuilt, body, check, ReadAmount(body).M3);
        if (flat == null || check.ProfileKey == null || check.ModelThickness is not double t || Math.Abs(t - gauge) > .0001)
            throw new UserInputException("Не подтверждён плоский контур обечайки. " + check.FlatIssue +
                ". Сверьте кромки вырезов с обеих сторон развёртки. Для обработки после вальцовки используйте отдельное исполнение без этих вырезов.");
        return flat;
    }

    // In v23 selecting a face of a cone can report Unfold=true while
    // leaving the solid conical. Build a tangent plane on the private copy.
    private ComDispatch ConePlane(ComDispatch top,ComDispatch body)
    {
        const string issue="Задайте неподвижную плоскость развёртки конической обечайки в КОМПАСе.";
        using var feature=As(body,"IFeature7");
        foreach (var obj in feature.GetObjects("ModelObjects",6))
        {
            using var face=As(obj,"IFace");
            if (!face.GetBool("IsCone")) continue;
            using var aux=As(top,"IAuxiliaryGeomContainer");
            using var planes=aux.RequireObject("Planes3D");
            using var raw=planes.Call("Add",553) as ComDispatch ?? throw new UserInputException(issue);
            using var plane=As(raw,"IPlane3DTangentToFaceInPoint");
            using var geometry=face.RequireObject("MathSurface");
            plane.Set("Face",face);
            plane.Set("ParamU",geometry.Get<double>("ParamUMin"));
            plane.Set("ParamV",(geometry.Get<double>("ParamVMin")+geometry.Get<double>("ParamVMax"))/2);
            if (!Convert.ToBoolean(plane.Call("Update")) || !plane.GetBool("Valid")) throw new UserInputException(issue);
            return plane.Retain();
        }
        throw new UserInputException("Не найден постоянный диаметр обечайки. Проверьте модель и параметры развёртки.");
    }

    private CuttingDxf ConicalFlat(ComDispatch body,double gauge)
    {
        const string issue="Не подтверждён контур развёртки конуса. Проверьте неподвижную плоскость и стык обечайки.";
        using var feature=As(body,"IFeature7");
        double? volume=ReadAmount(body).M3;
        if (volume is not (>0 and <double.PositiveInfinity)) throw new UserInputException(issue);
        double expected=volume.Value*1e9/gauge;
        var caps=new List<PlateBlank.Plane>();
        var profiles=new List<SolidProfile>();
        int faces=0;
        foreach (var obj in feature.GetObjects("ModelObjects",6))
        {
            using var face=As(obj,"IFace");
            faces++;
            if (!face.GetBool("IsPlanar")) continue;
            // Ends of an open sector can also be planar. Project only
            // faces spanning the full sheet area, never its narrow edge.
            double area=Convert.ToDouble(face.Call("GetArea",1));
            if (Math.Abs(area-expected)>expected*1e-6) continue;
            caps.Add(new PlateBlank.Plane(area,FacePlacement(face)));
            profiles.Add(ReadProfile(face,caps[0],conical:true));
        }
        if (faces!=6 || caps.Count!=2 || caps[0].Alignment(caps[1])<1-1e-8 ||
            Math.Abs(caps[0].Distance(caps[1])-gauge)>.0001) throw new UserInputException(issue);
        var flat=profiles[0].Flat;
        string mismatch=profiles[0].Check(profiles[1],caps[0].Area,caps[1].Area,gauge,volume);
        if (mismatch.Length!=0) throw new UserInputException(issue+" "+mismatch);
        if (flat.Geometry.Count!=4 || flat.Geometry.Count(c=>c.Kind=="ARC")!=2 ||
            flat.Geometry.Any(c=>c.Kind is not ("ARC" or "LINE" or "SPLINE"))) throw new UserInputException(issue);
        return flat;
    }

    // A bevel can shorten one cylindrical wall. The caption must not be used
    // to select a length when more than one section matches the stock.
    internal static double? AxialTubeLength(List<CylinderSkin> skins,double d,double t,bool fullWalls=false)
    {
        if (fullWalls)
        {
            // Without a stated length, a local cylindrical patch on a bent
            // tube or a boss does not prove a through longitudinal slot.
            var walls=skins.Where(s=>Math.Abs(2*s.Radius-d)<.001 || Math.Abs(2*s.Radius-d+2*t)<.001).ToArray();
            if (walls.Length!=2 || walls[0].AxialSpan(walls[1]) is not double span ||
                walls.Any(s=>Math.Abs(s.Span-span)>.001)) return null;
        }
        var lengths=(from outer in skins from inner in skins
            where Math.Abs(outer.Radius*2-d)<.001 && Math.Abs(inner.Radius*2-d+2*t)<.001
            let span=outer.AxialSpan(inner)
            where span.HasValue
            select Math.Round(span.Value,6)).Distinct().ToArray();
        return lengths.Length==1 ? lengths[0] : null;
    }

    private double? CylinderLength(ComDispatch solid,ProductMaterial spec,bool fullWalls)
    {
        if (!spec.RoundPipe || spec.OuterDiameter is not double d || spec.WallThickness is not double t) return null;
        try
        {
            return AxialTubeLength(CylinderSkins(solid),d,t,fullWalls);
        }
        catch (Exception ex) when (ex is InvalidCastException or UserInputException ||
            ex is COMException && !AssemblyUnavailableException.Shared(ex)) { return null; }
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

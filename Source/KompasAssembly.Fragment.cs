using System;
using System.IO;
using System.Linq;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    private void WriteFragment(ComDispatch docs, ComDispatch previous, CuttingDxf flat, string path)
    {
        using var fragment = docs.Call("Add", 2, false) as ComDispatch ??
            throw new UserInputException("Не удалось создать фрагмент для проверки DXF.");
        WithCleanup(() =>
        {
            using var doc = As(fragment, "IKompasDocument2D");
            using var manager = doc.RequireObject("ViewsAndLayersManager");
            using var views = manager.RequireObject("Views");
            using var view = views.RequireObject("View", 0);
            using var geometry = As(view, "IDrawingContainer");
            using var lines = geometry.RequireObject("LineSegments");
            using var circles = geometry.RequireObject("Circles");
            using var arcs = geometry.RequireObject("Arcs");
            using var splines = geometry.RequireObject("Nurbses");
            int AddLayer(string name)
            {
                using var layers=view.RequireObject("Layers");
                using var layer=layers.Call("Add") as ComDispatch ??
                    throw new UserInputException("Не удалось создать слой "+name+" во фрагменте.");
                layer.Set("Name",name);
                if (!Convert.ToBoolean(layer.Call("Update")) ||
                    layer.Get<string>("Name")!=name || layer.GetInt("LayerNumber")<=0)
                    throw new UserInputException("КОМПАС не подтвердил слой "+name+" во фрагменте.");
                return layer.GetInt("LayerNumber");
            }
            int chamferLayer=flat.Geometry.Any(c=>c.Chamfer) ? AddLayer(CuttingDxf.ChamferLayer) : 0;
            int engravingLayer=flat.Geometry.Any(c=>c.Engraving) ? AddLayer(CuttingDxf.EngravingLayer) : 0;

            foreach (var curve in flat.Geometry)
            {
                var points = curve.Points;
                var collection = curve.Kind switch
                {
                    "LINE" => lines, "CIRCLE" => circles, "ARC" => arcs, "SPLINE" => splines,
                    _ => throw new InvalidDataException("Неподдерживаемая кривая.")
                };
                using var item = collection.Call("Add") as ComDispatch ??
                    throw new UserInputException("КОМПАС не создал кривую фрагмента.");
                collection.BindDrawingItem(item);
                item.Set("Style", curve.Style);
                int level=curve.Engraving ? engravingLayer : curve.Chamfer ? chamferLayer : 0;
                if (chamferLayer!=0 || engravingLayer!=0) item.Set("LayerNumber",level);
                switch (curve.Kind)
                {
                    case "LINE":
                        item.Set("X1", points[0]); item.Set("Y1", points[1]);
                        item.Set("X2", points[2]); item.Set("Y2", points[3]);
                        break;
                    case "SPLINE":
                        int order = curve.Knots.Length - curve.Weights.Length;
                        if (!Convert.ToBoolean(item.Call("SetNurbsParams", points, curve.Weights, curve.Knots, order, false)))
                            throw new UserInputException("Не удалось записать сплайн фрагмента.");
                        break;
                    case "CIRCLE":
                        item.SetById(1, "Xc", points[0]);
                        item.Set("Yc", points[1]); item.Set("Radius", points[2]);
                        break;
                    case "ARC":
                        item.Set("Xc", points[0]); item.Set("Yc", points[1]); item.Set("Radius", points[2]);
                        item.Set("Angle1", points[3]); item.Set("Angle2", points[4]);
                        item.Set("Direction", false);
                        break;
                }
                if (!Convert.ToBoolean(item.Call("Update")) || item.GetInt("Style") != curve.Style ||
                    (chamferLayer!=0 || engravingLayer!=0) && item.GetInt("LayerNumber")!=level)
                    throw new UserInputException("Ошибка построения во фрагменте · " + curve.Kind);
            }
            if (view.Get<double>("Scale") != 1 ||
                lines.GetInt("Count") + circles.GetInt("Count") + arcs.GetInt("Count") + splines.GetInt("Count") != flat.Geometry.Count)
                throw new UserInputException("Количество кривых или масштаб фрагмента не совпадает с DXF.");
            fragment.Call("SaveAs", path);
            if (!File.Exists(path) || fragment.GetBool("Changed"))
                throw new UserInputException("КОМПАС не сохранил фрагмент.");
        }, () => CloseHidden(fragment, previous));
    }
}

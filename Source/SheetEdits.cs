using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using static KompasDrawingTools.SheetNester;

namespace KompasDrawingTools;

// A drag produces a candidate board. Only a valid mouse-up (or a valid
// rotation) replaces a board in the plan. Old boards remain immutable.
internal sealed partial class SheetEdits
{
    private readonly StockPlan plan;
    private readonly StockGroup[] groups;
    private readonly (StockGroup Group,Board Original)[] sheets;
    // Keep a separate history per cutting profile. Marking and bend labels
    // can be regenerated without changing any placement.
    private const ExportOptions ShapeOptions = ExportOptions.Allowance | ExportOptions.SheetPreparation;
    private readonly HashSet<(ComponentRow Row, ExportOptions Shape, string? Choice)> rows;

    private static IEnumerable<(ComponentRow Row, ExportOptions Shape, string? Choice)> Blanks(IEnumerable<ProductionItem> items) =>
        items.Where(i=>i.Row.CanDxf).Select(i=>(i.Row,i.LayoutOptions & ShapeOptions,i.Row.CutChoice?.Key));

    // Keep the original sheet id apart from the visible number. Removing
    // an empty sheet renumbers subsequent sheets, undo restores their ids.
    private sealed class Change
    {
        internal int From,To,Result;
        internal int[] Before=Array.Empty<int>(),After=Array.Empty<int>();
        internal double X,Y,Angle;
        internal (int Id,Board Board)[] State=Array.Empty<(int,Board)>();
    }
    private readonly List<Change> history=new();
    private int cursor;
    private Change Last => history[cursor];
    internal bool Changed => Last.Before.Length!=0;
    internal bool CanUndo => cursor>0;
    internal bool CanRedo => cursor+1<history.Count;
    internal bool AllowCutouts;
    internal bool Subset => plan.Subset;
    internal int Count => Last.State.Length;
    internal Board Current(int sheet) => Last.State[sheet].Board;
    internal StockGroup Group(int sheet) => sheets[Last.State[sheet].Id].Group;
    internal (int Sheet,int[] Parts) Selection => (Last.Result,Last.After);

    internal SheetEdits(StockPlan plan)
    {
        this.plan=plan;
        AllowCutouts=plan.UseCutouts;
        groups=plan.Groups.ToArray();
        sheets=groups.SelectMany(g=>g.Boards.Select(b=>(g,b))).ToArray();
        rows=new HashSet<(ComponentRow,ExportOptions,string?)>(Blanks(SheetLayoutFile.Positions(groups,plan)));
        history.Add(new Change { State=sheets.Select((s,i)=>(i,s.Original)).ToArray() });
    }

    internal bool Includes(ComponentRow row) => rows.Any(entry=>entry.Row==row);

    internal bool Matches(IEnumerable<ProductionItem> items,ProductionOptions options) =>
        plan.Gap==options.SheetGap && plan.UseCutouts==options.UseCutouts &&
        SheetFormat.Same(plan.Formats,options.Formats) &&
        rows.SetEquals(Blanks(items));

    internal bool SameJob(SheetEdits other) => plan.Gap==other.plan.Gap &&
        plan.UseCutouts==other.plan.UseCutouts && SheetFormat.Same(plan.Formats,other.plan.Formats) &&
        rows.SetEquals(other.rows);

    internal bool Compatible(int from,int to)
    {
        if (from==to) return false;
        // StockKey contains the thickness, material, finish and standards,
        // but not the stock width/length. Check the destination size below.
        var a=Group(from).Items[0].Row.Spec;
        var b=Group(to).Items[0].Row.Spec;
        return a.Thickness>0 && a.Thickness==b.Thickness && a.StockKey==b.StockKey;
    }

    internal static int[] Expand(Board board,int[] indices)
    {
        var roots=new HashSet<Placed>(indices.Select(i=>board.Parts[i]));
        return Enumerable.Range(0,board.Parts.Count).Where(i=>{
            for (Placed? p=board.Parts[i];p!=null;p=p.Host)
                if (roots.Contains(p)) return true;
            return false;
        }).ToArray();
    }

    internal Board? Candidate(int from,int to,int[] indices,double dx,double dy,double angle,out string problem) =>
        Prepare(from,to,indices,dx,dy,angle,out problem) is { } change ? change.State[change.Result].Board : null;

    private Change? Prepare(int from,int to,int[] indices,double dx,double dy,double angle,out string problem)
    {
        if (from!=to && !Compatible(from,to))
        {
            problem="Для переноса нужны одинаковые материал и толщина листов.";
            return null;
        }
        if (indices.Length==0 || angle!=0 && indices.Length!=1)
        {
            problem="Для поворота выберите одну деталь.";
            return null;
        }
        var board=Current(from);
        var moving=Expand(board,indices);
        var (cx,cy)=board.Parts[indices[0]].Pivot;
        double a=angle*Math.PI/180,c=Math.Cos(a),s=Math.Sin(a);
        var originals=Current(to).Parts.ToList();
        if (from!=to) originals.AddRange(moving.Select(i=>board.Parts[i]));
        var pieces=originals.ToArray();
        int Target(int i) => from==to ? i : Current(to).Parts.Count+Array.BinarySearch(moving,i);
        foreach (int i in moving)
        {
            var p=board.Parts[i];
            var shape=p.Shape;
            double x=p.X+dx,y=p.Y+dy;
            var pivot=(p.Pivot.X+dx,p.Pivot.Y+dy);
            if (angle!=0)
            {
                // The local minimum changes after rotation. Rotate the DXF
                // origin about the same pivot for the host and its contents.
                double px=p.Pivot.X-cx,py=p.Pivot.Y-cy;
                pivot=(cx+dx+c*px-s*py,cy+dy+s*px+c*py);
                double u=p.X-shape.OriginX-cx,v=p.Y-shape.OriginY-cy;
                shape=new Shape(shape.Item,((shape.Angle+angle)%360+360)%360);
                x=cx+dx+c*u-s*v+shape.OriginX;
                y=cy+dy+s*u+c*v+shape.OriginY;
            }
            pieces[Target(i)]=new Placed(shape,Math.Abs(x)<1e-7 ? 0:x,Math.Abs(y)<1e-7 ? 0:y,pivot:pivot);
        }
        var next=Rebuild(pieces,originals,Group(to),plan.Gap,AllowCutouts,out problem);
        if (next==null) return null;

        var state=Last.State.ToList();
        state[to]=(state[to].Id,next);
        if (from!=to)
        {
            // Descendants move with their host. No remaining part can
            // reference a removed parent, including multi-level nesting.
            var left=new Board();
            foreach (var i in Enumerable.Range(0,board.Parts.Count).Except(moving)) left.Add(board.Parts[i]);
            if (left.Parts.Count==0) state.RemoveAt(from);
            else state[from]=(state[from].Id,left);
        }
        return new Change { From=from,To=to,Before=indices.ToArray(),After=indices.Select(Target).ToArray(),
            Result=from<to && state.Count<Count ? to-1 : to,X=dx,Y=dy,Angle=angle,State=state.ToArray() };
    }

    internal bool Move(int sheet,int index,double dx,double dy,double angle,out string problem) =>
        Move(sheet,sheet,new[]{index},dx,dy,angle,out problem);

    internal bool Move(int from,int to,int[] indices,double dx,double dy,double angle,out string problem)
    {
        var change=Prepare(from,to,indices,dx,dy,angle,out problem);
        if (change==null) return false;
        if (from==to && dx==0 && dy==0 && angle%360==0) return true;
        Push(change);
        return true;
    }

    internal void Reset(int sheet)
    {
        if (Changed) Push(new Change { From=sheet,Result=Last.State[sheet].Id,State=history[0].State });
    }

    private void Push(Change change)
    {
        history.RemoveRange(cursor+1,history.Count-cursor-1);
        history.Add(change);
        Restore(cursor+1);
    }

    private void Restore(int position)
    {
        cursor=position;
        foreach (var group in groups) group.Boards.Clear();
        foreach (var (id,board) in Last.State) sheets[id].Group.Boards.Add(board);
        plan.Groups.Clear();
        plan.Groups.AddRange(groups.Where(g=>g.Count>0));
    }

    internal (int Sheet,int[] Parts) Step(bool redo)
    {
        var step=history[redo ? cursor+1 : cursor];
        Restore(cursor+(redo ? 1 : -1));
        return redo ? Selection : (step.From,step.Before);
    }

    // The export may have different bend labels or markings. Reapply the
    // operations to its fresh geometry, never substitute old DXF entities.
    internal void ApplyTo(StockPlan target,CancellationToken token)
    {
        if (!Unsaved && project==null) return;
        project?.BindBase(target,token);
        var copy=new SheetEdits(target);
        const string stale="Изменился исходный раскрой. Обновите состав и повторите ручную правку.";
        if (!SameJob(copy) || sheets.Length!=copy.sheets.Length)
            throw new UserInputException(stale);
        for (int i=0;i<sheets.Length;i++)
        {
            var a=sheets[i];var b=copy.sheets[i];
            if (a.Group.Name!=b.Group.Name || a.Group.Width!=b.Group.Width || a.Group.Length!=b.Group.Length ||
                a.Original.Parts.Count!=b.Original.Parts.Count) throw new UserInputException(stale);
            for (int j=0;j<a.Original.Parts.Count;j++)
            {
                var p=a.Original.Parts[j];var q=b.Original.Parts[j];
                if (p.Shape.Item.Row!=q.Shape.Item.Row || Math.Abs(p.X-q.X)>.00001 || Math.Abs(p.Y-q.Y)>.00001 ||
                    Math.Abs(p.Shape.W-q.Shape.W)>.00001 || Math.Abs(p.Shape.H-q.Shape.H)>.00001 ||
                    Math.Abs(p.Shape.Angle-q.Shape.Angle)>.00001) throw new UserInputException(stale);
            }
        }
        copy.Replay(Commands(),cursor,AllowCutouts,token);
        copy.RecoveryPath=RecoveryPath;
        copy.recoveryRevision=recoveryRevision;
        copy.retired.AddRange(retired);
        copy.SavedSeparately=SavedSeparately;
        copy.AutosavedAt=AutosavedAt;
        copy.Manual=Manual;
        copy.AngleStep=AngleStep;
        copy.ActiveSheet=ActiveSheet;
        copy.ActiveParts=ActiveParts;
        if (project!=null)
        {
            copy.project=project;
            copy.FileName=FileName;
            int saved=savedChange==null ? -1 : history.IndexOf(savedChange);
            if (saved>=0) copy.savedChange=copy.history[saved];
        }
        target.Edits=copy;
    }
}

internal static partial class SheetNester
{
    // A previously independent piece can enter or leave a cutout. Determine
    // its nearest enclosing parent afresh. Keep the display and DXF order
    // independent from the parent-first order needed by the clearance test.
    internal static Board? Rebuild(Placed[] pieces,List<Placed> originals,StockGroup group,double gap,
        bool allowCutouts,out string issue)
    {
        double length=group.Length-2*StockPlan.Edge,width=group.Width-2*StockPlan.Edge;
        var ordered=new Board();
        foreach (int i in Enumerable.Range(0,pieces.Length).OrderByDescending(k=>pieces[k].Shape.W*pieces[k].Shape.H))
        {
            var p=pieces[i];
            if (!(p.X>=0 && p.Y>=0 && p.Right<=length+Eps && p.Top<=width+Eps))
            {
                issue=$"Деталь № {i+1} выходит за рабочую зону. Отступ от края — {StockPlan.Edge} мм.";
                return null;
            }
            Placed? host=null;
            Boundary? opening=null;
            for (int j=ordered.Parts.Count-1;j>=0;j--)
            {
                var outer=ordered.Parts[j];
                if (p.X<outer.X-Eps || p.Y<outer.Y-Eps || p.Right>outer.Right+Eps || p.Top>outer.Top+Eps) continue;
                opening=outer.Shape.Boundaries.FirstOrDefault(h=>h.Hole && h.Encloses(outer,p,gap));
                if (opening==null) continue;
                if (!allowCutouts)
                {
                    // An existing insert may still move within its original
                    // opening or leave it when new nesting is switched off.
                    var oldHost=originals[Array.IndexOf(pieces,outer)];
                    var original=originals[i];
                    if (original.Host!=oldHost || Array.IndexOf(oldHost.Shape.Boundaries,original.Opening)!=
                        Array.IndexOf(outer.Shape.Boundaries,opening))
                    {
                        issue="Для размещения внутри детали включите «Разрешить в вырезах».";
                        return null;
                    }
                }
                host=outer;
                break;
            }
            var placed=pieces[i]=new Placed(p.Shape,p.X,p.Y,host,opening,p.Pivot);
            if (!Clear(ordered,placed,ordered.Parts.Count,gap,out var conflict,precise:true))
            {
                string pair=conflict==null ? $"Деталь № {i+1}" : $"Детали № {i+1} и № {Array.IndexOf(pieces,conflict)+1}";
                issue=pair+" — пересечение или нарушен зазор "+ProductMaterial.Mm(gap)+" мм.";
                return null;
            }
            ordered.Add(placed);
        }
        var result=new Board();
        foreach (var p in pieces) result.Add(p);
        issue="";
        return result;
    }
}

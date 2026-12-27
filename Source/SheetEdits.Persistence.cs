using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using static KompasDrawingTools.SheetLayoutFile;

namespace KompasDrawingTools;

internal sealed partial class SheetEdits
{
    private SheetLayoutFile? project;
    private Change? savedChange;
    private readonly Dictionary<ProductionItem,string> fingerprints=new();
    internal string? FileName { get; private set; }
    internal string? RecoveryPath { get; private set; }
    internal DateTime? AutosavedAt { get; private set; }
    internal bool IsSaved => project!=null && savedChange==Last && project.ManualCutouts==AllowCutouts;
    internal bool Unsaved => !IsSaved && (CanUndo || CanRedo || project!=null || AllowCutouts!=plan.UseCutouts);
    internal double Gap => plan.Gap;
    internal bool AutomaticCutouts => plan.UseCutouts;

    internal bool UsesPath(string path) => FileName!=null &&
        string.Equals(Path.GetFullPath(FileName),Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase);

    private void DetachFile()
    {
        // Keep the original geometry and history for replay and Save As.
        FileName=null;
        savedChange=null;
    }

    internal bool CheckSavedFile()
    {
        if (FileName==null || project?.MatchesFile(FileName)==true) return true;
        DetachFile();
        return false;
    }
    internal int ActiveSheet;
    internal int[] ActiveParts=Array.Empty<int>();
    internal bool Manual;
    internal decimal AngleStep=90;

    private Edit[] Commands() => history.Skip(1).Select(c=>new Edit
    {
        From=c.From,To=c.To,Reset=c.Before.Length==0,Parts=c.Before,
        X=c.X,Y=c.Y,Angle=c.Angle
    }).ToArray();

    // The cutting geometry is immutable for this plan. Cache only within
    // this instance. A fresh inspection must always fingerprint the new DXF.
    private string Fingerprint(ProductionItem item)
    {
        if (!fingerprints.TryGetValue(item,out var value)) fingerprints[item]=value=Geometry(item);
        return value;
    }

    private SheetLayoutFile Snapshot(ComponentRow product)
    {
        var positions=Positions(groups,plan).ToArray();
        var ids=positions.Select((item,i)=>(item,i)).ToDictionary(x=>x.item,x=>x.i);
        return new SheetLayoutFile
        {
            Product=product.Description,ProductId=Id(product),Subset=plan.Subset,
            Gap=plan.Gap,AutomaticCutouts=plan.UseCutouts,ManualCutouts=AllowCutouts,
            Formats=plan.Formats.Length==0 ? null : plan.Formats,
            AngleStep=AngleStep,Manual=Manual,ActiveSheet=ActiveSheet,Selected=ActiveParts,
            Items=positions.Select(p=>new Item
            {
                Id=Id(p.Row),Label=p.Row.Description,Material=p.Row.Material,Thickness=p.Row.ModelThickness,
                Quantity=p.Row.Quantity,Options=(int)(p.LayoutOptions&Flags),Unfold=p.Row.Unfold,Geometry=Fingerprint(p),
                ReviewedCut=p.Layout?.Preview?.Selection!=null
            }).ToArray(),
            Original=sheets.Select(s=>new Sheet
            {
                Width=s.Group.Width,Length=s.Group.Length,
                Blanks=s.Original.Parts.Select(p=>new Blank
                {
                    Item=ids[p.Shape.Item],X=p.X,Y=p.Y,Angle=p.Shape.Angle
                }).ToArray()
            }).ToArray(),
            Cursor=cursor,History=Commands()
        };
    }

    internal string? Save(string path,ComponentRow product,IEnumerable<SheetEdits>? variants=null)
    {
        var file=Snapshot(product);
        file.Write(path);
        project=file;
        savedChange=Last;
        FileName=path;
        if (variants!=null)
            foreach (var other in variants)
                if (other!=this && other.UsesPath(path)) other.DetachFile();
        try { RemoveRecovery(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The user's project has already been committed successfully.
            return "Проект сохранён. Не удалось удалить предыдущую автокопию. "+ex.Message;
        }
        return null;
    }

    internal void Autosave(string? directory,ComponentRow product)
    {
        AutosavedAt=null;
        if (directory==null) return;
        if (!Unsaved) { RemoveRecovery();return; }
        Directory.CreateDirectory(directory);
        string path=RecoveryPath ?? Path.Combine(directory,Guid.NewGuid().ToString("N")+Extension);
        Snapshot(product).Write(path);
        RecoveryPath=path;
        AutosavedAt=DateTime.Now;
    }

    private void RemoveRecovery()
    {
        AutosavedAt=null;
        if (RecoveryPath==null) return;
        if (!string.Equals(RecoveryPath,FileName,StringComparison.OrdinalIgnoreCase))
            File.Delete(RecoveryPath);
        RecoveryPath=null;
    }

    private static bool ValidSelection(int[] indices,int count) =>
        indices.Length<=count && indices.All(i=>i>=0 && i<count) && indices.Distinct().Count()==indices.Length;

    private void Replay(Edit[] commands,int position,bool allow,CancellationToken token)
    {
        // Existing placements in cutouts are valid even when the user has
        // disabled new insertions. Every command still checks all clearances.
        AllowCutouts=true;
        foreach (var cmd in commands)
        {
            token.ThrowIfCancellationRequested();
            if (cmd.From<0 || cmd.From>=Count || cmd.To<0 || cmd.To>=Count ||
                !ValidSelection(cmd.Parts,Current(cmd.From).Parts.Count)) throw Invalid();
            int previous=cursor;
            if (cmd.Reset) Reset(cmd.From);
            else if (!Move(cmd.From,cmd.To,cmd.Parts,cmd.X,cmd.Y,cmd.Angle,out string issue))
                throw new UserInputException($"Не удалось восстановить действие № {cursor+1}. "+issue);
            if (previous==cursor) throw Invalid();
        }
        Restore(position);
        AllowCutouts=allow;
    }

    // Called on a fresh production batch. Do not replace the user's working
    // plan, settings or selection until verification and replay both succeed.
    internal static void Open(StockPlan target,SheetLayoutFile file,string path,CancellationToken token,bool recovery=false)
    {
        file.BindBase(target,token);
        var edits=new SheetEdits(target);
        edits.Replay(file.History,file.Cursor,file.ManualCutouts,token);
        if (file.ActiveSheet>=edits.Count || !ValidSelection(file.Selected,edits.Current(file.ActiveSheet).Parts.Count) ||
            !file.Manual && file.Selected.Length>1) throw Invalid();
        edits.ActiveSheet=file.ActiveSheet;
        edits.ActiveParts=file.Selected;
        edits.Manual=file.Manual;
        edits.AngleStep=file.AngleStep;
        edits.project=file;
        if (recovery)
        {
            // Ctrl+S must ask for a real project file after a crash.
            edits.RecoveryPath=path;
            edits.AutosavedAt=File.GetLastWriteTime(path);
        }
        else
        {
            edits.savedChange=edits.Last;
            edits.FileName=path;
        }
        target.Edits=edits;
    }
}

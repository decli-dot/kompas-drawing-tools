using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckExportRecovery(string folder)
    {
        const string before="first",after="new dxf",other="changed",fragment="second";
        void Pair(ExportResult result,string stage)
        {
            ExportFiles.Write(result,stage+".dxf",p=>File.WriteAllText(p,after));
            ExportFiles.Write(result,stage+".frw",p=>File.WriteAllText(p,"new frw"));
        }
        var types=new List<string>{".dxf",".frw"};
        string stem=Path.Combine(folder,"Проверка");
        File.WriteAllText(stem+".dxf",before);
        File.WriteAllText(stem+".frw",fragment);
        var initial=new ExportTargets.Target(stem,types,true,deferRead:true);
        bool cancelled=false,refused=false;
        try { initial.ReadExisting(new CancellationToken(true)); }
        catch (OperationCanceledException) { cancelled=true; }
        var pending=new ExportResult();
        try { initial.Publish(pending,default,p=>Pair(pending,p)); }
        catch (IOException) { refused=true; }
        Check(cancelled && refused && pending.Files.Count==0 && File.ReadAllText(stem+".dxf")==before &&
            File.ReadAllText(stem+".frw")==fragment,"An incomplete verification cannot authorize replacement");
        initial.ReadExisting(default);
        DateTime stamp=File.GetLastWriteTimeUtc(stem+".frw");
        File.WriteAllText(stem+".frw","edited");
        File.SetLastWriteTimeUtc(stem+".frw",stamp);
        var result=new ExportResult();
        bool rejected=false,untouched=false;
        bool Observe()
        {
            untouched=File.ReadAllText(stem+".dxf")==before;
            return true;
        }
        try { initial.Publish(result,default,p=>Pair(result,p)); }
        catch (IOException e) when (Observe()) { rejected=e.Message.Contains(stem+".frw"); }
        Check(rejected && untouched && File.ReadAllText(stem+".frw")=="edited" && result.Files.Count==0,
            "Check FRW bytes before touching DXF even when the length and timestamp match. "+result.Details);

        // Exception filters run before Publish unwinds its finally block. Holding the
        // second file creates an actual sharing violation after publishing DXF. Make
        // a controlled change at that point without timing races or production hooks.
        (string Path,string? Backup,ExportResult Result) FailSecond(string test,Action<string,string?>? intervene=null,
            bool original=true)
        {
            string path=Path.Combine(folder,test);
            string dxf=path+".dxf",frw=path+".frw";
            if (original) File.WriteAllText(dxf,before);
            File.WriteAllText(frw,fragment);
            var target=new ExportTargets.Target(path,types,true);
            using var held=File.Open(frw,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
            var attempt=new ExportResult();
            string? backup=null;
            Exception? probeError=null;
            bool OnError()
            {
                try
                {
                    Check(File.ReadAllText(dxf)==after,"DXF was not published before the late failure");
                    if (original) Check(backup!=null && File.ReadAllText(backup)==before,"Missing original in backup");
                    intervene?.Invoke(dxf,backup);
                }
                catch (Exception ex) { probeError=ex; }
                return true;
            }
            IOException? failure=null;
            try
            {
                target.Publish(attempt,default,p=>
                {
                    if (original) backup=p+".dxf.bak";
                    Pair(attempt,p);
                });
            }
            catch (IOException ex) when (OnError()) { failure=ex; }
            if (probeError!=null) throw new InvalidOperationException(test,probeError);
            Check(failure!=null && (failure.HResult & 65535) is 32 or 33 or 1175,
                test+" did not reach a real FRW sharing violation. "+failure+" "+attempt.Details);
            Check(attempt.Files.Count==0 && File.ReadAllText(frw)==fragment,test+" published a partial pair");
            return (dxf,backup,attempt);
        }

        var clean=FailSecond("Возврат");
        Check(File.ReadAllText(clean.Path)==before && !File.Exists(clean.Backup) && clean.Result.Errors.Count==0,
            "Late FRW failure must restore the old DXF and clean up. "+clean.Result.Details);
        var fresh=FailSecond("Создание",original:false);
        Check(!File.Exists(fresh.Path) && fresh.Result.Errors.Count==0,"Remove only the new DXF of an incomplete pair");

        FileStream? reader=null;
        try
        {
            var blocked=FailSecond("Блокировка",(dxf,_)=>reader=File.Open(dxf,FileMode.Open,FileAccess.Read,FileShare.ReadWrite));
            Check(File.ReadAllText(blocked.Path)==after && File.ReadAllText(blocked.Backup!)==before &&
                blocked.Result.Recovery.Single().Backup==blocked.Backup && blocked.Result.Details.Contains(blocked.Path),
                "Preserve both files and identify the recovery path on persistent contention");
        }
        finally { reader?.Dispose(); }

        var edit=FailSecond("Правка",(dxf,_)=>File.WriteAllText(dxf,other));
        Check(File.ReadAllText(edit.Path)==other && File.ReadAllText(edit.Backup!)==before &&
            edit.Result.Recovery.Count==1,"Do not overwrite another editor's DXF during recovery");
        var changedBackup=FailSecond("Копия",(_,bak)=>File.WriteAllText(bak!,"third"));
        Check(File.ReadAllText(changedBackup.Path)==after && File.ReadAllText(changedBackup.Backup!)=="third" &&
            changedBackup.Result.Recovery.Count==1,"Never restore or discard a modified backup");
        var changedNew=FailSecond("Новый",(dxf,_)=>File.WriteAllText(dxf,other),original:false);
        Check(File.ReadAllText(changedNew.Path)==other && changedNew.Result.Recovery.Count==1 &&
            !changedNew.Result.Details.Contains(".bak"),"Do not delete an edited new DXF or invent a backup");
        Console.WriteLine("PASS: DXF/FRW preflight, late sharing violation, rollback, contention, external edits and recovery paths.");
    }
}

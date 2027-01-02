using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckExportOwnership(string root)
    {
        string folder=Directory.CreateDirectory(Path.Combine(root,"owners-"+Guid.NewGuid().ToString("N").Substring(0,8))).FullName;
        try { CheckReceiptOwnership(folder); }
        finally
        {
            foreach (string file in Directory.GetFiles(folder,"*",SearchOption.AllDirectories)) File.Delete(file);
            foreach (string directory in Directory.GetDirectories(folder)) Directory.Delete(directory);
            Directory.Delete(folder);
        }
    }

    private static void CheckReceiptOwnership(string folder)
    {
        ExportChoice Sheet(string assembly) => new(new ComponentRow
        {
            Kind=ComponentKind.Part,Name="Пластина",Marking="ТЕСТ.42",Sheet=true,Unfold=true,
            Material="Лист 2;Ст3",FileName=Path.Combine(folder,assembly,"part.m3d")
        },false,true,ExportOptions.DebugFragment);
        var a=Sheet("AssemblyA");
        var b=Sheet("AssemblyB");
        var config=new ProductionOptions { Naming=new ExportNaming("{наименование}",16) };
        ExportTargets Plan(ExportHistory history,params ExportChoice[] choices) =>
            new(choices,folder,config,false,history:history);
        static void Stage(ExportResult result,string stage,string value)
        {
            foreach (string ext in new[]{".dxf",".frw"})
                ExportFiles.Write(result,stage+ext,p=>File.WriteAllText(p,value));
        }
        static void Publish(ExportTargets.Target dest,string value)
        {
            var result=new ExportResult();
            dest.Publish(result,default,stage=>Stage(result,stage,value));
            Check(result.Errors.Count==0 && result.Files.Count==2,"Expected a complete synthetic pair");
        }
        string ledger=Path.Combine(folder,"Cache","export-receipts-v1.txt");
        string first,second;
        using (var initial=new ExportHistory(folder))
        {
            var pair=Plan(initial,a,b);
            first=pair[a].Stem;
            second=pair[b].Stem;
            Publish(pair[a],"same");
            Publish(pair[b],"same");
        }
        using (var confirmed=new ExportHistory(folder))
        {
            var both=Plan(confirmed,a,b);
            Check(both.Existing.Count==4,"Expect two confirmed replacements");
            using (confirmed.HoldCurrent(default))
            {
                try
                {
                    using var writer=File.Open(ledger,FileMode.Open,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete);
                    throw new InvalidOperationException("A receipt changed during a paired replacement");
                }
                catch (IOException ex) when ((ex.HResult & 0xffff)==32) { }
            }
            Publish(both[a],"same");
            Publish(both[b],"same");
            using var unlocked=File.Open(ledger,FileMode.Open,FileAccess.Write,FileShare.None);
        }
        string[] original=File.ReadAllLines(ledger);
        Check(first!=second && !string.Join("",original).Contains("AssemblyA"),"Distinct names and no private paths in receipts");
        void Archive(string name)
        {
            string archive=Directory.CreateDirectory(Path.Combine(folder,name)).FullName;
            foreach (string stem in new[]{first,second})
                foreach (string ext in new[]{".dxf",".frw"})
                    File.Move(stem+ext,Path.Combine(archive,Path.GetFileName(stem+ext)));
        }

        using var stale=new ExportHistory(folder);
        var stamp=File.GetLastWriteTimeUtc(ledger);
        Archive("previous");
        using (var reuse=new ExportHistory(folder))
        {
            var solo=Plan(reuse,b);
            Check(solo[b].Stem==first,"First available base after archiving");
            Publish(solo[b],"same");
            Check(Plan(reuse,a).Existing.Count==0,"Same-session receipt belongs to the new owner");
        }
        File.SetLastWriteTimeUtc(ledger,stamp);
        Check(!stale.Current(default) && Plan(stale,a).Existing.Count==0,
            "A stale reader cannot replace an identical file of another owner even with the original timestamp");
        using (var reopened=new ExportHistory(folder))
        {
            var solo=Plan(reopened,a);
            Check(solo[a].Stem==second && solo.Existing.Count==0,"Reusing an archived name revoked its old receipt");
            Publish(solo[a],"changed A");
            Check(File.ReadAllText(first+".dxf")=="same" && File.ReadAllText(first+".frw")=="same",
                "Re-exporting A must leave B's identical pair alone");
        }
        using (var approved=new ExportHistory(folder))
        {
            var replacement=Plan(approved,a,b);
            Check(replacement.Existing.Count==4 && replacement[a].Stem==second && replacement[b].Stem==first,
                "Both known pairs can be confirmed for replacement");
            Publish(replacement[a],"updated A");
            var pending=new ExportResult();
            var previousTime=File.GetLastWriteTimeUtc(ledger);
            try
            {
                replacement[b].Publish(pending,default,stage=>Stage(pending,stage,"updated B"),()=>
                {
                    // Only the ledger changes. Both output files and their
                    // timestamps stay exactly as the user saw them.
                    using (var concurrent=new ExportHistory(folder))
                        concurrent.Remember(new string('D',64),first,0,
                            new[]{ExportFiles.Digest(first+".dxf"),ExportFiles.Digest(first+".frw")});
                    File.SetLastWriteTimeUtc(ledger,previousTime);
                });
                throw new InvalidOperationException("An old approval replaced the new owner's files");
            }
            catch (IOException ex)
            {
                Check(ex.Message.Contains("предыдущих выгрузок") && !ex.Message.Contains(folder) &&
                    !ex.Message.Contains(b.Row.Marking) && !ex.Message.Contains(b.Row.Name),
                    "Stale receipt warning must not include a path or model identity");
            }
            Check(pending.Files.Count==0 && !approved.Current(default) &&
                File.ReadAllText(first+".dxf")=="same" && File.ReadAllText(first+".frw")=="same" &&
                File.ReadAllText(second+".dxf")=="updated A" && File.ReadAllText(second+".frw")=="updated A" &&
                Directory.GetFiles(folder).Length==4,"Recheck ownership for each pair, even after a successful replacement");
        }
        Archive("previous2");
        using (var reuse=new ExportHistory(folder))
        {
            Publish(Plan(reuse,a)[a],"same");
            Check(Plan(reuse,b).Existing.Count==0,"Ownership follows repeated moves in reverse order");
        }

        // Original v1 ledgers may contain two identities for the same destination.
        var older=original.First(s=>s.Split(' ')[1]=="0");
        var other=original.First(s=>s.Split(' ')[1]=="1");
        string conflict=other.Substring(0,64)+older.Substring(64);
        File.WriteAllLines(ledger,new[]{older,conflict.ToLowerInvariant()});
        using (var ambiguous=new ExportHistory(folder))
            Check(Plan(ambiguous,a).Existing.Count==0 && Plan(ambiguous,b).Existing.Count==0,
                "Ambiguous legacy receipts cannot authorize either owner");

        // Interleaved sessions must merge unrelated receipts without reviving
        // a displaced owner. Conflicting commits have no reliable time order.
        string x=new('A',64), y=new('B',64), z=new('C',64);
        var digest=new[]{new byte[32]};
        using (var memory=new ExportHistory())
        {
            memory.Remember(x,first,0,digest);
            memory.Remember(x,first,0,digest);
            Check(memory.Current(default) && memory.Expected(x,first,1)!=null,"A repeat in-memory export retains its receipt");
            memory.Remember(y,Path.Combine(folder,".",Path.GetFileName(first)),0,digest);
            Check(memory.Expected(x,first,1)==null && memory.Expected(y,first,1)!=null,
                "Another spelling of the same destination must replace the stale owner");
        }
        var left=new ExportHistory(folder);
        var right=new ExportHistory(folder);
        left.Remember(x,first,0,digest);
        right.Remember(y,second,1,digest);
        Parallel.Invoke(left.Dispose,right.Dispose);
        using (var loaded=new ExportHistory(folder))
            Check(loaded.Expected(x,first,1)!=null && loaded.Expected(y,second,1)!=null,
                "Concurrent sessions retain independent receipts");
        using (var late=new ExportHistory(folder))
        {
            using (var owner=new ExportHistory(folder)) owner.Remember(z,first,0,digest);
            late.Remember(y,second,1,digest);
        }
        using (var loaded=new ExportHistory(folder))
            Check(loaded.Expected(x,first,1)==null && loaded.Expected(z,first,1)!=null && loaded.Expected(y,second,1)!=null,
                "An unrelated late commit must not restore a stale owner");
        using (var late=new ExportHistory(folder))
        {
            late.Remember(x,first,0,digest);
            using var owner=new ExportHistory(folder);
            owner.Remember(y,first,0,digest);
        }
        using (var loaded=new ExportHistory(folder))
            Check(loaded.Expected(x,first,1)==null && loaded.Expected(y,first,1)==null && loaded.Expected(z,first,1)==null,
                "A disputed destination requires a new name, regardless of commit order");
        Console.WriteLine("PASS: export ownership across archival moves, legacy ambiguity and concurrent sessions.");
    }
}

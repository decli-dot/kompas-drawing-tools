using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using KompasDrawingTools;

internal static partial class Program
{
    // Pass API7 from this new, empty process directly to every test.
    // A registered editor can belong to a user working on another file.
    private static void CheckPrivateCad(Action<ComDispatch,ComDispatch> check, string? testDirectory=null)
    {
        var instance = PrivateKompas.Start();
        using (instance)
        {
            using var process = Process.GetProcessById(instance.ProcessId);
            var version = process.MainModule!.FileVersionInfo.FileVersion;
            Console.WriteLine($"Private KOMPAS, version {version}");
            Check(version != null && version.StartsWith("23.", StringComparison.Ordinal), "Expected v23.");
            using (var linked = instance.Legacy.Call("ksGetApplication7") as ComDispatch)
                Check(instance.StillPrivate && linked != null && linked.IsSameObject(instance.Application),
                    "API5 and API7 must identify the same private KOMPAS process.");
            instance.Application.Set("HideMessage", 2);
            try { check(instance.Legacy,instance.Application); }
            finally { if (testDirectory!=null) CloseTestCopies(instance,testDirectory); }
        }
        Check(instance.Exited,instance.ShutdownStatus);
        Console.WriteLine("PASS: private KOMPAS process exited after COM release.");
    }

    // An assertion can interrupt a check before the normal Close calls.
    // Discard only documents under this run's unique disposable directory.
    private static void CloseTestCopies(PrivateKompas instance, string directory)
    {
        if (!instance.StillPrivate || !Guid.TryParseExact(Path.GetFileName(directory),"N",out _)) return;
        string prefix = Path.GetFullPath(directory) + Path.DirectorySeparatorChar;
        using var docs = instance.Application.RequireObject("Documents");
        for (int i = docs.GetInt("Count")-1; i>=0; i--)
        {
            using var doc = docs.GetObject("Item",i);
            if (doc == null) continue;
            string file = doc.Get<string>("PathName");
            if (!string.IsNullOrEmpty(file) && Path.IsPathRooted(file) &&
                Path.GetFullPath(file).StartsWith(prefix,StringComparison.OrdinalIgnoreCase) && instance.StillPrivate)
                doc.Call("Close",0);
        }
    }

    // Optional live check. Never attach to a running process or accept
    // production documents as inputs. Leave all results for inspection.
    private static void CheckPackageCad(string output, bool exclusionsOnly)
    {
        string dir = Path.Combine(output, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Console.WriteLine(dir);
        CheckPrivateCad((legacy,app)=>CheckPackageCopies(legacy,app,dir,exclusionsOnly), testDirectory:dir);
    }

    private static void CheckPackageCopies(ComDispatch legacy,ComDispatch app,string dir,bool exclusionsOnly)
    {
        using var docs = app.RequireObject("Documents");
        var lib = app.GetTypeLibrary();
        var token = CancellationToken.None;
        try
        {
            using var cad = new KompasAssembly(legacy);
            var modelId = ComDispatch.FindInterface(lib, "IKompasDocument3D");
            var partId = ComDispatch.FindInterface(lib, "IPart7");
            using var manager = app.QueryInterface(ComDispatch.FindInterface(lib, "IPropertyMng"));
            var keeperId = ComDispatch.FindInterface(lib, "IPropertyKeeper");
            void Assign(ComDispatch doc, ComDispatch part, string name, string code)
            {
                using var keeper = part.QueryInterface(keeperId);
                using var designation = (ComDispatch)manager.Call("GetProperty",doc,4d)!;
                using var title = (ComDispatch)manager.Call("GetProperty",doc,5d)!;
                Check(Convert.ToBoolean(keeper.Call("SetPropertyValue",title,name,false)), "Write name");
                Check(Convert.ToBoolean(keeper.Call("SetPropertyValue",designation,code,false)), "Write marking");
            }
            string samples = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                @"ASCON\KOMPAS-3D v23\Samples");
            string topPath = Path.Combine(dir, "test.a3d");
            string drawing = Path.Combine(dir, "bracket.cdw");
            File.Copy(Path.Combine(samples, @"Sheet metal\bracket.cdw"), drawing);
            string[] names = { "Кронштейн", "Вал", "Втулка", "Шкив", "Крышка" };
            var parts = new List<string>();
            for (int i = 0; i < names.Length; i++)
            {
                string path = Path.Combine(dir, (i == 0 ? "bracket" : names[i]) + ".m3d");
                File.Copy(Path.Combine(samples, i == 0 ? @"Sheet metal\bracket.m3d" : @"Rebuild by tolerances\Plate.m3d"), path);
                File.SetAttributes(path, FileAttributes.Normal);
                using var model = (ComDispatch)docs.Call("Open",path,false,false)!;
                Check(AssemblyPackage.Paths.Equals(model.Get<string>("PathName"), path),"Wrong fixture file");
                using var typed = model.QueryInterface(modelId);
                using var raw = typed.RequireObject("TopPart");
                using var top = raw.QueryInterface(partId);
                Assign(model, top, names[i], "УЧ.215.00.00.00"+(i+1));
                model.Call("Save");
                model.Call("Close",0);
                parts.Add(path);
            }
            var docId = ComDispatch.FindInterface(lib, "IKompasDocument1");
            const string firstUse = "УЧ.215.00.00.000";
            string FirstUse(ComDispatch document, string? write = null)
            {
                using var sheets = document.RequireObject("LayoutSheets");
                using var sheet = sheets.RequireObject("Item", 0);
                using var stamp = sheet.RequireObject("Stamp");
                using var cell = stamp.RequireObject("Text", 25);
                if (write != null)
                {
                    cell.Set("Str", write);
                    stamp.Call("Update");
                }
                return cell.Get<string>("Str");
            }
            File.SetAttributes(drawing, FileAttributes.Normal);
            using (var sheet = (ComDispatch)docs.Call("Open", drawing, false, false)!)
            {
                Check(AssemblyPackage.Paths.Equals(sheet.Get<string>("PathName"), drawing), "Wrong drawing");
                using var api = sheet.QueryInterface(docId);
                foreach (string link in (Array)api.Get<object>("ExternalFilesNames", false))
                    if (AssemblyPackage.Paths.Equals(Path.GetFileName(link), "bracket.m3d") && !AssemblyPackage.Paths.Equals(link, parts[0]))
                        Check(Convert.ToBoolean(api.Call("ReplaceExternalFilesNames", false, link, parts[0])), "Fixture drawing link");
                using var sheets = sheet.RequireObject("LayoutSheets");
                using var extra = (ComDispatch)sheets.Call("Add")!;
                Check(sheets.GetInt("Count") == 2, "Two drawing sheets");
                Check(FirstUse(sheet, firstUse) == firstUse, "Seed first application on the sample drawing");
                sheet.Call("Save");
                sheet.Call("Close", 0);
            }
            using var original = (ComDispatch)docs.Call("Add", 5, true)!;
            using var assembly = original.QueryInterface(modelId);
            using var rawProduct = assembly.RequireObject("TopPart");
            using var product = rawProduct.QueryInterface(partId);
            Assign(original,product,"Подача","УЧ.215.00.00.000");
            original.Call("SaveAs",topPath);
            using var collection = product.RequireObject("Parts");
            foreach (var path in parts.Concat(new[] { parts[0], parts[0] }))
            {
                using var part = (ComDispatch)collection.Call("AddFromFile", path, true, true)!;
                Check(part != null, "Could not insert a component");
            }
            assembly.Call("RebuildDocument");
            original.Call("Save");
            Console.WriteLine("Fixture saved.");
            var data = cad.ReadPackage(token);
            var plan = new DesignationPlan(data,new DesignationTemplate()) { Prefix = "УЧ.240" };
            Check(plan.Items.Single(i => i.Source.FileName == parts[0]).Owner.InParent == 3,
                "Three occurrences of the same component before copying");
            plan.Items.Single(i => i.Source.FileName == parts[1]).Renamed = "Вал привода";
            plan.Calculate();
            foreach (var item in plan.Items) Console.WriteLine(item.Original + " " + item.Name + " => " + item.Code);
            foreach (var path in parts.Skip(2).Where((_, i) => i%2 == 0))
                plan.ToggleLoan(plan.Items.Single(i => AssemblyPackage.Paths.Equals(i.Source.FileName, path)));
            Check(plan.Loans.Count() == 2, "Two loans");
            var files = new[] { new PackageDocument(drawing, plan.Items.Single(i => AssemblyPackage.Paths.Equals(i.Source.FileName, parts[0]))) };
            var stamps = parts.Concat(new[] { topPath, drawing }).ToDictionary(p => p, File.GetLastWriteTimeUtc);
            void Test(PackageMode mode, DesignationPlan draft, int version = 22)
            {
                var inputs = files.ToList();
                if (mode == PackageMode.Pdf)
                {
                    string spec = Path.Combine(dir,"12020.spw");
                    File.Copy(Path.Combine(samples, @"Drawings\12020\12020.SPW"), spec);
                    inputs.Add(new PackageDocument(spec, null));
                }
                var job = new AssemblyPackage(mode, draft, inputs,
                    Path.Combine(dir, mode == PackageMode.Previous ? "v" + version : mode.ToString()), version, PdfMode.Both);
                Console.WriteLine(mode);
                string result = cad.ProcessPackage(job, token);
                Console.WriteLine(result);
                if (mode == PackageMode.Replace)
                {
                    Check(job.UpdatedParents==1 && original.GetBool("Changed"),"Parent was not updated in memory");
                    using var current=assembly.RequireObject("TopPart");
                    using var refreshed=current.RequireObject("Parts");
                    var links=new List<string>();
                    for (int j=0; j<refreshed.GetInt("Count"); j++)
                    {
                        using var child=refreshed.RequireObject("Part",j);
                        using var typed=child.QueryInterface(partId);
                        links.Add(typed.Get<string>("FileName"));
                    }
                    Check(links.Count==parts.Count+2 && links.Count(path=>AssemblyPackage.Paths.Equals(path,job.Map[parts[0]]))==3 &&
                        !links.Contains(parts[0],AssemblyPackage.Paths) && links.Contains(job.Map[parts[1]],AssemblyPackage.Paths) &&
                        parts.Skip(2).All(path=>links.Contains(path,AssemblyPackage.Paths)),
                        "Expected all repeated occurrences and only the requested links to change");
                    Console.WriteLine("PASS: repeated file replacement and unchanged neighbours.");
                }
                if (mode == PackageMode.Pdf)
                {
                    Check(result.Contains("Листов в альбоме · 3") && Directory.GetFiles(job.DirectoryName,"*.pdf").Length == 3,
                        "Two drawing sheets and a specification");
                    using var input = (ComDispatch)docs.Call("Open", drawing, false, true)!;
                    try { Check(FirstUse(input) == firstUse, "PDF conversion must not change the source stamp"); }
                    finally { input.Call("Close", 0); }
                }
                if (mode == PackageMode.Previous)
                    foreach (var file in job.Files)
                    {
                        using var archive = new ZipArchive(File.OpenRead(file.Target), ZipArchiveMode.Read);
                        using var info = new StreamReader(archive.GetEntry("FileInfo")!.Open());
                        Check(info.ReadToEnd().Contains("AppFullVersion=" + version + "."), "Unexpected KOMPAS file version");
                    }
                if (mode == PackageMode.Copy)
                {
                    using var cdw = (ComDispatch)docs.Call("Open", job.Map[drawing], false, true)!;
                    Check(FirstUse(cdw) == "", "First application must be empty in the reopened drawing copy");
                    using var api = cdw.QueryInterface(docId);
                    var links = ((Array)api.Get<object>("ExternalFilesNames",false)).Cast<string>().ToArray();
                    Console.WriteLine("Drawing models: " + string.Join(", ", links.Where(PackageDocument.IsModel)));
                    Check(links.Contains(job.Map[parts[0]], AssemblyPackage.Paths), "Drawing does not refer to the copy");
                    cdw.Call("Close", 0);
                    CheckMovedPackage(docs, docId, job, Path.Combine(dir, "Перенос", "Копия комплекта"));
                }
                foreach (var pair in stamps) Check(pair.Value == File.GetLastWriteTimeUtc(pair.Key), "Original changed: " + pair.Key);
            }
            if (exclusionsOnly)
            {
                original.Call("Close", 0);
                using var parent = (ComDispatch)docs.Call("Add", 5, true)!;
                using var model = parent.QueryInterface(modelId);
                using var raw = model.RequireObject("TopPart");
                using var root = raw.QueryInterface(partId);
                Assign(parent, root, "Привод", "УЧ.211.00.00.000");
                string parentPath = Path.Combine(dir, "drive.a3d");
                parent.Call("SaveAs", parentPath);
                using var components = root.RequireObject("Parts");
                using var child = (ComDispatch)components.Call("AddFromFile", topPath, true, true)!;
                using var shared = (ComDispatch)components.Call("AddFromFile", parts[0], true, true)!;
                model.Call("RebuildDocument");
                parent.Call("Save");
                stamps.Add(parentPath, File.GetLastWriteTimeUtc(parentPath));
                var source = cad.ReadPackage(token);
                foreach (bool branch in new[] { false, true })
                {
                    var draft = new DesignationPlan(source, new DesignationTemplate()) { Prefix = branch ? "УЧ.302" : "УЧ.301" };
                    DesignationItem Item(string path) => draft.Items.Single(i => AssemblyPackage.Paths.Equals(i.Source.FileName, path));
                    var bracket = Item(parts[0]);
                    Check(bracket.Occurrences.Sum(n => n.Instances) == 4, "Expected four shared bracket insertions");
                    draft.ToggleExclusion(branch ? Item(topPath) : bracket);
                    if (!branch) draft.ToggleLoan(Item(parts[2]));
                    var job = new AssemblyPackage(PackageMode.Copy, draft, new[] { new PackageDocument(drawing, bracket) },
                        Path.Combine(dir, draft.Root.Stem), 22, PdfMode.Separate);
                    Console.WriteLine(cad.ProcessPackage(job, token));
                    Check(job.Map.ContainsKey(drawing) == branch && job.Map.ContainsKey(parts[0]) == branch &&
                        job.Map.ContainsKey(topPath) != branch && job.Files.Count == (branch ? 3 : 5), "Exclusion file set");
                    void CheckChildren(string path, string[] expected)
                    {
                        using var saved = (ComDispatch)docs.Call("Open", job.Map[path], false, true)!;
                        try
                        {
                            using var typed = saved.QueryInterface(modelId);
                            using var top = typed.RequireObject("TopPart");
                            using var list = top.RequireObject("Parts");
                            var found = new List<string>();
                            for (int i = 0; i < list.GetInt("Count"); i++)
                            {
                                using var item = list.RequireObject("Part", i);
                                found.Add(item.Get<string>("FileName"));
                            }
                            Check(found.Count == expected.Length && expected.All(x => found.Contains(x, AssemblyPackage.Paths)),
                                "Unexpected or missing insertions after reopening " + path);
                        }
                        finally { saved.Call("Close", 0); }
                    }
                    CheckChildren(parentPath, new[] { job.Map[branch ? parts[0] : topPath] });
                    if (!branch) CheckChildren(topPath, new[] { job.Map[parts[1]], parts[2], job.Map[parts[3]], job.Map[parts[4]] });
                    CheckMovedPackage(docs, docId, job, Path.Combine(dir, "Перенос", draft.Prefix));
                    foreach (var pair in stamps) Check(pair.Value == File.GetLastWriteTimeUtc(pair.Key), "Source changed " + pair.Key);
                    Check(!parent.GetBool("Changed") && components.GetInt("Count") == 2, "Original assembly was modified");
                    Console.WriteLine(branch ? "PASS: subassembly excluded, shared bracket and drawing retained." :
                        "PASS: all four bracket insertions and drawing excluded, deliberate loan retained.");
                }
                parent.Call("Close", 0);
                return;
            }
            Test(PackageMode.Pdf, plan);
            Test(PackageMode.Copy, plan);
            Exception? downgrade = null;
            for (int v = 22; v >= 19; v--)
                try { Test(PackageMode.Previous, plan, v); }
                catch (Exception ex) { downgrade = ex; Console.WriteLine(ex.Message); }
            var edit = new DesignationPlan(data,plan.Template,true);
            edit.Items.Single(i => i.Source.FileName == parts[0]).Manual = "УЧ.498";
            edit.Items.Single(i => i.Source.FileName == parts[1]).Manual = "УЧ.499";
            Test(PackageMode.Replace, edit);
            original.Call("Close",0);
            using (var outer = (ComDispatch)docs.Call("Add", 5, true)!)
            {
                using var outer3D = outer.QueryInterface(modelId);
                using var raw = outer3D.RequireObject("TopPart");
                using var root = raw.QueryInterface(partId);
                Assign(outer,root,"Привод","УЧ.211.00.00.000");
                outer.Call("SaveAs",Path.Combine(dir, "nested.a3d"));
                using var components = root.RequireObject("Parts");
                using var subassembly = (ComDispatch)components.Call("AddFromFile",topPath,true,true)!;
                outer3D.Call("RebuildDocument");
                outer.Call("Save");
                var multi = new DesignationPlan(cad.ReadPackage(token),new DesignationTemplate()) { Prefix = "УЧ.241" };
                multi.Calculate();
                Check(multi.Items.Count == 7, "Nested assembly");
                var nested = new AssemblyPackage(PackageMode.Copy, multi, Array.Empty<PackageDocument>(),
                    Path.Combine(dir,"Nested"),22,PdfMode.Separate);
                Console.WriteLine(cad.ProcessPackage(nested, token));
                outer.Call("Close", 0);
            }
            string steel = Path.Combine(dir, "frame.a3d");
            File.Copy(Path.Combine(samples, @"EasySteel\Model_1\Metal_structure_1.1.a3d"), steel);
            File.SetAttributes(steel, FileAttributes.Normal);
            using var frame = (ComDispatch)docs.Call("Open", steel, true, false)!;
            Check(AssemblyPackage.Paths.Equals(frame.Get<string>("PathName"), steel), "Unexpected fixture");
            if (frame.GetBool("Changed")) frame.Call("Save");
            var steelPlan = new DesignationPlan(cad.ReadPackage(token), new DesignationTemplate()) { Prefix = "УЧ.307" };
            steelPlan.Calculate();
            Console.WriteLine("EasySteel " + steelPlan.Items.Count(i => i.Body) + " local items");
            foreach (var item in steelPlan.Items.Take(6))
                Console.WriteLine(item.Original + " " + item.Name + " " + item.Source.Kind + " x " + item.Owner.InParent +
                    " / " + item.Owner.BodyIds?.Count + " " + item.Source.Material);
            var profiles = steelPlan.Items.Where(i => i.Body).ToList();
            Check(profiles.Sum(i => i.Owner.InParent) == 52 && profiles.All(i => !i.CanBorrow),
                "All 52 original EasySteel profiles must be transferred automatically");
            foreach (bool renumber in new[] { true, false })
            {
                steelPlan.Scope = renumber ? DesignationScope.All : DesignationScope.Selected;
                steelPlan.Root.Selected = true;
                steelPlan.Calculate();
                steelPlan.ToggleLoan(profiles[0]);
                Check(!steelPlan.Loans.Any() && profiles.All(i => i.Changed == renumber), "Embedded profiles cannot be borrowed");
                var steelJob = new AssemblyPackage(PackageMode.Copy, steelPlan, Array.Empty<PackageDocument>(),
                    Path.Combine(dir, renumber ? "Steel" : "SteelOriginalCodes"), 22, PdfMode.Separate);
                Check(steelJob.Files.Count == 1 && !steelJob.Allowed.Any(), "Only the steel assembly should be copied");
                Console.WriteLine(cad.ProcessPackage(steelJob, token));
                string outputPath = steelJob.Map[steel];
                using var saved = (ComDispatch)docs.Call("Open", outputPath, true, true)!;
                Check(AssemblyPackage.Paths.Equals(saved.Get<string>("PathName"), outputPath), "Unexpected steel copy");
                try
                {
                    var reopened = new DesignationPlan(cad.ReadPackage(token), steelPlan.Template);
                    var mapped = reopened.Items.Where(i => i.Body).ToArray();
                    Check(mapped.Length == profiles.Count && profiles.All(source =>
                        mapped.Count(result => result.Original == source.Code && result.Name == source.Name &&
                            result.Owner.InParent == source.Owner.InParent && !result.CanBorrow &&
                            result.Owner.BodyIds!.SetEquals(source.Owner.BodyIds!)) == 1),
                        "Reopened EasySteel profiles, designation, IDs and quantity");
                    Console.WriteLine($"Reopened EasySteel: {mapped.Length} items, {mapped.Sum(i => i.Owner.InParent)} bodies.");
                }
                finally
                {
                    saved.Call("Close", 0);
                    if (!frame.GetBool("Active")) frame.Set("Active", true);
                }
            }
            frame.Call("Close",0);
            if (downgrade != null) throw downgrade;
            Console.WriteLine("PASS: private KOMPAS package check.");
        }
        finally { Marshal.ReleaseComObject(lib); }
    }

    // Leave the first location accessible. A stale absolute path could
    // otherwise appear to work because KOMPAS searches for a missing file.
    private static void CheckMovedPackage(ComDispatch docs, Guid docId, AssemblyPackage job, string folder)
    {
        Directory.CreateDirectory(folder);
        string Moved(string path) => Path.Combine(folder, Path.GetFileName(path));
        foreach (var file in job.Files) File.Copy(file.Target, Moved(file.Target));
        foreach (var file in job.Files)
        {
            string path = Moved(file.Target);
            using var doc = (ComDispatch)docs.Call("Open", path, false, true)!;
            Check(AssemblyPackage.Paths.Equals(doc.Get<string>("PathName"), path), "Opened a file from the previous location");
            try
            {
                using var api = doc.QueryInterface(docId);
                var missing = new HashSet<string>(file.ExpectedLinks.Select(target =>
                    job.Allowed.Contains(target) ? target : Moved(target)), AssemblyPackage.Paths);
                if (api.GetOptional("ExternalFilesNames", false) is Array links)
                    foreach (string raw in links)
                    {
                        string actual = Path.GetFullPath(Path.Combine(folder, raw));
                        Check(!job.Map.Values.Contains(actual, AssemblyPackage.Paths), "Link to the previous folder: " + actual);
                        missing.Remove(actual);
                    }
                Check(missing.Count == 0, "Missing reference after relocation: " + string.Join(", ", missing));
            }
            finally { doc.Call("Close", 0); }
        }
        Console.WriteLine("PASS: relocated package with borrowed parts and a drawing.");
    }
}

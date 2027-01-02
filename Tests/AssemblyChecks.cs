using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr PreviewInput(IntPtr window, int message, IntPtr keys, IntPtr coordinates);

    private static void CheckRefreshSafety(AssemblyComposition tree, StockPlan changed)
    {
        // No CAD session: the small host hides the preview, all sizes are known
        // and the reader is replaced with controlled completion paths.
        foreach (var row in tree.Rows) row.Dimensions="100 × 100";
        using var form=TestWindow(710,600);
        var tabs=new TabControl { Dock=DockStyle.Fill };
        var page=new AssemblyPage(autosave:false);
        tabs.TabPages.Add(page);
        form.Controls.Add(tabs);
        form.Show();
        page.Display(tree);
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic;
        typeof(AssemblyPage).GetMethod("Remember",flags)!.Invoke(page,new object[]{changed});
        StockPlan? Last() => (StockPlan?)typeof(AssemblyPage).GetField("lastLayout",flags)!.GetValue(page);
        var grid=Descendants(page).OfType<DataGridView>().Single();
        var selected=grid.Rows.Cast<DataGridViewRow>().First(row=>!row.Cells[0].ReadOnly);
        selected.Cells[0].Value=true;
        selected.Cells["marking"].Value=true;
        void Respond(DialogResult answer,Action action)
        {
            using var timer=new System.Windows.Forms.Timer { Interval=25 };
            bool seen=false;
            timer.Tick+=(_,_)=>{
                var dialog=Application.OpenForms.OfType<ContentDialog>().FirstOrDefault();
                if (dialog==null) return;
                timer.Stop();
                dialog.Opacity=0;
                var button=Descendants(dialog).OfType<Button>().FirstOrDefault(b=>b.DialogResult==answer);
                if (button==null) { dialog.Close();return; }
                seen=true;
                button.PerformClick();
            };
            timer.Start();
            action();
            Check(seen,"Missing unsaved layout confirmation");
            var watch=Stopwatch.StartNew();
            while (page.Busy && watch.Elapsed.TotalSeconds<10) { Application.DoEvents();Thread.Sleep(5); }
            Check(!page.Busy,"Read did not finish");
        }
        Respond(DialogResult.Cancel,()=>Check(!page.CanClose(),"Cancelled close discarded a layout"));
        bool ran=false;
        Respond(DialogResult.Cancel,()=>page.ReadComposition("Чтение","Чтение",_=>{ ran=true;return tree; }));
        Check(!ran && Last()==changed,"Read started despite cancellation");
        foreach (bool cancel in new[]{true,false})
        {
            Respond(DialogResult.No,()=>page.ReadComposition("Чтение","Чтение",_=>{
                if (cancel) throw new OperationCanceledException();
                throw new IOException("Controlled read failure");
            }));
            Check(Last()==changed && changed.Edits!.Unsaved && selected.DataGridView==grid &&
                selected.Cells[0].Value is true && selected.Cells["marking"].Value is true,
                "Failed or cancelled read discarded selection, export flags or layout");
            var previous=page.Analyze();
            Check(previous.Assembly==null && previous.Models.Count==0 && previous.Text.Contains("предыдущий состав"),
                "A report must retain previous diagnostics without offering an unrelated product");
        }
        Respond(DialogResult.No,()=>page.ReadComposition("Чтение","Чтение",_=>tree));
        Check(Last()==null && selected.DataGridView==null,"Successful refresh retained a stale layout");
        Check(page.Analyze().Assembly==tree.Complete,"A successful read must enable transfer of the current product");
        form.Close();
        Console.WriteLine("PASS: unsaved layout, cancelled close, failed read, preserved choices and confirmed refresh.");
    }

    private static void ClickHeader(DataGridView grid, string name, bool group = false)
    {
        var column = grid.Columns[name];
        var bounds = grid.GetCellDisplayRectangle(column.Index, -1, true);
        if (!column.Frozen && bounds.Width < column.Width - grid.Dp(4))
        {
            grid.FirstDisplayedScrollingColumnIndex = column.Index;
            bounds = grid.GetCellDisplayRectangle(column.Index, -1, true);
        }
        Check(bounds.Width > 12, "Header is not visible " + name);
        int y = group ? ((AssemblyGrid)grid).GroupHeaderHeight / 2 : bounds.Bottom - grid.Dp(14);
        var pt = new IntPtr((y << 16) | (bounds.Left + bounds.Width / 2));
        PreviewInput(grid.Handle, 0x200, IntPtr.Zero, pt);
        PreviewInput(grid.Handle, 0x201, new IntPtr(1), pt);
        // A transparent test window cannot win WindowFromPoint, so Windows
        // omits the Click between the physical down and up notifications.
        typeof(DataGridView).GetMethod("OnMouseClick", System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic)!.Invoke(grid, new object[] {
                new MouseEventArgs(MouseButtons.Left, 1, bounds.Left + bounds.Width / 2, y, 0) });
        PreviewInput(grid.Handle, 0x202, IntPtr.Zero, pt);
        Application.DoEvents();
    }

    private static T PageField<T>(AssemblyPage page, string name) =>
        (T)typeof(AssemblyPage).GetField(name, System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic)!.GetValue(page)!;

    private static void ActivateCounter(LinkLabel link) =>
        typeof(LinkLabel).GetMethod("OnLinkClicked", System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic)!.Invoke(link, new object[] { new LinkLabelLinkClickedEventArgs(link.Links[0]) });

    private static void CheckPartMessages(AssemblyPage page, List<DataGridViewRow> rows)
    {
        var item = ((ComponentNode)rows[0].Tag).Item;
        var results = PageField<Dictionary<ComponentRow,ExportResult>>(page,"results");
        var review = PageField<Dictionary<ComponentRow,ReviewIssue[]>>(page,"review");
        void Refresh() => typeof(AssemblyPage).GetMethod("RefreshChecks", System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic)!.Invoke(page,null);
        var saved = results[item] = new ExportResult();
        saved.Files.Add(@"C:\Parts\Скоба.dxf");
        Refresh();
        Check(rows.All(r=>Equals(r.Cells["result"].Value,"") && r.Cells["select"].ToolTipText == saved.Details),
            "File names and success markers must stay out of the part check");
        int CounterValue(LinkLabel link) => int.Parse(link.Text.Split(' ').Last());
        var errorLink = PageField<LinkLabel>(page,"errorLink");
        var warningLink = PageField<LinkLabel>(page,"warningLink");
        int oldErrors = CounterValue(errorLink), oldWarnings = CounterValue(warningLink);
        saved.Errors.Add("Не создан файл");
        saved.Warnings.Add("Не определён радиус");
        review[item] = new[]{new ReviewIssue("Не определён радиус"),new ReviewIssue("Не замкнут контур",IssueLevel.Error)};
        item.PreviewProblem="Ошибка построения";
        Refresh();
        Check(CounterValue(errorLink)==oldErrors+3 && CounterValue(warningLink)==oldWarnings+1,
            "Do not double count repeated occurrences or reports of the same message");
        int flagged = rows[0].DataGridView.Rows.Cast<DataGridViewRow>()
            .Where(r => r.Tag is ComponentNode && r.Cells["result"].Value is string { Length: > 0 })
            .Select(r => ((ComponentNode)r.Tag).Item).Distinct().Count();
        Check(PageField<OptionCheck>(page,"onlyIssues").Text.EndsWith($"({flagged})"),
            "Refresh must immediately count distinct components with issues");
        var grid = rows[0].DataGridView;
        var visibleBefore = grid.Rows.Cast<DataGridViewRow>().Where(r=>r.Visible).ToList();
        ActivateCounter(warningLink);
        Check(rows.All(r=>r.Visible) && grid.Rows.Cast<DataGridViewRow>().Where(r=>r.Visible).All(r =>
            r.Tag is ComponentNode n && PageField<Dictionary<ComponentRow,ReviewIssue[]>>(page,"partIssues")[n.Item]
                .Any(i=>i.Level==IssueLevel.Warning)), "Match every occurrence by any issue, without unrelated parents");
        ActivateCounter(warningLink);
        Check(visibleBefore.SequenceEqual(grid.Rows.Cast<DataGridViewRow>().Where(r=>r.Visible)), "Restore tree after category filter");
        foreach (var row in rows)
        {
            var cell=row.Cells["result"];
            var lines=((string)cell.Value).Split('\n');
            Check(lines.Length==4 && lines[0]==saved.Errors[0] && lines.Contains(item.PreviewProblem) &&
                review[item].All(i=>lines.Contains(i.Text) && cell.ToolTipText.Contains(i.Description)) &&
                cell.Style.ForeColor == InterfaceStyle.Error, "Missing or duplicated issues on repeated part");
        }
        rows[0].Cells["marking"].Value = true;
        Check(rows.All(r=>Equals(r.Cells["result"].Value,"") &&
            !r.Cells["select"].ToolTipText.Contains(@"C:\Parts")),"Edited options left stale issues or file names");
        rows[0].Cells["marking"].Value = false;
        var dimensions = typeof(AssemblyPage).GetMethod("SetDimensions", System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic)!;
        string original = item.Dimensions;
        dimensions.Invoke(page,new object[]{item,"н/д","Ошибка измерения",Array.Empty<ReviewIssue>()});
        Check(rows.All(r=>Equals(r.Cells["result"].Value,"Ошибка измерения")), "Missing measurement error");
        dimensions.Invoke(page,new object[]{item,original,"",Array.Empty<ReviewIssue>()});
        Check(rows.All(r=>Equals(r.Cells["result"].Value,"")), "Corrected measurement left a stale issue");
        string bend="Гиб 1 · до кромки 10 мм, минимум 15 мм";
        dimensions.Invoke(page,new object[]{item,original,"",new[]{new ReviewIssue(bend,IssueLevel.Error)}});
        review[item]=new[]{new ReviewIssue(bend,IssueLevel.Error)};
        Refresh();
        Check(rows.All(r=>Equals(r.Cells["result"].Value,bend)), "Bend issue missing or duplicated on repeated parts");
        rows[0].Cells["marking"].Value=true;
        Check(rows.All(r=>Equals(r.Cells["result"].Value,bend)), "Changing marking lost the measured bend issue");
        rows[0].Cells["marking"].Value=false;
        dimensions.Invoke(page,new object[]{item,original,"",Array.Empty<ReviewIssue>()});
        Check(rows.All(r=>Equals(r.Cells["result"].Value,"")), "Corrected bend left a stale issue");
    }

    private static void CheckAssemblyMenus(Form form, AssemblyPage page)
    {
        var filter = PageField<OptionCheck>(page,"onlyIssues");
        var reports=PageField<CommandButton>(page,"reportsMenu");
        Check(reports.Text=="Отчёты","Reports open directly");
        InspectModal<ReportsDialog>(reports.PerformClick,dialog=>
        {
            Check(!form.OwnedForms.OfType<AnchoredPopup>().Any() && !dialog.Scope.HasSelection &&
                dialog.Scope.Files.Count(f=>f.Kind==ReportKind.Blanks)==1 &&
                dialog.Scope.Files.Count(f=>f.Kind==ReportKind.Pdo)==1,"Whole product reports missing or duplicated");
        });
        Check(!filter.Checked && !page.Busy,"Dismissing reports ran a command");
        var review=OpenAssemblyActions(page,"inspect");
        Check(Descendants(review).OfType<CommandButton>().Any(c=>c.Text=="Проверить изделие"),"Missing review command");
        review.Dismiss();
        var size=form.ClientSize;
        form.ClientSize=new Size(form.Dp(720),size.Height);
        ClickAssemblyCommand(page,"markMenu","Выбрать все");
        ClickAssemblyCommand(page,"markMenu","Снять все");
        form.ClientSize=size;
        review=OpenAssemblyActions(page,"inspect");
        Check(!Descendants(review).OfType<CommandButton>().Any(c=>c.Text=="Снять все"),"Stale tree action");
        review.Dismiss();
    }

    // Prefer a small batch that fits on one sheet, regardless of the assembly's naming convention.
    private static ComponentRow SampleSheet(AssemblyComposition assembly, bool requireBends = false) => assembly.Rows
        .Where(row => row.CanDxf && (!requireBends || row.AvailableOptions.HasFlag(ExportOptions.BendAngles)))
        .OrderBy(row => row.Quantity)
        .ThenBy(row => row.Amount.Kg ?? double.MaxValue)
        .First();

    private static void CheckPartOccurrences()
    {
        const string basis = "999.00.000.000.001", mirror = basis + "-01";
        // Suffixes need not coincide with the API indices. The -02 here
        // is an ordinary right-handed embodiment at index 1.
        string[] numbers = { basis, basis + "-02", mirror, mirror + ".1" };
        int Resolve(string number, bool left, int inserted = 0, int parent = 0, bool unchanged = false) =>
            new PartOccurrence(number, left, unchanged).Resolve(inserted, numbers.Length,
                i => numbers[i], i => i >= 2, (child, source) => child >= 2 && source == parent);
        Check(Resolve(basis, false) == 0 && Resolve(numbers[1], false, 1) == 1 &&
            Resolve(mirror, true, 2) == 2, "Native M3D embodiment");
        Check(Resolve(ExportFiles.WithoutCode(mirror + "$|МД"), true) == 2 &&
            Resolve(mirror + ".1", true) == 3, "Mirrored base occurrence and additional number");
        Check(Resolve("Местное обозначение-01", false) == 0 && Resolve("", true, 2) == 2,
            "An unrelated local designation cannot select an embodiment");
        bool Plain(string marking, string? source, string? code) =>
            PartOccurrence.SameUncodedMarking(ExportFiles.CleanMarking(marking),source,code);
        Check(Plain(basis+"$|",basis,"") && Plain("", "", "") && !Plain(basis+"$|МД",basis,"") &&
            !Plain(basis,basis,"МД") && !Plain(basis+" МД",basis+" МД","") &&
            !Plain(mirror,basis,"") && !Plain(mirror+".1",mirror,"") &&
            !Plain(basis,null,"") && !Plain(basis,basis,null), "Only an unchanged designation with a known empty code");
        const string structured = basis + "$|-$|02$|$|$|$|";
        Check(ExportFiles.CleanMarking(structured)==numbers[1] && Plain(structured,numbers[1],"") &&
            ExportFiles.CleanMarking(basis+"$|-$|02$|.$|1$| $|МД")==numbers[1]+".1 МД" &&
            ExportFiles.CleanMarking(basis+"$|-$|$|.$|$| $|ЭСБ")==basis+" ЭСБ" &&
            ExportFiles.CleanMarking(basis+"$|-$|$|.$|$|$|ЭСБ")==basis+"ЭСБ" &&
            ExportFiles.CleanMarking(basis+"$|/$|03$|.$|2$|$|")==basis+"/03.2" &&
            !Plain(basis+"$|-$|02$|$|$| $|МД",numbers[1],"МД"),
            "KOMPAS API delimiters are structural. Keep only the visible separators of populated fields");
        const string spaced = basis + " - 02";
        Check(Plain(spaced,numbers[1],"") && Plain(numbers[1],spaced,"") &&
            Plain(basis+"\u00a0-\u202f02",numbers[1],"") && Plain(spaced+".1",numbers[1]+".1","") &&
            !Plain(spaced,mirror,"") && !Plain(spaced+".1",numbers[1]+".2","") &&
            !Plain("А - Б.001-02","А-Б.001-02","") && !Plain("ТСТ.0 01-02","ТСТ.001-02","") &&
            !Plain(spaced,numbers[1],"МД") && !Plain(spaced,numbers[1],null) && !Plain(spaced,null,""),
            "Compare spacing at the execution separator only, with a confirmed empty document code");
        Check(Resolve(spaced,true,1,unchanged:true)==1 && Resolve(spaced,false,1,unchanged:true)==1,
            "The private M3D must keep the inserted index even when its marking is compact");
        Reject(() => Resolve(spaced,true,2,unchanged:true));
        Check(Resolve(basis,true,unchanged:true)==0 && Resolve(mirror,false,2,unchanged:true)==2 &&
            Resolve(mirror,true,2,unchanged:true)==2, "Reflection keeps the inserted M3D index in either orientation");
        Reject(() => Resolve(mirror,true,unchanged:true));
        Reject(() => Resolve(mirror, false));
        void Unresolved(Func<int> resolve)
        {
            try { resolve(); }
            catch (UnresolvedMirrorException) { return; }
            throw new Exception("Ambiguous mirror selected an unverified embodiment");
        }
        Unresolved(() => Resolve(numbers[1], true));
        Unresolved(() => Resolve(mirror, true, parent: 1));
        Unresolved(() => Resolve(basis, true));
        Unresolved(() => Resolve("Без пары-01", true));
        Unresolved(() => Resolve("", true));
        Reject(() => Resolve(basis, false, 7));
        numbers[3] = mirror;
        Unresolved(() => Resolve(mirror, true));
        Check(Resolve(mirror, true, 2) == 2, "Do not guess when the actual index is known");

        var right = new ComponentRow { Kind = ComponentKind.Part, Marking = mirror, FileName = "part.m3d",
            SourceDigest = "test", PartReference = 5,
            Occurrence = new PartOccurrence(mirror, false) };
        var left = right.ForBranch(1);
        left.Occurrence = new PartOccurrence(mirror, true);
        Check(right.Embodiment == left.Embodiment && right.Key != left.Key &&
            ComponentInspections.Identity(right) != ComponentInspections.Identity(left),
            "Keep sides separate when the designation or code is unconfirmed");
        right.Occurrence = new PartOccurrence(mirror,false,true);
        left.Occurrence = new PartOccurrence(mirror,true,true);
        Check(right.Key==left.Key && ComponentInspections.Identity(right)!=ComponentInspections.Identity(left),
            "An uncoded reflection shares the export row, not the assembly orientation check");
        foreach (bool reflectedFirst in new[]{true,false})
        {
            var data = new AssemblyComposition();
            var root = data.Add(new ComponentRow { Kind=ComponentKind.Product, Name="Рама" });
            var first = data.Add((reflectedFirst ? left : right).ForBranch(2),root);
            var second = data.Add((reflectedFirst ? right : left).ForBranch(2),root);
            Check(data.PositionCount==1 && first.Item==second.Item && first.Item.Quantity==4 &&
                first.Item.Occurrence!.Value.LeftHanded==reflectedFirst, "Repeated part and its reflection share one position");
        }
        foreach (bool reflectedFirst in new[]{false,true})
        foreach (string apiMarking in new[]{structured,spaced})
        foreach (bool mixed in new[]{false,true})
        {
            var data = new AssemblyComposition();
            var root = data.Add(new ComponentRow { Kind=ComponentKind.Product, Name="Учебный стенд" });
            for(int k=0;k<12;k++)
            {
                bool reflected = k<6 ? reflectedFirst : !reflectedFirst;
                string marking = ExportFiles.CleanMarking(mixed && k>=6 ? numbers[1] : apiMarking);
                var item = new ComponentRow { Kind=ComponentKind.Part, Marking=marking, Name="Панель стенда",
                    FileName="panel.m3d", Embodiment=1, PartPath=new[]{k},
                    Occurrence=new PartOccurrence(marking,reflected,Plain(marking,numbers[1],"")) };
                data.Add(item,root);
            }
            var node=data.UniqueComponents.Single();
            var combined=node.Item;
            Check(data.PositionCount==1 && combined.Quantity==12 && node.PartIndices?.Count==12 &&
                combined.Marking==ExportFiles.CleanMarking(apiMarking) && combined.ExportMarking==combined.Marking &&
                combined.Occurrence!.Value.LeftHanded==reflectedFirst,
                "Six placements and six reflections must retain one original designation and all instances");
            var separate=combined.ForBranch(1);
            separate.FileName="another.m3d";
            Check(separate.Key!=combined.Key,"A matching execution suffix in another M3D must stay separate");
        }
        Console.WriteLine("PASS: KOMPAS system separators, spaced execution numbers, 6 + 6 placements, both orders.");
        var other = left.ForBranch(1);
        other.Embodiment=2;
        Check(other.Key!=left.Key,"Different M3D indices stay independent");
        other=left.ForBranch(1);
        other.Material="09Г2С";
        Check(other.Key!=left.Key,"Reflection does not erase a different material");
        other=left.ForBranch(1);
        other.Occurrence=new PartOccurrence(mirror,true,false);
        Check(other.Key!=right.Key,"An explicit code or unconfirmed identity must not merge opposite sides");
    }

    private static void CheckTemporaryCleanup()
    {
        int closed = 0;
        Check(KompasAssembly.WithCleanup(() => 42, () => closed++) == 42 && closed == 1, "Close even on success");
        var cancelled = new OperationCanceledException();
        var operation = new UserInputException("Test operation");
        var cleanup = new IOException("Test cleanup");
        var lost = new AssemblyUnavailableException("Disconnected");
        void Expect(Exception? primary, Exception? secondary, Exception expected)
        {
            int attempts = 0;
            try
            {
                KompasAssembly.WithCleanup(() => primary == null ? 1 : throw primary, () =>
                {
                    attempts++;
                    if (secondary != null) throw secondary;
                });
                throw new InvalidOperationException("Expected operation or cleanup to fail");
            }
            catch (Exception ex) { Check(ReferenceEquals(ex, expected), "Wrong failure returned after cleanup"); }
            Check(attempts == 1, "Cleanup must run exactly once");
        }
        Expect(null, cleanup, cleanup);
        Expect(operation, null, operation);
        Expect(operation, cleanup, operation);
        Expect(cancelled, cleanup, cancelled);
        Expect(lost, cleanup, lost);
        Expect(operation, lost, lost);
        Console.WriteLine("PASS: preserve CAD failures, cancellation and disconnection during temporary document cleanup");
    }

    private static void CheckAssemblyModel(string folder)
    {
        CheckTemporaryCleanup();
        CheckComponentOpening(folder);
        CheckAssemblyConnection();
        CheckPartOccurrences();
        CheckCadActivity();
        CheckNetworkLinks();
        CheckAssemblyActivity();
        CheckAssemblyWorkspace();
        CheckModelDiagnostics();
        CheckPreviewFrames();
        CheckSheetLayers();
        CheckLargeAssemblyGrid(folder);
        CheckProductionModel(folder);
        ComponentRow Part(int index = 0) => new ComponentRow
        {
            Kind = ComponentKind.Part, Marking = "АБВГ.123", Name = "Скоба/левая",
            FileName = Path.Combine(folder, "parts", "скоба.m3d"), Embodiment = index, Unfold = true, Sheet = true,
            Material = "Лист$d3х1000х2000 ГОСТ 19903-2015;08Х18Н10(AISI 304) ГОСТ 5582-75$"
        };
        var data = new AssemblyComposition();
        var root = data.Add(new ComponentRow { Kind = ComponentKind.Product, Name = "Корпус", Marking = "ТСТ.100" });
        var branch = data.Add(new ComponentRow { Kind = ComponentKind.Assembly, Name = "Узел 1", Quantity = 2 }, root);
        var leaf = data.Add(Part(), branch);
        data.Add(Part(), branch);
        var second = Part();
        second.FileName = second.FileName.ToUpperInvariant();
        var direct = data.Add(second, root);
        data.Add(Part(1), root);
        var other = Part();
        other.FileName = Path.Combine(folder, "copy", "скоба.m3d");
        data.Add(other, root);
        Check(data.Rows.Count == 5 && leaf.Item == direct.Item && leaf.Item.Quantity == 3 &&
            leaf.InParent == 1 && direct.InParent == 1 && branch.InParent == 2 && leaf.Depth == 2,
            "Hierarchy, quantities or embodiments");
        Check(ExportFiles.ProductFolder(folder, data.Product) == Path.Combine(folder, "ТСТ.100 Корпус") &&
            ExportFiles.ProductFolder(Path.Combine(folder, "ТСТ.100 Корпус"), data.Product) == Path.Combine(folder, "ТСТ.100 Корпус"),
            "Default export folder");
        Reject(() => data.CheckCurrent(new AssemblyComposition()));
        var stale = new AssemblyComposition();
        foreach (var item in data.Rows) stale.Add(item);
        stale.Reference++;
        Reject(() => data.CheckCurrent(stale));
        var missing = Part();
        missing.Problem = "Нет файла";
        Check(!new ExportChoice(missing, true, true).Selected && !new ExportChoice(data.Product, false, true).Selected,
            "Incorrect format availability");
        var pipe = new ComponentRow { Kind = ComponentKind.Body, Name = "Труба", Marking = "ТСТ.101",
            Material = "Труба$d57x3,5 ГОСТ 8732-78;08Х18Н10(AISI 304) ГОСТ 8731-74$", Quantity = 2 };
        Check(pipe.CanIges && !pipe.CanDxf && ExportFiles.Stem(pipe) ==
            "Труба 57х3,5 _ 08Х18Н10 (AISI 304) _ ТСТ.101 _ Труба _ 2 шт", "Round tube name");
        var cylinder = new ComponentRow { Kind = ComponentKind.Part, Name = "Втулка", Marking = "Т.002",
            Material = pipe.Material, TubeFeatures = (2, 1) };
        Check(!pipe.RoundPart && cylinder.RoundPart && cylinder.AvailableOptions == ExportOptions.Tube &&
            new ExportChoice(cylinder, true, false, ExportOptions.Sheet | ExportOptions.RemoveThreads).Options ==
                ExportOptions.RemoveThreads && !new ProductMaterial("Труба 40х20х2").RoundPipe &&
            new ProductMaterial("Труба 76×6").AxialLength(68, 200, 68, true) == "200,0" &&
            new ProductMaterial("Труба 60.3 x 3").RoundPipe, "Pipe options and machined diameter");
        var rectangular = new ComponentRow { Kind = ComponentKind.Part, Material = "Труба 75х45х4;С255",
            TubeFeatures = (2, 1) };
        Check(rectangular.TubePart && !rectangular.RoundPart && rectangular.AvailableOptions == ExportOptions.Tube &&
            new ExportChoice(rectangular,true,false,ExportOptions.RemoveChamfers|ExportOptions.Sheet).Options ==
                ExportOptions.RemoveChamfers && !pipe.TubePart, "Rectangular tube IGES operations on single parts");
        var square = new ProductMaterial("ПК-75x75x3,5-С255-ГОСТ 30245-2012");
        Check(square.ProfileSection==(75d,75d) && square.WallThickness==3.5 && square.Grade=="С255" &&
            square.StockKey==new ProductMaterial("Труба 75х75х3,5 ГОСТ 30245-2012;С255").StockKey &&
            !new ProductMaterial("ПК-75х35х3-С255-ГОСТ 30245-2012").Pipe &&
            !new ProductMaterial("ПК-25х25х15-С255-ГОСТ 30245-2012").Pipe &&
            !new ProductMaterial("ПК-75х75х3").Pipe && !new ProductMaterial("ПК-75х75х3").FlatCandidate, "Steel catalogue square tube with explicit stock and grade");
        var lengthStock = new ProductMaterial("Труба 76х6х2000 кр-04Х18Н10(ЭИ842, ЭП550) ГОСТ 9940-81");
        Check(lengthStock.RoundPipe && lengthStock.Stock == "Труба 76х6" &&
            lengthStock.Grade == "04Х18Н10 (ЭИ842, ЭП550)" && lengthStock.AxialLength(68, 68, 200, true) == "200,0" &&
            !new ProductMaterial("Труба 100х30х3").RoundPipe && !new ProductMaterial("Труба 50х50х3").RoundPipe,
            "Stock length mistaken for a rectangular profile or model length");
        pipe.Material = "Труба 50х50х3 08Х18Н10 (AISI 304)";
        Check(ExportFiles.Stem(pipe) == "Труба 50х50х3 _ 08Х18Н10 (AISI 304) _ ТСТ.101 _ Труба _ 2 шт",
            "Profile tube name");
        data.Add(pipe, root);
        Check(!data.Product.CanIges && !branch.Item.CanIges && !leaf.Item.CanIges && leaf.Item.CanDxf &&
            ExportFiles.Stem(leaf.Item) == "Лист 3 _ 08Х18Н10 (AISI 304) _ АБВГ.123 _ Скоба_левая _ 3 шт",
            "Sheet export format");
        Check(ExportFiles.Stem(new ComponentRow { Kind = ComponentKind.Product, Name = "CON." }) == "_CON", "Unsafe folder");
        var numbered = Part();
        numbered.Marking = "МД.001-01 ЭМД";
        Check(ExportFiles.Stem(numbered).Contains(" _ МД.001-01 _ ") && numbered.Marking.EndsWith("ЭМД") &&
            ExportFiles.WithoutCode("ТСТ.101МД") == "ТСТ.101" &&
            ExportFiles.WithoutCode("ТСТ.101-02 МД") == "ТСТ.101-02" &&
            ExportFiles.WithoutCode("МД.001-02 А") == "МД.001-02 А" &&
            ExportFiles.Stem(new ComponentRow { Kind = ComponentKind.Product, Name = "Блок",
                Marking = "ТСТ.100 ЭСБ" }) == "ТСТ.100 Блок", "Document suffix removal");
        numbered.ModelNumber = "МД.001-01";
        numbered.Marking = "МД.001-01 КОД";
        Check(numbered.ExportMarking == numbered.ModelNumber, "KOMPAS document code");
        Check(ProductMaterial.Dimension(2.15) == "2,2" && ProductMaterial.Mm(2.157) == "2,157",
            "Only displayed dimensions should be rounded");
        var plate = Part();
        plate.Material = "Лист рифленый-квинтет АМГ2Н2Р 3х1000х2000 ГОСТ 21631-2023";
        plate.ModelThickness = 1;
        Check(plate.Spec.ShortName == "Лист 3 АМГ2Н2Р" && plate.Warning.Length > 0, "Plain material or warning");
        plate.Material = "Прокладка лист 3";
        Check(!plate.CanIges && !plate.CanDxf, "Non-stock geometry offered for cutting");

        string stem = ExportFiles.AvailableBase(folder, Part());
        var result = new ExportResult();
        var dxf = new CuttingDxf();
        dxf.Line(0, 0, 10, 0);
        Reject(() => dxf.Save(stem + ".dxf"));
        dxf.Arc(5, 0, 5, 180, 0, true);
        dxf.Circle(5, 2, 1.25);
        dxf.Bend(3, 0, 3, 4);
        ExportFiles.Write(result, stem + ".dxf", dxf.Save);
        string contents = File.ReadAllText(stem + ".dxf").Replace("\r", "");
        Check(contents.Contains("\n50\n0\n51\n180\n") && contents.Contains("\n40\n1.25\n") &&
            contents.Contains("$INSUNITS\n70\n4\n") && contents.Contains("\n8\nBEND\n6\nK5LT_CHAIN_LINE_WITH_2_POINTS\n62\n7\n370\n35\n") &&
            contents.Contains("\n8\n0\n6\nK5LT_BASIC\n62\n150\n420\n33023\n370\n70\n") && contents.EndsWith("0\nEOF\n"), "DXF units, arc or decimal format");
        Check(ExportFiles.AvailableBase(folder, Part()) == stem + " (1)", "Existing file not protected");
        ExportFiles.Write(result, stem + ".dxf", file => File.WriteAllText(file, "collision"));
        ExportFiles.Write(result, stem + ".igs", file => File.WriteAllText(file, "PK invalid IGES"));
        Check(result.Files.Count == 1 && result.Errors.Count == 2 && !File.Exists(stem + ".igs") &&
            File.ReadAllText(stem + ".dxf").Replace("\r", "") == contents, "Overwritten or partial output");
        File.Delete(stem + ".dxf");
        leaf.Item.HasSheetChamfers=true;
        using var page = new AssemblyPage();
        page.Display(data);
        var grid = Descendants(page).OfType<DataGridView>().Single();
        var repeated = grid.Rows.Cast<DataGridViewRow>().Where(r => r.Tag is ComponentNode node && node.Item == leaf.Item).ToList();
        var groups = grid.Rows.Cast<DataGridViewRow>().Where(r => r.Tag is int).Select(r => r.Cells["name"].Value);
        Check(groups.SequenceEqual(new[] { "Сборочные единицы", "Детали", "Детали" }), "Specification headings");
        Check(leaf.Item.FullMaterial == "Лист 3х1000х2000 ГОСТ 19903-2015\n08Х18Н10(AISI 304) ГОСТ 5582-75",
            "Material lost the specification or dimensions");
        Check(grid.Rows.Count == 10 && grid.Rows[0].Cells[0].ReadOnly && repeated.Count == 2 &&
            grid.Rows.Cast<DataGridViewRow>().All(r => r.Cells[0].Value is not true), "Initial export selection");
        repeated[1].Cells[0].Value = true;
        Check(repeated[0].Cells[0].Value is true, "Repeated selection did not propagate");
        repeated[0].Cells["chamferLines"].Value=false;
        Check(repeated[1].Cells["chamferLines"].Value is false,"Hide strokes for every occurrence");
        repeated[1].Cells["chamferLines"].Value=true;
        Check(repeated[0].Cells["chamferLines"].Value is true,"Restore strokes for every occurrence");
        repeated[0].Cells["angles"].Value=true;
        Check(repeated[1].Cells["angles"].Value is true && repeated[1].Cells["rightAngles"].Value is false,
            "Right angle text is optional");
        repeated[1].Cells["rightAngles"].Value=true;
        Check(repeated[0].Cells["rightAngles"].Value is true,"Synchronize 90-degree labels");
        repeated[0].Cells["angles"].Value=false;
        Check(repeated[1].Cells["rightAngles"].Value is false,"Clearing arrows clears 90-degree text");
        repeated[1].Cells["rightAngles"].Value=true;
        Check(repeated[0].Cells["angles"].Value is true,"Selecting 90 degrees also enables arrows");
        repeated[0].Cells["angles"].Value=false;
        repeated[0].Cells["marking"].Value = true;
        Check(repeated[1].Cells["marking"].Value is true && repeated[0].Cells["angles"].Value is false &&
            grid.Rows.Cast<DataGridViewRow>().Where(r => r.Tag is not ComponentNode n || !n.Item.CanDxf)
                .All(r => r.Cells["angles"].ReadOnly && r.Cells["marking"].ReadOnly && r.Cells["frw"].ReadOnly),
            "DXF settings must follow repeated positions and stay unavailable on non-sheets");
        Check(new ExportChoice(pipe, true, true, ExportOptions.Mark).Options == ExportOptions.None, "Marking on pipe");
        using var form = TestWindow(1490,750);
        var tabs = new TabControl { Dock = DockStyle.Fill };
        form.Controls.Add(tabs);
        tabs.TabPages.Add(page);
        var preview = Descendants(page).OfType<AssemblyPreview>().Single();
        preview.Paused = true;
        form.Show();
        Application.DoEvents();
        var dimensions = preview.Controls.OfType<CommandButton>().Single(c => c.Text == "Размеры");
        var flatButton = preview.Controls.OfType<Button>().Single(c => c.Text == "Развёртка");
        grid.CurrentCell = repeated[0].Cells["name"];
        Check(!dimensions.Visible && flatButton.Visible, "Dimension control outside flat view");
        flatButton.PerformClick();
        Check(dimensions.Visible && dimensions.Icon==Symbol.Preview, "Dimensions must be visible by default");
        dimensions.PerformClick();
        grid.CurrentCell = grid.Rows[0].Cells["name"];
        Check(!dimensions.Visible, "Dimension control on assembly");
        grid.CurrentCell = repeated[1].Cells["name"];
        Check(dimensions.Visible && dimensions.Icon==Symbol.PreviewOff && repeated[1].Cells["marking"].Value is true,
            "Changing component reset preview preference or changed export options");
        preview.Controls.OfType<Button>().Single(c => c.Text == "Модель").PerformClick();
        Check(!dimensions.Visible, "Dimension control in 3D mode");
        ClickHeader(grid, "select");
        Check(grid.Rows.Cast<DataGridViewRow>().All(r => r.Cells[0].ReadOnly || r.Cells[0].Value is true), "Check all in header");
        ClickHeader(grid, "select");
        Check(grid.Rows.Cast<DataGridViewRow>().All(r => r.Cells[0].Value is false), "Clear all in header");
        CheckAssemblyMenus(form, page);
        PageField<OptionCheck>(page,"detailed").Checked = true;
        page.ChangeParameters(AssemblyPage.ParameterView.All);
        var sheetGrid = (AssemblyGrid)grid;
        grid.HorizontalScrollingOffset = 0;
        var sheetHeader = sheetGrid.GroupHeaderBounds("Листовые заготовки");
        Check(grid.Columns["result"].HeaderText == "Проверка детали" &&
            !grid.Columns.Cast<DataGridViewColumn>().Any(c=>c.HeaderText=="Выгрузка") &&
            sheetGrid.GroupHeaderBounds("Трубные заготовки").IsEmpty &&
            sheetHeader.Height>0 && sheetHeader.Left==grid.GetCellDisplayRectangle(grid.Columns["angles"].Index,-1,true).Left &&
            sheetHeader.Right==grid.GetCellDisplayRectangle(grid.Columns["frw"].Index,-1,true).Right,
            "Sheet heading must span all four options and no other columns");
        ClickHeader(grid, "angles", group:true);
        Check(!grid.Columns["angles"].HeaderCell.ContextMenuStrip.Visible && repeated[0].Cells["angles"].Value is false,
            "Clicking the sheet caption must not run the underlying option");
        ClickHeader(grid, "angles");
        Check(repeated.All(r=>r.Cells["angles"].Value is true), "Sheet header checkbox did not select eligible parts");
        ClickHeader(grid, "angles");
        var allAngles = (ToolStripMenuItem)grid.Columns["angles"].HeaderCell.ContextMenuStrip.Items[1];
        Check(allAngles.Text == "Для всех" && allAngles.DropDownItems.Count == 3, "Three bulk bend modes");
        foreach (int mode in new[] { 2, 1, 0 })
        {
            allAngles.DropDownItems[mode].PerformClick();
            Check(grid.Rows.Cast<DataGridViewRow>().All(r =>
                (r.Cells["angles"].Value is true) == (mode != 0 && !r.Cells["angles"].ReadOnly) &&
                (r.Cells["rightAngles"].Value is true) == (mode == 2 && !r.Cells["angles"].ReadOnly)),
                "Apply bend mode to eligible rows only");
        }
        foreach (string name in new[] { "select", "marking", "frw" })
        {
            var header = grid.Columns[name].HeaderCell;
            var menu = header.ContextMenuStrip;
            Check(menu.Items[1].Text == "Выбрать все" && menu.Items[2].Text == "Снять все", "Missing commands");
            menu.Items[1].PerformClick();
            Check(grid.Rows.Cast<DataGridViewRow>().All(r => (r.Cells[name].Value is true) != r.Cells[name].ReadOnly),
                "Header menu mass selection " + name);
            menu.Items[2].PerformClick();
            Check(grid.Rows.Cast<DataGridViewRow>().All(r => r.Cells[name].Value is not true) &&
                header.ToolTipText.Length < 200, "Header menu mass clearing " + name);
        }
        CheckPartMessages(page,repeated);
        repeated[0].Cells[0].Value = true;
        var previousOrder = grid.Rows.Cast<DataGridViewRow>().ToArray();
        foreach (string column in new[] { "name", "drawing", "material", "result", "mark" })
        {
            ClickHeader(grid, column);
            Check(grid.Columns[column].HeaderCell.SortGlyphDirection == SortOrder.Ascending, "Ascending " + column);
            ClickHeader(grid, column);
            Check(grid.Columns[column].HeaderCell.SortGlyphDirection == SortOrder.Descending, "Descending " + column);
            ClickHeader(grid, column);
            Check(grid.Rows.Cast<DataGridViewRow>().SequenceEqual(previousOrder), "Reset " + column);
        }
        form.Hide();
        var purchased = new ComponentRow
        {
            Kind = ComponentKind.Assembly, SectionName = "Прочие изделия", Name = "Покупной узел"
        };
        Check(purchased.Purchased && purchased.Section == SpecificationSection.Other &&
            !purchased.CanDxf && !purchased.CanIges, "Purchased assembly");
        Check(!grid.Columns.Contains("format") && !grid.Columns.Contains("zone") && grid.Columns.Contains("drawing"),
            "Specification columns");
        purchased.Standard = true;
        purchased.Material = "Сталь";
        Check(purchased.FullMaterial == "" && purchased.TypeName == "Прочее изделие",
            "Explicit specification section must override the library flag");
        var query = Descendants(page).OfType<TextBox>().Single(t => t.AccessibleName == "Поиск по дереву");
        query.Text = "скобА  19903";
        Check(repeated.All(r => r.Visible) && grid.Rows[0].Visible && grid.Rows[2].Visible,
            "Search did not include the parent branch");
        query.Text = "zz-no-such-material";
        Check(grid.Rows.Cast<DataGridViewRow>().All(r => !r.Visible), "Unrelated rows in search");
        query.Clear();
        Check(repeated.All(r => r.Visible && r.Cells[0].Value is true), "Search lost selection");
        var material = new ComponentRow { Kind = ComponentKind.Part, SectionName = "Материалы", Name = "Заполнитель",
            Material = "Наполнитель", Amount = MaterialAmount.FromModel(812.3456, 0, 12345.4, 0), Quantity = 2 };
        Check(material.CountText(2, false) == "1,6247 кг" && material.CountText(2, true) == "0,024691 м³" &&
            MaterialAmount.FromModel(1, 2, 1, 2).Format(1, true) == "0,001 м³" &&
            MaterialAmount.FromModel(1, 2, 1, 2).Format(1, false) == "1000 кг" &&
            MaterialAmount.FromModel(1, 1, 2, 1).Format(1, true) == "0,000000002 м³" &&
            MaterialAmount.FromModel(null, 0, 1, 3).Format(3, true) == "3 м³" &&
            default(MaterialAmount).Format(1, false) == "н/д", "Mass and volume conversion");
        data.Add(material, branch);
        var insulation=material.ForBranch(2);
        insulation.Name="Утеплитель";
        data.Add(insulation,branch);
        var hose=new ComponentRow { Kind=ComponentKind.Body, SectionName="Материалы", Name="Рукав FLEXICHEM",
            Material="Резина", Quantity=3, Amount=new MaterialAmount(3.38,.00214,metres:1.5) };
        data.Add(hose,branch);
        page.Display(data);
        var mat = grid.Rows.Cast<DataGridViewRow>().Single(r => r.Tag is ComponentNode n && n.Item == material);
        Check(mat.Cells["local"].Value.Equals("0,8123 кг") && mat.Cells["qty"].Value.Equals("1,6247 кг"), "Mass in UI");
        DataGridViewRow Supply(ComponentRow item) => grid.Rows.Cast<DataGridViewRow>()
            .Single(r=>r.Tag is ComponentNode n && n.Item==item);
        Check(Supply(insulation).Cells["qty"].Value.Equals("0,024691 м³") &&
            Supply(hose).Cells["qty"].Value.Equals("4,5 м") &&
            Supply(hose).Cells["name"].ToolTipText.StartsWith(BlankIcons.Caption(BlankKind.Hose)),
            "Per-material overrides in the tree with mass selected");
        Descendants(page).OfType<ComboBox>().Single(c => c.AccessibleName == "Единицы раздела Материалы").SelectedIndex = 1;
        Check(mat.Cells["local"].Value.Equals("0,012345 м³") && mat.Cells["qty"].Value.Equals("0,024691 м³"),
            "Volume in UI");
        Check(Supply(insulation).Cells["qty"].Value.Equals("0,024691 м³") &&
            Supply(hose).Cells["qty"].Value.Equals("4,5 м"),"Fixed material units survive the volume toggle");
        data.Add(new ComponentRow { Kind = ComponentKind.Part, SectionName = "Материалы", Name = "Вставка",
            Material = "Наполнитель", Amount = new MaterialAmount(.25, .005) }, root);
        Check(data.MaterialTotal(material).Format(1, true) == "0,029691 м³", "Total across different local solids");
        data.Add(cylinder, root);
        var chamferOnly = new ComponentRow { Kind = ComponentKind.Part, Name = "Кольцо",
            Material = "Труба 60,3х3", TubeFeatures = (1, 0) };
        data.Add(chamferOnly, root);
        page.Display(data);
        var modes = Descendants(page).OfType<ComboBox>().Single(c => c.AccessibleName == "Вид таблицы");
        var assemblyGrid = (AssemblyGrid)grid;
        DataGridViewRow[] Occurrences(ComponentRow item) => grid.Rows.Cast<DataGridViewRow>()
            .Where(r => r.Tag is ComponentNode n && n.Item == item).ToArray();
        Check(grid.Columns["threads"].Visible && grid.Columns["chamfers"].Visible &&
            Occurrences(chamferOnly).Single().Cells["threads"].ReadOnly &&
            Occurrences(pipe).Single().Cells["chamfers"].ReadOnly, "Feature availability");
        var firstTube = Occurrences(cylinder).Single();
        form.Show();
        Application.DoEvents();
        grid.FirstDisplayedScrollingColumnIndex=grid.Columns["chamfers"].Index;
        var tubeHeader=assemblyGrid.GroupHeaderBounds("Трубные заготовки");
        Check(tubeHeader.Height==sheetHeader.Height && tubeHeader.Left==grid.GetCellDisplayRectangle(grid.Columns["chamfers"].Index,-1,true).Left &&
            tubeHeader.Right==grid.GetCellDisplayRectangle(grid.Columns["threads"].Index,-1,true).Right &&
            !tubeHeader.IntersectsWith(assemblyGrid.GroupHeaderBounds("Листовые заготовки")) &&
            grid.Columns["threads"].HeaderCell.ToolTipText.StartsWith("Трубные заготовки"),
            "Tube heading must cover exactly the two IGES options");
        ClickHeader(grid,"threads",group:true);
        Check(!grid.Columns["threads"].HeaderCell.ContextMenuStrip.Visible && firstTube.Cells["threads"].Value is false,
            "The tube caption must not activate a check or menu");
        ClickHeader(grid,"threads");
        Check(firstTube.Cells["threads"].Value is true && firstTube.Cells["chamfers"].Value is false,
            "The tube thread checkbox changed the wrong column");
        firstTube.Cells["select"].Value = true;
        grid.CurrentCell = firstTube.Cells["threads"];
        page.ChangeParameters(AssemblyPage.ParameterView.Off);
        Check(assemblyGrid.GroupHeaderHeight==0 && assemblyGrid.GroupHeaderBounds("Листовые заготовки").IsEmpty &&
            assemblyGrid.GroupHeaderBounds("Трубные заготовки").IsEmpty &&
            new[]{"angles","rightAngles","chamferLines","marking","frw","allowance","sheetChamfers","chamfers","threads","maximum"}.All(c=>!grid.Columns[c].Visible) &&
            grid.Columns["select"].Visible && grid.CurrentRow==firstTube && grid.CurrentCell.OwningColumn.Name=="name",
            "Collapse only the optional columns and keep the current component");
        modes.SelectedIndex=1;
        Check(!grid.Columns["threads"].Visible && Occurrences(cylinder).Single().Cells["threads"].Value is true,
            "Keep invisible flags in summary mode");
        modes.SelectedIndex=0;
        page.ChangeParameters(AssemblyPage.ParameterView.All);
        firstTube=Occurrences(cylinder).Single();
        Check(assemblyGrid.GroupHeaderHeight>0 && grid.Columns["threads"].Visible && firstTube.Cells["threads"].Value is true &&
            firstTube.Cells["select"].Value is true && grid.AutoSizeRowsMode==DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders,
            "Restoring columns lost the export options, selection or row height mode");
        grid.CurrentCell = firstTube.Cells["mark"];
        Check(assemblyGrid.CopyValue(false) == "Т.002" && assemblyGrid.CopyValue(true).Contains("\tТ.002\t") &&
            assemblyGrid.GetClipboardContent().GetText() == "Т.002" && grid.CurrentRow.ContextMenuStrip != null,
            "Single cell and row copy");
        grid.CurrentCell = Occurrences(branch.Item)[0].Cells["name"];
        Check(assemblyGrid.CopyValue(false) == "Узел 1", "Copied a decorative tree arrow");
        query.Text = "Скоба";
        grid.Columns["select"].HeaderCell.ContextMenuStrip.Items[4].PerformClick();
        modes.SelectedIndex = 1;
        Check(grid.Rows.Count == data.Rows.Count - 1 && !grid.Columns["local"].Visible &&
            grid.Rows.Cast<DataGridViewRow>().All(r => r.Tag is ComponentNode n && r.Cells["name"].Value.Equals(n.Item.Name)) &&
            Occurrences(leaf.Item).Single().Cells["qty"].Value.Equals("3") &&
            Occurrences(leaf.Item).Single().Cells[0].Value is true && Occurrences(cylinder).Single().Cells[0].Value is true &&
            !Occurrences(cylinder).Single().Visible && Occurrences(pipe).Single().Cells[0].Value is false,
            "Flat composition or filtered selection");
        query.Clear();
        query.Text="Кольцо";
        grid.FirstDisplayedScrollingColumnIndex=grid.Columns["chamfers"].Index;
        Check(assemblyGrid.GroupHeaderBounds("Листовые заготовки").IsEmpty && grid.Columns["chamfers"].Visible &&
            !grid.Columns["threads"].Visible && assemblyGrid.GroupHeaderBounds("Трубные заготовки").Width >=
                TextRenderer.MeasureText("Трубные заготовки",InterfaceStyle.Strong,Size.Empty,
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width,
            "A tube-only search must fit the tube caption above one remaining option");
        query.Clear();
        Check(grid.Columns["chamfers"].Width==grid.Columns["chamfers"].MinimumWidth,
            "Tube column stayed expanded after clearing search");
        form.Hide();
        modes.SelectedIndex = 0;
        Check(Occurrences(leaf.Item).Length == 2 && Occurrences(leaf.Item).All(r => r.Cells[0].Value is true) &&
            Occurrences(cylinder).Single().Cells["threads"].Value is true && grid.Columns["local"].Visible,
            "Options and occurrences after switching views");
        foreach (var (dx, dy) in new[] { (2, 0), (0, 7), (3, 4), (-5, 7) })
        {
            var (x, y) = KompasAssembly.BendBaseline(dx, dy);
            Check((x,y) == KompasAssembly.BendBaseline(-dx, -dy) && Math.Abs(x * dx + y * dy) < 1e-8 &&
                Math.Abs(x*x + y*y - 1) < 1e-8 && (dx != 0 || x == 1), "Arrow orientation");
        }
        Check(new ProductMaterial("Труба 89х3,5").AxialLength(89, 50, 89) == "50,0" &&
            new ProductMaterial("Труба 50х30х2").AxialLength(30, 50, 112.5) == "112,5" &&
            new ProductMaterial("Труба 50х30х2").AxialLength(45, 60, 76) == "", "Tube profile axes");
        static CuttingDxf Blank(double width, double height)
        {
            var part = new CuttingDxf();
            part.Line(0, 0, width, 0);
            part.Line(width, 0, width, height);
            part.Line(width, height, 0, height);
            part.Line(0, height, 0, 0);
            return part;
        }
        static string Measures(CuttingDxf flat) =>
            string.Join(" / ", new SheetDimensions(flat).Tracks.Select(t =>
                string.Join(" ", t.Spans.Select(span => span.Text))));
        foreach (float dpi in new[]{1f,2f})
        {
            foreach(bool vertical in new[]{false,true})
            {
                var tags=new List<RectangleF>();
                for(int axis=0;axis<3;axis++)
                {
                    float cross=axis*8*dpi;
                    System.Numerics.Vector2 PointOn(float along) =>
                        vertical ? new(cross,along) : new(along,cross);
                    var anchor=AssemblyPreview.SheetPicture.BendTag(PointOn(0),PointOn(360*dpi),
                        new SizeF(22*dpi,18*dpi),dpi,tags);
                    Check((vertical ? anchor.X : anchor.Y)==cross &&
                        tags.Take(axis).All(r=>!r.IntersectsWith(tags[axis])),
                        "Closely spaced printed bend IDs must remain readable on their own axes");
                }
            }
            var positions=new[]{-12*dpi,0,12*dpi};
            var widths=new[]{24*dpi,28*dpi,24*dpi};
            AssemblyPreview.SheetPicture.ArrangeLabels(positions,widths,100*dpi,dpi,true);
            Check(positions[1]-positions[0]>=44*dpi && positions[2]-positions[1]>=44*dpi &&
                Math.Abs(positions[1])<.01f,"A crowded bend chain needs a clear gap on both sides of its centre");
            positions=new[]{50*dpi,52*dpi};
            widths=new[]{36*dpi,38*dpi};
            AssemblyPreview.SheetPicture.ArrangeLabels(positions,widths,50*dpi,dpi,true);
            Check(positions[1]+widths[1]/2<=50*dpi && positions[0]-widths[0]/2>=-50*dpi &&
                positions[1]-positions[0]>=50*dpi,"Packed labels must remain inside the card");
        }
        var bracket = Blank(61.597344572, 25);
        bracket.Bend(33.298672286, 25, 33.298672286, 0);
        bracket.Bend(75, 0, 75, 8, arrow: true);
        bracket.Circle(38, 12, 3);
        bracket.Save(stem + ".dxf");
        var before = File.ReadAllBytes(stem + ".dxf");
        File.Delete(stem + ".dxf");
        Check(Measures(bracket) == "28,3 / 61,6 / 25,0", "Shortest offset to outside edge, ignoring hole and arrow");
        Check(new SheetDimensions(bracket.Geometry,new[]{0d,0,0,25}).Tracks.First().Spans.Single().Text == "33,3",
            "Manual datum on the opposite edge");
        bracket.Save(stem + ".dxf");
        Check(before.SequenceEqual(File.ReadAllBytes(stem + ".dxf")), "Dimensions changed production DXF");
        File.Delete(stem + ".dxf");
        var channel = Blank(100, 80);
        channel.Bend(85, 0, 85, 80);
        channel.Bend(15, 0, 15, 30);
        channel.Bend(15, 80, 15, 40);
        channel.Bend(40, 80, 40, 0);
        channel.Bend(0, 69.875, 100, 69.875);
        Check(Measures(channel) == "15,0 25,0 45,0 15,0 / 40,0 / 100,0 / 10,1 / 80,0",
            "Pitch, reversed and split axes, direct interior offsets and perpendicular families");
        var narrow = Blank(36.25, 500);
        narrow.Bend(11.25, 0, 11.25, 500);
        Check(Measures(narrow) == "11,3 / 36,3 / 500,0", "Preview rounding");
        var diagonal = Blank(100, 100);
        diagonal.Bend(0, 20, 80, 100);
        diagonal.Bend(100, 80, 20, 0);
        Check(Measures(diagonal) == "100,0 / 100,0 / 56,6 28,3 56,6", "Oblique pitch must be perpendicular");
        var stepped = new CuttingDxf();
        stepped.Line(0, 0, 100, 0);
        stepped.Line(100, 0, 100, 20);
        stepped.Line(100, 20, 60, 20);
        stepped.Line(60, 20, 60, 80);
        stepped.Line(60, 80, 0, 80);
        stepped.Line(0, 80, 0, 0);
        stepped.Bend(52, 20, 52, 80);
        Check(Measures(stepped) == "8,0 / 100,0 / 80,0", "Edge of the flange at the bend");
        var glyph = new[] { new CuttingDxf.Curve("SPLINE", CuttingDxf.Thin,
            new[] { 0d, 0, 20, 0, 20, 3.5, 0, 3.5, 0, 0 }, Enumerable.Repeat(1d, 5).ToArray(),
            new[] { 0d, 0, 1, 2, 3, 4, 4 }) };
        var unobstructed = Blank(70, 40);
        Check(new SheetLayout(unobstructed).Place(unobstructed, glyph)!.Contains("· 0°") &&
            unobstructed.Geometry.Last().Points[0] == 48.5 && unobstructed.Geometry.Last().Points[1] == 1.5,
            "Expected lower right corner");
        var folded = Blank(70, 40);
        folded.Bend(55, 0, 55, 40);
        Check(new SheetLayout(folded).Place(folded, glyph)!.Contains("90°") &&
            folded.Geometry.Last().Marking && new SheetLayout(folded).Dimensions == "70,0 × 40,0", "Turn near bend");
        var pierced = Blank(70, 40);
        pierced.Circle(63, 3, 1);
        new SheetLayout(pierced).Place(pierced, glyph);
        var origin = pierced.Geometry.Last().Points;
        Check(origin[1] >= 5.49 || origin[0] + 20 < 62, "Mark crosses a hole");
        var small = Blank(18, 6);
        Check(new SheetLayout(small).Place(small, glyph)!.Contains("2,5 мм"), "Minimum lettering size");
        var ring = new CuttingDxf();
        ring.Circle(0, 0, 43);
        ring.Circle(0, 0, 29);
        foreach (var (x, y) in new[] { (35.5, 0d), (-35.5, 0d), (0d, 35.5), (0d, -35.5) })
            ring.Circle(x, y, 2.46);
        var wide = new CuttingDxf.Curve("SPLINE", CuttingDxf.Thin,
            glyph[0].Points.Select((v,i) => i % 2 == 0 ? 1.5 * v : v).ToArray(), glyph[0].Weights, glyph[0].Knots);
        var label = new SheetLayout(ring).Place(ring, new[] { wide });
        Check(label != null && (label.Contains("45°") || label.Contains("135°")) &&
            !FlatArea.MarkIntersects(ring) && ring.Geometry.Count == 7, "Oblique ring marking overlaps a bore");
        var tiny = Blank(10, 6);
        Check(new SheetLayout(tiny).Place(tiny, glyph) == null && tiny.Geometry.Count == 4, "No space for marking");
        var output = new CuttingDxf();
        output.Bend(-5, 0, 5, 0, arrow: true);
        output.Spline(new[] { 1d, 2, 4, 5, 1, 2 }, new[] { 1d, 1, 1 }, new[] { 0d, 0, 0, 1, 1, 1 }, true);
        Reject(() => output.Save(stem + ".dxf"));
        output.Circle(0, 0, 10);
        output.Save(stem + ".dxf");
        Check(File.ReadAllLines(stem + ".dxf").Count(s => s == "BEND_ANGLES") == 3 && output.Closed,
            "Annotation must be separate from cutting edges");
        File.Delete(stem + ".dxf");
        File.WriteAllText(stem + ".frw", "existing");
        Check(ExportFiles.AvailableBase(folder, Part()) == stem + " (1)", "Existing fragment must protect the pair");
        File.Delete(stem + ".frw");
        Console.WriteLine("PASS: assembly grouping, embodiments, DXF, safe output and format selection.");
    }

    // Explicitly require the named active A3D, including its actual external references.
    private static void CheckAssemblyCad(string output, string expectedPath)
    {
        Control.CheckForIllegalCrossThreadCalls = true;
        var scratch = Directory.CreateDirectory(Path.Combine(output, "test-" + Guid.NewGuid().ToString("N")));
        using var app = KompasDrawing.ConnectApplication();
        using var assembly = app.RequireObject("ActiveDocument");
        Check(string.Equals(assembly.Get<string>("PathName"), expectedPath, StringComparison.OrdinalIgnoreCase),
            "Activate the requested assembly before starting the test.");
        using var docs = app.RequireObject("Documents");
        int count = docs.GetInt("Count"), messages = app.GetInt("HideMessage");
        bool changed = assembly.GetBool("Changed");
        using var engine = new KompasAssembly();
        var data = engine.Read(default);
        var inputs = data.Rows.Where(r => File.Exists(r.FileName)).Select(r => r.FileName).Distinct()
            .ToDictionary(path => path, File.GetLastWriteTimeUtc);
        var expected = data.Rows.Where(r => r.CanDxf || r.CanIges).ToArray();
        foreach (var r in data.Rows.Where(r => r.Spec.Sheet && !r.CanDxf))
            Console.WriteLine($"Skipped {r.Description} {r.Status} {r.FileName}");
        Check(expected.Any(r => r.CanDxf) && expected.Any(r => r.CanIges), "Need sheets and pipes to test both formats");
        Console.WriteLine($"{data.Product.Description} — {expected.Count(r => r.CanDxf)} DXF, {expected.Count(r => r.CanIges)} IGES");
        using var form = new MainForm(new PreferencesStore(Path.Combine(scratch.FullName, "settings.json")),
            new CatalogStore(Path.Combine(scratch.FullName, "catalog.json"))) { Opacity = 0, ShowInTaskbar = false };
        form.Show();
        Application.DoEvents();
        var tabs = Descendants(form).OfType<WorkspaceTabs>().Single();
        var page = tabs.TabPages.OfType<AssemblyPage>().Single();
        var grid = Descendants(page).OfType<DataGridView>().Single();
        grid.DataError += (_, e) => throw new InvalidOperationException($"Grid error {e.RowIndex}, {e.ColumnIndex}", e.Exception);
        void Wait()
        {
            var elapsed = Stopwatch.StartNew();
            while (page.Busy && elapsed.Elapsed.TotalSeconds < 300) { Application.DoEvents(); Thread.Sleep(10); }
            Application.DoEvents();
            Check(!page.Busy, "Timed out waiting for KOMPAS");
        }
        void Capture(string name, int width, int height)
        {
            form.ClientSize = new Size(form.Dp(width), form.Dp(height));
            Application.DoEvents();
            var root = form.Controls[0];
            var about = Descendants(form).OfType<Button>().Single(b => b.Name == "about");
            Check(tabs.GetTabRect(1).Right + tabs.Left < about.Left, "About covers assembly tab");
            using var image = new Bitmap(root.Width, root.Height);
            using (var g = Graphics.FromImage(image)) g.Clear(root.BackColor);
            foreach (Control control in root.Controls.Cast<Control>().Reverse().Where(c => c.Visible))
                control.DrawToBitmap(image, control.Bounds);
            image.Save(Path.Combine(output, name + ".png"));
        }
        tabs.SelectedTab = page;
        Application.DoEvents();
        Check(!page.Busy && grid.Rows.Count == 0, "Opening the tab must not read the active assembly");
        PageField<AssemblySourcePicker>(page,"sourcePicker").Active.PerformClick();
        Wait();
        var preview = Descendants(page).OfType<AssemblyPreview>().Single();
        void Preview(bool live)
        {
            Check(preview.AccessibleDescription == ((ComponentNode)grid.CurrentRow.Tag).Item.Description,
                "Preview points to a different component: " + preview.AccessibleDescription);
            var elapsed = Stopwatch.StartNew();
            while (!(live ? preview.Interactive : preview.Ready) && elapsed.Elapsed.TotalSeconds < 50)
            { Application.DoEvents(); Thread.Sleep(15); }
            if (!(live ? preview.Interactive : preview.Ready)) Capture("preview-failed", 1350, 800);
            Check(live ? preview.Interactive : preview.Ready, "Preview unavailable: " + preview.AccessibleDescription);
            Application.DoEvents();
        }
        void ExercisePage()
        {
            Preview(true);
            Capture("assembly-before", 1260, 760);
            void Drag(Control surface, int dx, int dy, bool pan = false)
            {
                int x = surface.Width / 2, y = surface.Height / 2;
                int down = surface != preview ? 0x201 : pan ? 0x207 : 0x204;
                var key = new IntPtr(surface != preview ? 1 : pan ? 16 : 2);
                int initial = surface.Left;
                IntPtr PointAt(int k) => new IntPtr(((y + dy * k / 5) << 16) | (x + initial - surface.Left + dx * k / 5 & 0xffff));
                PreviewInput(surface.Handle, down, key, PointAt(0));
                for (int i = 1; i <= 5; i++)
                {
                    PreviewInput(surface.Handle, 0x200, key, PointAt(i));
                    surface.Update();
                }
                PreviewInput(surface.Handle, down + 1, IntPtr.Zero, PointAt(5));
                Thread.Sleep(145);
                Application.DoEvents();
            }
            Capture("assembly-product", 1450, 825);
            Command("Расширить").PerformClick();
            Check(preview.Width > grid.Parent.Width * .92 && preview.Height > page.Height * .9 && !grid.Visible,
                "Preview did not expand");
            var spin = Stopwatch.StartNew();
            Drag(preview, 95, 25);
            Console.WriteLine("Five frames of rotation including 145ms settling: " + spin.ElapsedMilliseconds);
            Capture("product-rotated", 1450, 825);
            Command("К дереву").PerformClick();
            Check(grid.Visible, "Tree did not return");
            if (page.Measuring)
            {
                tabs.SelectedIndex = 0;
                var pause = Stopwatch.StartNew();
                while (page.Measuring && pause.Elapsed.TotalSeconds < 60) { Application.DoEvents(); Thread.Sleep(10); }
                Check(tabs.SelectedIndex == 0 && assembly.GetBool("Active") && app.GetInt("HideMessage") == messages,
                    "Drawing tab received a temporary projection");
                tabs.SelectedTab = page;
                Application.DoEvents();
                Preview(true);
            }
            Check(grid.Rows.Count >= data.Rows.Count && grid.Enabled, "No assembly in UI. " +
                string.Join(" ", Descendants(page).OfType<Label>().Select(l => l.Text)));
            Check(page.ExportFolder == ExportFiles.ProductFolder(Path.GetDirectoryName(expectedPath)!, data.Product), "Default folder");
            Button Command(string name) => Descendants(page).OfType<Button>().Single(b => b.Text == name);
            Check(Command("Экспорт").Enabled,"Initial export");
            PageField<ProductionOptions>(page,"production").Levels = new[]{0,0,0};
            var rows = grid.Rows.Cast<DataGridViewRow>().Where(r => r.Tag is ComponentNode).ToList();
            Check(rows.Select(r => (ComponentNode)r.Tag).All(n => !n.Item.Purchased || n.Children.Count == 0),
                "Purchased components must not expose subcomponents");
            Check(rows.All(r => !((ComponentNode)r.Tag).Item.Purchased ||
                string.IsNullOrEmpty(Convert.ToString(r.Cells["material"].Value))), "Library material");
            var query = Descendants(page).OfType<TextBox>().Single(t => t.AccessibleName == "Поиск по дереву");
            var unit = rows.FirstOrDefault(r => ((ComponentNode)r.Tag).Item.Kind == ComponentKind.Assembly);
            if (unit != null)
            {
                grid.CurrentCell = unit.Cells["name"];
                Preview(true);
                Capture("assembly-branch", 1420, 810);
            }
            var wall = rows.FirstOrDefault(r => r.Tag is ComponentNode n && n.Item.CanDxf && n.Item.Embodiment != 0)
                ?? rows.First(r => ((ComponentNode)r.Tag).Item.CanDxf);
            grid.CurrentCell = wall.Cells["name"];
            Preview(true);
            var grip = Descendants(page).Single(c => c.AccessibleName == "Ширина предпросмотра");
            int widthBefore = preview.Width;
            Drag(grip, 58, 0);
            Check(preview.Width == widthBefore + 58, $"Preview divider moved {preview.Width - widthBefore} instead of 58");
            Capture("wall-before", 1600, 885);
            Drag(preview, 80, 33);
            var mouse = preview.PointToScreen(new Point(preview.Width / 2, preview.Height / 2));
            PreviewInput(preview.Handle, 0x20a, new IntPtr(240 << 16), new IntPtr((mouse.Y << 16) | (mouse.X & 0xffff)));
            Drag(preview, 30, 16, true);
            Capture("wall-after", 1600, 885);
            Command(preview.Flat ? "Вписать лист" : "Вписать модель").PerformClick();
            Capture("wall-fit", 1600, 885);
            PreviewInput(grip.Handle, 0x203, new IntPtr(1), new IntPtr(0));
            PreviewInput(grip.Handle, 0x202, IntPtr.Zero, IntPtr.Zero);
            var measuringTime = Stopwatch.StartNew();
            while (page.Measuring && measuringTime.Elapsed.TotalSeconds < 240) { Application.DoEvents(); Thread.Sleep(10); }
            Check(!page.Measuring, "Dimensions worker timed out");
            foreach (var row in rows.Where(r => ((ComponentNode)r.Tag).Item.CanDxf || ((ComponentNode)r.Tag).Item.CanIges))
            {
                string value = Convert.ToString(row.Cells["size"].Value)!;
                Console.WriteLine("Size " + row.Cells["mark"].Value + " " + value + " " + row.Cells["size"].ToolTipText);
                Check(System.Text.RegularExpressions.Regex.IsMatch(value, @"^\d+,\d( × \d+,\d)?$"),
                    "Missing or incorrectly rounded size " + row.Cells["mark"].Value);
            }
            Capture("assembly-dimensions", 1720, 915);
            Check(grid.Columns["result"].Displayed, "Result column not on screen at 1720 px");
            var units = Descendants(page).OfType<ComboBox>().Single(c => c.AccessibleName == "Единицы раздела Материалы");
            var mat = rows.FirstOrDefault(r => ((ComponentNode)r.Tag).Item.Section == SpecificationSection.Materials);
            if (mat != null)
            {
                query.Text = "Материалы";
                Preview(true);
                Capture("assembly-mass", 1420, 810);
                units.SelectedIndex = 1;
                Capture("assembly-volume", 1420, 810);
                units.SelectedIndex = 0;
                query.Clear();
            }
            string[] flags = { "angles", "rightAngles", "marking", "frw" };
            bool Supports(DataGridViewRow row, string column)
            {
                var item = ((ComponentNode)row.Tag).Item;
                var option = column switch
                {
                    "angles" => ExportOptions.BendAngles,
                    "rightAngles" => ExportOptions.RightAngles,
                    "marking" => ExportOptions.Mark,
                    "frw" => ExportOptions.DebugFragment,
                    _ => throw new ArgumentOutOfRangeException(nameof(column))
                };
                return item.AvailableOptions.HasFlag(option);
            }
            Check(rows.All(r => flags.All(f => r.Cells[f].ReadOnly == !Supports(r, f) && r.Cells[f].Value is false)),
                "Unexpected annotation availability or defaults");
            void Mark(string name) => ClickAssemblyCommand(page,"markMenu",name);
            page.ChangeParameters(AssemblyPage.ParameterView.All);
            Mark("Выбрать все");
            Check(rows.All(r => (r.Cells[0].Value is true) == !r.Cells[0].ReadOnly), "Select all");
            ClickHeader(grid, "select");
            Check(rows.All(r => r.Cells[0].Value is false), "Clear all from selection header");
            foreach (string f in flags)
            {
                if (!rows.Any(r => Supports(r, f)))
                {
                    Check(!grid.Columns[f].Visible, "Column without eligible components: " + f);
                    continue;
                }
                ClickHeader(grid, f);
                Check(rows.All(r => (r.Cells[f].Value is true) == Supports(r, f)),
                    "Select all in " + f);
                if (f == "rightAngles")
                    Check(rows.All(r => (r.Cells["angles"].Value is true) == Supports(r, "angles")),
                        "Selecting 90 degrees must enable bend labels");
                ClickHeader(grid, f);
                Check(rows.All(r => r.Cells[f].Value is false), "Clear all in " + f);
                if (f == "rightAngles")
                {
                    Check(rows.All(r => (r.Cells["angles"].Value is true) == Supports(r, "angles")),
                        "Clearing 90 degrees must keep other bend labels");
                    ClickHeader(grid, "angles");
                }
            }
            page.ChangeParameters(AssemblyPage.ParameterView.Off);
            PageField<OptionCheck>(page,"detailed").Checked = true;
            var originalRows = grid.Rows.Cast<DataGridViewRow>().ToArray();
            var focused = grid.CurrentRow;
            wall.Cells["marking"].Value = true;
            foreach (var key in new[] { "name", "mark", "material", "drawing", "result" })
            {
                foreach (var direction in new[] { SortOrder.Ascending, SortOrder.Descending, SortOrder.None })
                {
                    ClickHeader(grid, key);
                    Check(grid.Columns[key].HeaderCell.SortGlyphDirection == direction &&
                        grid.CurrentRow == focused && wall.Cells["marking"].Value is true, "Sort lost position or options " + key);
                    if (direction == SortOrder.None)
                    {
                        Check(grid.Rows.Cast<DataGridViewRow>().SequenceEqual(originalRows), "Original order not restored");
                        continue;
                    }
                    var sorted = grid.Rows.Cast<DataGridViewRow>().Where(r => r.Tag is ComponentNode).ToList();
                    var active = new System.Collections.Generic.List<ComponentNode>();
                    foreach (var r in sorted)
                    {
                        var n = (ComponentNode)r.Tag;
                        if (active.Count > n.Depth) active.RemoveRange(n.Depth, active.Count - n.Depth);
                        Check(active.Count == n.Depth && active.LastOrDefault() == n.Parent, "Detached component " + key);
                        active.Add(n);
                    }
                    foreach (var group in sorted.GroupBy(r =>
                        (((ComponentNode)r.Tag).Parent, ((ComponentNode)r.Tag).Item.Section)))
                    {
                        var values = group.Select(r => key == "name" ? ((ComponentNode)r.Tag).Item.Name :
                            Convert.ToString(r.Cells[key].Value) ?? "").ToList();
                        var ordered = values.OrderBy(s => s,
                            StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("ru-RU"), true));
                        Check(values.SequenceEqual(direction == SortOrder.Ascending ? ordered : ordered.Reverse()),
                            "Wrong order for " + key);
                    }
                    if (key == "name" && direction == SortOrder.Ascending)
                    {
                        Check(focused.Displayed, "Current component scrolled out of sight after sort");
                        Capture("assembly-sort", 1720, 915);
                    }
                }
            }
            wall.Cells["marking"].Value = false;
            grid.HorizontalScrollingOffset = 0;
            var treeButton=PageField<CommandButton>(page,"treeButton");
            treeButton.PerformClick();
            Check(rows.All(r => r.Visible == (((ComponentNode)r.Tag).Depth <= 1)), "Collapse nested branches");
            var pipe = rows.FirstOrDefault(r => ((ComponentNode)r.Tag).Item.NoDrawing && ((ComponentNode)r.Tag).Item.CanIges);
            if (pipe != null && pipe.Cells["mark"].Value is string mark && mark.Length > 0)
            {
                query.Text = mark;
                Check(pipe.Visible && pipe.Cells["drawing"].Value.Equals("БЧ"), "Profile not found in collapsed tree");
                Preview(true);
                ClickHeader(grid, "name");
                Check(grid.CurrentRow == pipe && pipe.Visible, "Sorting changed the matching occurrence");
                ClickHeader(grid, "name");
                ClickHeader(grid, "name");
                Capture("assembly-search", 1320, 735);
                Mark("Найденные");
                Check(pipe.Cells["select"].Value is true &&
                    rows.Where(r => r.Cells["select"].Value is true).All(r => r.Cells["mark"].Value.Equals(mark)),
                    "Selection of search matches changed hidden items");
                Mark("Снять все");
                query.Clear();
                Check(rows.All(r => r.Visible == (((ComponentNode)r.Tag).Depth <= 1)), "Search lost collapse state");
            }
            treeButton.PerformClick();
            Check(rows.All(r => r.Visible), "Restore nested branches");
            Mark("Все листы");
            Check(rows.All(r => (r.Cells[0].Value is true) == ((ComponentNode)r.Tag).Item.CanDxf), "Sheet selection");
            Mark("Снять все");
            var one = rows.First(r => ((ComponentNode)r.Tag).Item.CanIges);
            one.Cells[0].Value = true;
            var sheet = rows.FirstOrDefault(r => Supports(r, "angles"))
                ?? rows.First(r => ((ComponentNode)r.Tag).Item.CanDxf);
            grid.CurrentCell = sheet.Cells["name"];
            Preview(true);
            Capture("assembly-sheet", 1050, 780);
            sheet.Cells[0].Value = true;
            SetExportDirectory(page,Path.Combine(scratch.FullName, "selected"));
            RunExport(page,2);
            Wait();
            Console.WriteLine("Selection: " + string.Join(" ", Descendants(page).OfType<Label>().Select(l => l.Text)));
            var single = Directory.GetFiles(page.ExportFolder);
            Check(single.Length == 2 && Path.GetFileName(single.Single(f => f.EndsWith(".igs"))) == ExportFiles.Stem(((ComponentNode)one.Tag).Item) + ".igs",
                "Selective export duplicated or omitted a pipe");
            string unmarked = single.Single(f => f.EndsWith(".dxf"));
            Check(!File.ReadAllText(unmarked).Contains("BEND_ANGLES") && !File.ReadAllText(unmarked).Contains("MARKING"),
                "Annotations present by default");
            var second = rows.FirstOrDefault(r => ((ComponentNode)r.Tag).Item.CanDxf &&
                ((ComponentNode)r.Tag).Item != ((ComponentNode)sheet.Tag).Item);
            if (second != null)
            {
                Mark("Снять все");
                sheet.Cells["select"].Value = true;
                if (Supports(sheet, "angles")) sheet.Cells["angles"].Value = true;
                sheet.Cells["frw"].Value = true;
                second.Cells["select"].Value = true;
                second.Cells["marking"].Value = true;
                Capture("assembly-mixed", 1720, 915);
                Capture("assembly-medium", 1440, 810);
                SetExportDirectory(page,Path.Combine(scratch.FullName, "mixed"));
                RunExport(page,2);
                Wait();
                string FirstFile(DataGridViewRow r) =>
                    Path.Combine(page.ExportFolder, ExportFiles.Stem(((ComponentNode)r.Tag).Item));
                Check(!File.ReadAllText(FirstFile(sheet) + ".dxf").Contains("MARKING") &&
                    File.Exists(FirstFile(sheet) + ".frw") && !File.Exists(FirstFile(second) + ".frw") &&
                    !File.ReadAllText(FirstFile(second) + ".dxf").Contains("BEND_ANGLES") &&
                    File.ReadAllText(FirstFile(second) + ".dxf").Contains("MARKING"),
                    "Mixed export options leaked between components");
                Mark("Снять все");
            }
            page.ChangeParameters(AssemblyPage.ParameterView.All);
            foreach (string f in flags)
                if (rows.Any(r => !r.Cells[f].ReadOnly && r.Cells[f].Value is false)) ClickHeader(grid, f);
            page.ChangeParameters(AssemblyPage.ParameterView.Off);
            PageField<OptionCheck>(page,"detailed").Checked = false;
            Check(rows.All(r => flags.All(f => (r.Cells[f].Value is true) == Supports(r, f))),
                "Mixed state column toggle");
            PageField<ProductionOptions>(page, "production").Formats = CadSheetFormats(data);
            Mark("Снять все");
            SetExportDirectory(page,scratch.FullName);
            RunExport(page);
            Wait();
            grid.CurrentCell = grid.Rows[0].Cells["name"];
            Preview(true);
            Capture("assembly", 1810, 910);
            var purchased = rows.LastOrDefault(r => ((ComponentNode)r.Tag).Item.Section == SpecificationSection.Other);
            if (purchased != null)
            {
                grid.CurrentCell = purchased.Cells["name"];
                Preview(false);
                grid.FirstDisplayedScrollingRowIndex = Math.Max(0, purchased.Index - 5);
                Capture("assembly-library", 1250, 740);
                grid.FirstDisplayedScrollingRowIndex = 0;
            }
            Capture("assembly-narrow", 460, 480);
            Capture("assembly-wide", 1720, 915);
            var problem = rows.FirstOrDefault(r => ((ComponentNode)r.Tag).Item.Warning.Length > 0 &&
                !r.Cells[0].ReadOnly);
            if (problem != null)
            {
                var item = ((ComponentNode)problem.Tag).Item;
                var level = ProductionItem.ModelNotice(item,item.Warning).Level;
                var link = PageField<LinkLabel>(page,level==IssueLevel.Warning ? "warningLink" :
                    level==IssueLevel.Error ? "errorLink" : "recommendationLink");
                Check(link.Visible && link.Enabled, "No issue filter");
                ActivateCounter(link);
                var issues = PageField<Dictionary<ComponentRow,ReviewIssue[]>>(page,"partIssues");
                Check(problem.Visible && grid.Rows.Cast<DataGridViewRow>().Where(r=>r.Visible)
                    .All(r=>r.Tag is ComponentNode n && issues[n.Item].Any(i=>i.Level==level)),
                    "The counter must show only positions matching the chosen category");
                grid.CurrentCell = problem.Cells["result"];
                Preview(true);
                Capture("warning", 1720, 915);
                ActivateCounter(link);
            }
            var sampleSheet = SampleSheet(data);
            // The form reads the active assembly independently of the reference snapshot.
            var smallSheet = rows.First(r => ((ComponentNode)r.Tag).Item.Key == sampleSheet.Key);
            grid.CurrentCell = smallSheet.Cells["name"];
            Command("Развёртка").PerformClick();
            Preview(true);
            Check(preview.Flat && ((ComponentNode)smallSheet.Tag).Item.PreviewProblem == "", "No flat view");
            Capture("unfold", 1720, 915);
            Command("Расширить").PerformClick();
            Capture("unfold-large", 1320, 780);
            Command("К надписи").PerformClick();
            Capture("unfold-text", 1320, 780);
            Command("К дереву").PerformClick();
            var savedFiles = PageField<Dictionary<ComponentRow,ExportResult>>(page,"results");
            bool Exported(DataGridViewRow r) => savedFiles.TryGetValue(((ComponentNode)r.Tag).Item,out var saved) &&
                saved.Files.Count>0 && r.Cells["select"].ToolTipText.Contains(saved.Files[0]);
            Check(Exported(smallSheet), "Missing successful sheet export before changing the marking");
            smallSheet.Cells["marking"].Value = false;
            Preview(true);
            Check(!Command("К надписи").Visible, "Disabled label still in preview");
            smallSheet.Cells["marking"].Value = true;
            Check(!Exported(smallSheet), "A changed marking left a stale export result");
            Command("Модель").PerformClick();
            Preview(true);
            foreach (var row in rows.Where(r => !r.Cells[0].ReadOnly))
                Console.WriteLine(row.Cells["mark"].Value + " " + row.Cells["select"].ToolTipText.Trim());
            var modes = Descendants(page).OfType<ComboBox>().Single(c => c.AccessibleName == "Вид таблицы");
            smallSheet.Cells[0].Value = true;
            modes.SelectedIndex = 1;
            var flatRows = grid.Rows.Cast<DataGridViewRow>().ToArray();
            Check(flatRows.Length == data.Rows.Count - 1 && flatRows.All(r => r.Visible && r.Tag is ComponentNode),
                "Summary lost components or contains section rows");
            Check(((ComponentNode)grid.CurrentRow.Tag).Item.Key == sampleSheet.Key &&
                grid.CurrentRow.Cells["select"].Value is true && !Exported(grid.CurrentRow),
                "Summary lost the selected component or revived a stale result");
            Check(flatRows.Count(Exported) == expected.Length - 1,
                "Summary must retain the export results of all unchanged components");
            ClickHeader(grid, "name");
            var flatNames = grid.Rows.Cast<DataGridViewRow>().Select(r => (string)r.Cells["name"].Value).ToArray();
            Check(flatNames.SequenceEqual(flatNames.OrderBy(s => s, StringComparer.Create(
                System.Globalization.CultureInfo.GetCultureInfo("ru-RU"), true))), "Summary sorting is not global");
            grid.FirstDisplayedScrollingRowIndex = 0;
            Capture("summary-sort", 1720, 915);
            ClickHeader(grid, "name");
            ClickHeader(grid, "name");
            Check(grid.Rows.Cast<DataGridViewRow>().SequenceEqual(flatRows), "Default summary order lost");
            grid.CurrentCell = flatRows[0].Cells["name"];
            Preview(true);
            grid.FirstDisplayedScrollingRowIndex = 0;
            Capture("summary", 1720, 915);
            query.Text = "Труба";
            Preview(true);
            Capture("summary-search", 1440, 830);
            query.Clear();
            modes.SelectedIndex = 0;
            Check(grid.Rows.Cast<DataGridViewRow>().Any(r => r.Tag is int) &&
                grid.Rows.Cast<DataGridViewRow>().Any(r => r.Cells["select"].Value is true), "Return to specification");
            Preview(true);
            var destination = new DirectoryInfo(ExportFiles.ProductFolder(scratch.FullName, data.Product));
            var projected = engine.PreviewSheet(data, sampleSheet, ExportOptions.Sheet & sampleSheet.AvailableOptions);
            string beforeExport = Path.Combine(scratch.FullName, "preview.dxf");
            projected.Preview!.Save(beforeExport);
            string exported = Path.Combine(destination.FullName, ExportFiles.Stem(sampleSheet) + ".dxf");
            Check(File.ReadAllBytes(beforeExport).SequenceEqual(File.ReadAllBytes(exported)),
                "Sheet preview and exported geometry differ");
            Check(destination.GetFiles("*.igs").Length == expected.Count(r => r.CanIges) &&
                destination.GetFiles("*.dxf").Length == expected.Count(r => r.CanDxf) &&
                destination.GetFiles("*.frw").Length == expected.Count(r => r.CanDxf), "Unexpected export counts");
            foreach (var file in destination.GetFiles("*.igs")) ExportFiles.CheckIges(file.FullName);
            InspectExport(page,dialog=>Check(Descendants(dialog).OfType<CommandButton>().Single(b=>
                b.AccessibleName=="Отчёт о выгрузке").Enabled,"Progress or report did not finish"));
            CheckImportedDxf(app, docs, assembly, destination, scratch);
            Check(assembly.GetBool("Active") && assembly.GetBool("Changed") == changed && app.GetInt("HideMessage") == messages,
                "Source or message mode changed");
            Check(docs.GetInt("Count") == count, "Hidden documents left open");
            Check(inputs.All(pair => File.GetLastWriteTimeUtc(pair.Key) == pair.Value), "Source changed on disk");
            Console.WriteLine("PASS: assembly UI, selective export, all files, DXF roundtrip and sources. " + destination.FullName);
        }
        try { ExercisePage(); }
        finally
        {
            // An assertion while the hidden projection is active must still
            // let the worker close its temporary documents and restore KOMPAS.
            if (page.Measuring || page.Busy)
            {
                page.CancelAndClose();
                while (page.Measuring || page.Busy) { Application.DoEvents(); Thread.Sleep(10); }
            }
        }
    }

    // A line style number belongs to one document. Recover the width and
    // dash sequence from that same imported CDW, including custom K5LTnnn.
    private static Dictionary<int, int> ImportedStyles(ComDispatch export, string cdw)
    {
        string path = Path.ChangeExtension(cdw, ".dxf");
        Check(Convert.ToInt32(export.Call("Convert", cdw, path, 1, false)) == 1, "Cannot verify imported styles");
        var records = File.ReadAllLines(path);
        var patterns = new Dictionary<string, double[]>();
        var result = new Dictionary<int, int>();
        for (int i = 0; i + 1 < records.Length;)
        {
            if (records[i].Trim() != "0") { i += 2; continue; }
            string kind = records[i + 1].Trim(), name = "", style = "", weight = "";
            var strokes = new List<double>();
            i += 2;
            while (i + 1 < records.Length && records[i].Trim() != "0")
            {
                string value = records[i + 1].Trim();
                switch (records[i].Trim())
                {
                    case "2": name = value; break;
                    case "6": style = value; break;
                    case "370": weight = value; break;
                    case "49" when kind == "LTYPE": strokes.Add(double.Parse(value, CultureInfo.InvariantCulture)); break;
                }
                i += 2;
            }
            if (kind == "LTYPE") patterns[name] = strokes.ToArray();
            if (kind is not ("LINE" or "CIRCLE" or "ARC" or "SPLINE") || !style.StartsWith("K5LT")) continue;
            int id = style switch
            {
                "K5LT_BASIC" => 1, "K5LT_THIN" => 2, "K5LT_CHAIN_LINE_WITH_2_POINTS" => 8,
                _ => int.TryParse(style.Substring(4), out int number) ? number : 0
            };
            if (id == 0 || !patterns.TryGetValue(style, out var pattern)) continue;
            int role = pattern.Length == 0 ? weight == "70" ? 1 : weight == "35" ? 2 : 0 :
                weight == "35" && pattern.SequenceEqual(new double[] { 4, -2, 1, -2, 1, -2 }) ? 8 : 0;
            if (result.TryGetValue(id, out int other) && other != role) role = 0;
            result[id] = role;
        }
        return result;
    }

    private static void CheckImportedDxf(ComDispatch app, ComDispatch docs, ComDispatch assembly,
        DirectoryInfo destination, DirectoryInfo scratch, bool requireBendLabels = true)
    {
        string converterPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            @"ASCON\KOMPAS-3D v23\Libs\ImpExp\dwgdxfImp.rtw");
        using var converter = app.RequireObject("Converter", converterPath);
        int messages = app.GetInt("HideMessage");
        var lib = app.GetTypeLibrary();
        try
        {
            app.Set("HideMessage", 2);
            using var export = app.RequireObject("Converter", converterPath.Replace("Imp.rtw", "Exp.rtw"));
            foreach (var file in destination.GetFiles("*.dxf", SearchOption.AllDirectories)
                .Concat(destination.GetFiles("*.frw", SearchOption.AllDirectories)))
            {
                string source = file.FullName, target = Path.Combine(scratch.FullName, Guid.NewGuid().ToString("N") + ".cdw");
                string[] records = File.ReadAllLines(Path.ChangeExtension(source, ".dxf"));
                int bends = records.Count(s => s == "BEND") - 1; // one layer definition
                int labels = Math.Max(0, records.Count(s => s == "BEND_ANGLES") - 1);
                int marks = Math.Max(0, records.Count(s => s == "MARKING") - 1);
                int centers = Math.Max(0, records.Count(s => s == "HOLE_CENTERS") - 1);
                int chamfers = Math.Max(0, records.Count(s => s == CuttingDxf.ChamferLayer) - 1);
                int engraving = Math.Max(0, records.Count(s => s == CuttingDxf.EngravingLayer) - 1);
                bool native = file.Extension == ".frw";
                Check(!records.Contains("TEXT") && !records.Contains("MTEXT") &&
                    (bends == 0 ? labels == 0 : !requireBendLabels || labels > 8 * bends), "Missing bend arrows or text splines");
                if (native) target = source;
                else Check(Convert.ToInt32(converter.Call("Convert", source, target, 0, false)) == 1 && File.Exists(target),
                    "KOMPAS cannot import " + file.Name);
                var styles = native ? null : ImportedStyles(export, target);
                using var doc = (ComDispatch)docs.Call("Open", target, false, true)!;
                try
                {
                    using var model = doc.QueryInterface(ComDispatch.FindInterface(lib, "IKompasDocument2D"));
                    using var manager = model.RequireObject("ViewsAndLayersManager");
                    using var views = manager.RequireObject("Views");
                    using var view = views.RequireObject("View", 0);
                    using var geometry = view.QueryInterface(ComDispatch.FindInterface(lib, "IDrawingContainer"));
                    Check(view.Get<double>("Scale") == 1, "DXF scale");
                    int found = 0, thinCount = 0;
                    using var texts = geometry.RequireObject("DrawingTexts");
                    Check(texts.GetInt("Count") == 0, "Text still present in " + file.Name);
                    foreach (var entry in new[] { ("LineSegments", "LINE"), ("Circles", "CIRCLE"), ("Arcs", "ARC"), ("Nurbses", "SPLINE") })
                    {
                        using var curves = geometry.RequireObject(entry.Item1);
                        int size = curves.GetInt("Count");
                        Check(size == records.Count(s => s == entry.Item2), "Changed " + entry.Item2 + " count in " + file.Name);
                        for (int i = 0; i < size; i++)
                        {
                            using var curve = curves.RequireObject("Item", i);
                            int style = curve.GetInt("Style");
                            int role = native ? style : styles!.TryGetValue(style, out int mapped) ? mapped : 0;
                            Check(role == 1 || role == 2 || role == 8 && entry.Item2 == "LINE",
                                "Invalid width or pattern for style " + style + " in " + file.Name);
                            if (role == 8) found++;
                            if (role == 2) thinCount++;
                        }
                    }
                    Check(found == bends && thinCount == labels + marks + centers + chamfers + engraving, "Changed bend lines or thin geometry in " + file.Name);
                }
                finally
                {
                    if (doc.GetBool("Active")) assembly.Set("Active", true);
                    doc.Call("Close", 0);
                }
            }
        }
        finally
        {
            app.Set("HideMessage", messages);
            Marshal.ReleaseComObject(lib);
        }
    }
}

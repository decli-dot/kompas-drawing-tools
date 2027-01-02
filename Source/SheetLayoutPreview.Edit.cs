using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class SheetLayoutPreview
{
    private SheetEdits edits;
    private readonly OptionCheck manual=new("Ручная правка") { Dock=DockStyle.None };
    private readonly CommandButton undo=new("Отменить");
    private readonly CommandButton redo=new("Повторить");
    private readonly CommandButton reset=new("Вернуть автораскрой");
    private readonly CommandButton clockwise=new("−90°") { AccessibleName="Повернуть по часовой стрелке" };
    private readonly CommandButton counter=new("+90°") { AccessibleName="Повернуть против часовой стрелки" };
    private readonly NumericUpDown degrees=new()
    {
        AccessibleName="Шаг поворота, градусы",Minimum=.1m,Maximum=359.9m,DecimalPlaces=1,
        Value=90,Increment=1,TextAlign=HorizontalAlignment.Right
    };
    private readonly Label mode=Caption("",Small,Muted);

    private readonly OptionCheck allow=new("Разрешить в вырезах") { Dock=DockStyle.None };
    private readonly ContextMenuStrip destinations=new WorkshopMenu();
    private readonly CommandButton transfer=new("На другой лист…");
    private readonly CommandButton saveCurrent=new("Текущий лист в DXF")
        { AccessibleName="Выгрузить текущий лист из предпросмотра в DXF" };
    private readonly CommandButton save=new("Все листы в DXF",style:CommandStyle.Accent)
        { AccessibleName="Выгрузить все листы из предпросмотра в DXF" };
    internal int? RequestedSheet { get; private set; }
    private int sourceSheet=-1;
    private int[] sourceParts=Array.Empty<int>();
    private bool Transferring => sourceSheet>=0;

    private void RequestDxf(bool current)
    {
        if (Transferring || viewer.Moving || recalculating!=null || sheets.SelectedIndex<0 ||
            (decimal)ActivePlan.Gap!=gap.Value) return;
        RequestedSheet = current ? sheets.SelectedIndex + 1 : null;
        DialogResult=DialogResult.OK;
    }

    private void AddEditor(TableLayoutPanel body)
    {
        var strip=new Panel { Dock=DockStyle.Fill,Margin=Padding.Empty,BackColor=Subtle };
        body.Controls.Add(strip,0,1);
        body.SetColumnSpan(strip,2);
        var tips=new ToolTip();
        Disposed+=(_,_)=>{ tips.Dispose(); destinations.Dispose(); };
        tips.SetToolTip(manual,"Левая кнопка — перенос. Ctrl + стрелки — 1 мм, Ctrl + Shift + стрелки — 0,1 мм. При отключении ручной правки изменения сохраняются.");
        tips.SetToolTip(previous,previous.AccessibleName);
        tips.SetToolTip(next,next.AccessibleName);
        tips.SetToolTip(clockwise,"Повернуть по часовой стрелке (Shift + R)");
        tips.SetToolTip(counter,"Повернуть против часовой стрелки (R)");
        tips.SetToolTip(undo,"Отменить последнее действие (Ctrl + Z)");
        tips.SetToolTip(redo,"Повторить действие (Ctrl + Y)");
        tips.SetToolTip(reset,"Восстановить автоматическое расположение на всех листах. Это действие можно отменить.");
        tips.SetToolTip(save,"Выгрузить все листы из этого окна в папку выгрузки с учётом правок.");
        tips.SetToolTip(saveCurrent,"Выгрузить только показанный лист с учётом правок. Номер листа в имени файла сохранится.");
        saveCurrent.Click+=(_,_)=>RequestDxf(true);
        save.Click+=(_,_)=>RequestDxf(false);
        tips.SetToolTip(openProject,"Открыть раскрой для текущей сборки (Ctrl + O)");
        tips.SetToolTip(saveProject,"Сохранить раскрой с историей правок. Ctrl + S — сохранить, Ctrl + Shift + S — сохранить как.");
        openProject.Click+=(_,_)=>RequestFile();
        saveProject.Click+=(_,_)=>SaveProject(true);
        allow.Checked=edits.AllowCutouts;
        allow.CheckedChanged+=(_,_)=>{
            if (switchingPlan) return;
            edits.AllowCutouts=allow.Checked; Describe(); Checkpoint();
        };
        tips.SetToolTip(allow,"Разрешить новые вложения при ручной правке. На автоматический расчёт не влияет.");
        transfer.AccessibleDescription="Ctrl + M — перенос на совместимый лист. PgUp и PgDn — лист, стрелки — 10 мм, " +
            "Shift — 100 мм, Ctrl — 1 мм, Ctrl + Shift — 0,1 мм. Home — центр. Enter — разместить, Esc — отменить.";
        tips.SetToolTip(transfer,transfer.AccessibleDescription);
        var step=Caption("Шаг, °",Body);
        var help=Caption("ЛКМ — перенос     ·     ПКМ — поворот     ·     Ctrl + щелчок — выбор",Small,Muted);
        mode.Dock=step.Dock=help.Dock=DockStyle.None;
        mode.AccessibleName="Состояние раскроя";
        var angleField=new InputField(degrees,degrees.AccessibleName) { Dock=DockStyle.None };
        var tools=new Control[]{step,angleField,clockwise,counter,undo,redo,reset,allow,transfer};
        strip.Controls.AddRange(tools);
        strip.Controls.AddRange(new Control[]{manual,mode,openProject,saveProject,saveCurrent,save,help});
        void Arrange()
        {
            int D(int value)=>LayoutPixels(value);
            manual.SetBounds(D(16),D(8),D(150),D(34));
            allow.SetBounds(manual.Right,D(8),D(195),D(34));
            transfer.SetBounds(allow.Right,D(8),D(176),D(34));
            int start=manual.Checked ? transfer.Right+D(16) : manual.Right;
            // Keep both DXF scopes explicit even when the file tools need their own row.
            int dxf=save.GetPreferredSize(Size.Empty).Width;
            int one=saveCurrent.GetPreferredSize(Size.Empty).Width;
            int space=strip.Width-start-D(16+24+4)-one-dxf;
            bool ownRow=space<D(80);
            bool compact=space<D(178+198+180);
            int h=manual.Checked ? 94 : 50;
            int fileTop=ownRow ? D(h) : D(8);
            int fileHeight=Math.Max(D(34),save.Font.Height+D(4));
            int right=strip.Width-D(16);
            void FileButton(Control button,int width)
            {
                right-=width;
                button.SetBounds(right,fileTop,width,fileHeight);
                right-=D(6);
            }
            FileButton(save,dxf);
            FileButton(saveCurrent,one);
            FileButton(saveProject,D(compact ? 40 : 178));
            FileButton(openProject,D(compact ? 40 : 198));
            int statusStart=ownRow ? D(16) : start;
            bool below=right-statusStart-D(4)<D(180);
            int bottom=Math.Max(D(h),fileTop+fileHeight+D(8));
            int statusHeight=Math.Max(D(23),mode.Font.Height);
            body.RowStyles[1].Height=bottom+(below ? statusHeight : 0);
            if (below) mode.SetBounds(D(16),bottom-D(6),Math.Max(0,strip.Width-D(32)),statusHeight);
            else mode.SetBounds(statusStart,fileTop,right-statusStart-D(4),fileHeight);
            foreach (var c in tools) c.Visible=manual.Checked;
            int x=D(16),y=D(51);
            void Place(Control control,int w,int space=6)
            {
                control.SetBounds(x,y,D(w),D(34));
                x+=D(w+space);
            }
            Place(step,48,0);
            Place(angleField,88);
            Place(clockwise,76);
            Place(counter,76,18);
            Place(undo,95);
            Place(redo,105);
            Place(reset,176,16);
            help.Visible=manual.Checked && strip.Width-x>D(395);
            help.SetBounds(x,y,Math.Max(0,strip.Width-x-D(8)),D(34));
        }
        strip.SizeChanged+=(_,_)=>Arrange();
        Load+=(_,_)=>Arrange();
        manual.CheckedChanged+=(_,_)=>{
            viewer.CancelMove();
            viewer.Editable=manual.Checked;
            int current=parts.SelectedIndex;
            updating=true;
            try { parts.SelectionMode=manual.Checked ? SelectionMode.MultiExtended : SelectionMode.One; }
            finally { updating=false; }
            SelectParts(current<0 ? Array.Empty<int>() : new[]{current});
            Arrange();
            if (!switchingPlan) Describe();
        };
        degrees.ValueChanged+=(_,_)=>{
            string angle=ProductMaterial.Mm((double)degrees.Value)+"°";
            clockwise.Text="−"+angle;counter.Text="+"+angle;
        };
        clockwise.Click+=(_,_)=>Rotate(-1);
        counter.Click+=(_,_)=>Rotate(1);
        undo.Click+=(_,_)=>History(false);
        redo.Click+=(_,_)=>History(true);
        reset.Click+=(_,_)=>{
            edits.Reset(sheets.SelectedIndex);
            LoadSheet(edits.Selection.Sheet,Array.Empty<int>(),true);
            Checkpoint();
        };
        transfer.Click+=(_,_)=>ChooseDestination();
        viewer.MovePart+=Change;
        Arrange();
    }

    private int[] Destinations() => Enumerable.Range(0,edits.Count)
        .Where(i=>edits.Compatible(Transferring ? sourceSheet : sheets.SelectedIndex,i)).ToArray();

    private void UpdateEditor()
    {
        int nested=Board.Parts.Count(p=>p.Host!=null);
        caption.Text=$"Детали · {Board.Parts.Count}" + (nested>0 ? $"    В вырезах · {nested}" : "");
        bool dirty=edits.Unsaved;
        bool copied=recoveryFolder!=null && edits.AutosavedAt.HasValue;
        mode.Text=Transferring ? "Укажите место на листе" : autosaveFailed ? (dirty ? "Сбой автосохранения" : "Старая копия осталась") :
            copied && edits.SavedSeparately ? $"Отдельная копия {edits.AutosavedAt:HH:mm}" :
            copied ? $"Автокопия {edits.AutosavedAt:HH:mm:ss}" :
            dirty ? "Правки не сохранены" :
            edits.IsSaved ? "Раскрой сохранён" : "Автоматический раскрой";
        Text=(dirty ? "* " : "")+windowTitle+(edits.FileName==null ? "" : "  ·  "+System.IO.Path.GetFileName(edits.FileName))+
            (autosaveFailed ? (dirty ? "  ·  Сбой автосохранения" : "  ·  Старая копия осталась") : "");
        mode.ForeColor=autosaveFailed ? Error : Transferring || edits.IsSaved || copied ? Accent : dirty ? Warning : Muted;
        openProject.Enabled=saveProject.Enabled=!Transferring;
        manual.ForeColor=edits.Changed ? Accent : Ink;
        manual.Enabled=allow.Enabled=parts.Enabled=sheets.Enabled=degrees.Enabled=!Transferring;
        CommandButton.UpdateArrows(previous,next,sheets.SelectedIndex,edits.Count,!Transferring);
        clockwise.Enabled=counter.Enabled=!Transferring && parts.SelectedIndices.Count==1;
        undo.Enabled=!Transferring && edits.CanUndo;
        redo.Enabled=!Transferring && edits.CanRedo;
        reset.Enabled=!Transferring && edits.Changed;
        var targets=Destinations();
        transfer.Text=Transferring ? "Отменить перенос" : targets.Length==1 ? "На лист № "+(targets[0]+1) :
            targets.Length==0 ? "Нет подходящих листов" : "На другой лист…";
        transfer.Enabled=Transferring || targets.Length>0 && parts.SelectedIndex>=0;
        UpdateGapControls();
    }

    private void ChooseDestination(bool keyboard=false)
    {
        if (Transferring) { CancelTransfer();return; }
        var targets=Destinations();
        if (targets.Length==0) return;
        if (keyboard || targets.Length==1) { BeginTransfer(targets[0]);return; }
        for (int i=destinations.Items.Count-1;i>=0;i--) destinations.Items[i].Dispose();
        foreach (int n in targets)
            destinations.Items.Add($"Лист № {n+1}   ·   {edits.Group(n).Format} мм",null,(_,_)=>BeginTransfer(n));
        destinations.Show(transfer,0,transfer.Height);
        if (destinations.Items.Count>0) destinations.Items[0].Select();
    }

    private void BeginTransfer(int target)
    {
        if (!edits.Compatible(sheets.SelectedIndex,target) || parts.SelectedIndex<0) return;
        sourceSheet=sheets.SelectedIndex;
        sourceParts=Selection;
        ShowDestination(target);
    }

    private void ShowDestination(int target)
    {
        var board=edits.Current(sourceSheet);
        var pieces=SheetEdits.Expand(board,sourceParts).Select(i=>board.Parts[i]).ToArray();
        LoadSheet(target,Array.Empty<int>(),true);
        viewer.BeginTransfer(pieces);
        viewer.Focus();
    }

    private void TransferKey(Keys keys)
    {
        if (keys==Keys.Escape) { viewer.CancelMove(); return; }
        if (keys is Keys.PageUp or Keys.PageDown)
        {
            var targets=Destinations();
            if (targets.Length<2) return;
            int index=Array.IndexOf(targets,sheets.SelectedIndex);
            ShowDestination(targets[(index+targets.Length+(keys==Keys.PageUp ? -1 : 1))%targets.Length]);
            return;
        }
        viewer.TransferKey(keys);
    }

    private void CancelTransfer()
    {
        int source=sourceSheet;
        sourceSheet=-1;
        LoadSheet(source,sourceParts,true);
        viewer.Focus();
    }

    private bool Change(double x,double y,double angle,bool commit)
    {
        int sheet=sheets.SelectedIndex,from=Transferring ? sourceSheet : sheet;
        var selection=Transferring ? sourceParts : Selection;
        if (!manual.Checked || selection.Length==0) return false;
        string problem;
        if (commit)
        {
            if (from==sheet && x==0 && y==0 && angle==0) { Describe();return true; }
            if (edits.Move(from,sheet,selection,x,y,angle,out problem))
            {
                sourceSheet=-1;
                var (page,indices)=edits.Selection;
                LoadSheet(page,indices,false);
                Checkpoint();
                return true;
            }
        }
        else if (edits.Candidate(from,sheet,selection,x,y,angle,out problem) is { } trial)
        {
            var p=trial.Parts[from==sheet ? selection[0] : Board.Parts.Count];
            details.ForeColor=Accent;
            string action=Transferring ? "Enter или щелчок — разместить" : "Отпустите для размещения";
            SetLiveText(details,$"X {ProductMaterial.Dimension(p.X+StockPlan.Edge)}   Y {ProductMaterial.Dimension(p.Y+StockPlan.Edge)} мм   ·   "+
                (angle==0 ? "" : $"Поворот {ProductMaterial.Dimension(p.Shape.Angle)}°    ·    ")+action);
            return true;
        }
        details.ForeColor=Error;
        SetLiveText(details,problem,true);
        return false;
    }

    private void Rotate(int direction)
    {
        if (parts.SelectedIndices.Count==1) Change(0,0,direction*(double)degrees.Value,true);
    }

    private void History(bool forward)
    {
        if (forward ? !edits.CanRedo : !edits.CanUndo) return;
        int count=edits.Count;
        var (sheet,indices)=edits.Step(forward);
        LoadSheet(sheet,indices,sheet!=sheets.SelectedIndex || count!=edits.Count);
        Checkpoint();
    }

    private bool EditKey(Keys keys)
    {
        if (!manual.Checked || viewer.Moving || degrees.ContainsFocus || sheets.DroppedDown) return false;
        if (keys==(Keys.Control|Keys.Z)) { History(false);return true; }
        if (keys==(Keys.Control|Keys.Y)) { History(true);return true; }
        if (parts.SelectedIndex<0) return false;
        if (keys==(Keys.Control|Keys.M) && transfer.Enabled) { ChooseDestination(keyboard:true);return true; }
        if (keys==Keys.R || keys==(Keys.Shift|Keys.R)) { Rotate(keys==Keys.R ? 1 : -1);return true; }
        if ((keys&Keys.Control)==0) return false;
        double step=(keys&Keys.Shift)==0 ? 1 : .1;
        switch (keys&Keys.KeyCode)
        {
            case Keys.Left: Change(-step,0,0,true);break;
            case Keys.Right: Change(step,0,0,true);break;
            case Keys.Up: Change(0,step,0,true);break;
            case Keys.Down: Change(0,-step,0,true);break;
            default: return false;
        }
        return true;
    }
}

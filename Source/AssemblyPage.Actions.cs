using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPage
{
    private AnchoredPopup? actions;
    private CommandButton? closingAction;

    private void ShowCommands(CommandButton source)
    {
        if (closingAction==source) { closingAction=null;return; }
        if (Busy || FindForm() is not Form owner) return;
        if (actions!=null)
        {
            bool same=actions.AnchorButton==source;
            actions.Close();
            if (same) return;
        }
        table.EndEdit();
        var data=composition;
        if ((data==null) != (source==otherActions)) return;
        string title=data==null ? otherActions.AccessibleName : source==open ? (data.StandalonePart ? "Деталь" : "Сборка") :
            source==inspect ? "Проверка" : source==productionMenu ? "Раскрой листов" : "Выбор заготовок";
        var icon=data==null ? Symbol.List : source==open ? Symbol.Assembly : source==inspect ? Symbol.Search :
            source==productionMenu ? Symbol.Cut : Symbol.SelectAll;
        var popup=new AnchoredPopup(source,title,icon,source==inspect ? Positive : Blue,source==markMenu)
            { CenterOnAnchor=source==otherActions };
        actions=popup;
        source.CurrentTab=true;
        popup.FormClosed+=(_,_)=>{
            actions=null;
            source.CurrentTab=false;
        };
        popup.Deactivate+=(_,_)=>{
            if (popup.IsDisposed || popup.Disposing) return;
            closingAction=MouseButtons==MouseButtons.Left &&
                source.ClientRectangle.Contains(source.PointToClient(MousePosition)) ? source : null;
            popup.Close();
        };

        CommandButton Command(string text,Symbol icon,Action action,CommandStyle style=CommandStyle.Standard,
            string? full=null,bool enabled=true)
        {
            var button=new CommandButton(text,style:style) {
                AccessibleName=full??text,Icon=icon,IconColor=Blue,Enabled=enabled,
                TextAlign=style==CommandStyle.Quiet ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleCenter,
                Margin=new Padding(0,2,0,2)
            };
            button.Click+=(_,_)=>{
                popup.Dismiss();
                if (!Busy && data==composition) action();
            };
            return button;
        }

        CommandButton Link(string text,Symbol icon,Action action)
        {
            var button=Command(text,icon,action,CommandStyle.Quiet);
            popup.Add(button);
            return button;
        }

        void OfferDxf() => Link("DXF из открытой детали…",Symbol.Download,ExportPart);
        void OfferNetworkCheck() => Link("Проверить сетевые ссылки…",Symbol.Link,CheckNetworkLinks);

        void CheckNetworkLinks()
        {
            using var dialog=new NetworkLinksDialog(composition);
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.RequestedModel is not { } path || Busy || closeAfter) return;
            if (composition == null) ReadFileFromDisk(path);
            else if (string.Equals(path, composition.Complete.Product.FileName, StringComparison.OrdinalIgnoreCase))
                ReadSavedVersion();
        }

        Control first;
        int width=384;
        if (data==null)
        {
            popup.Hint("«Прочитать с диска» — в отдельном КОМПАСе");
            first=Link("Прочитать с диска…",Symbol.Clock,ChooseSavedDocument);
            OfferDxf();
            OfferNetworkCheck();
        }
        else if (source==open)
        {
            popup.Hint((FromDisk ? "С диска · " : "КОМПАС · ")+data.Product.Description);
            popup.Tabs("Документ","Связи","Версии");
            if (FromDisk)
            {
                first=Command("Заново прочитать с диска",Symbol.Refresh,ReadSavedVersion,CommandStyle.Accent);
                popup.Add(first,40);
                Link("Открыть документ…",Symbol.Folder,ChooseDocument);
                Link("Вернуться к открытому документу",Symbol.Back,()=>{ if (LeaveSavedVersion()) RefreshComposition(); });
                Link("Закрыть сохранённую версию",Symbol.Exclude,()=>LeaveSavedVersion());
            }
            else
            {
                first=Command("Обновить состав",Symbol.Refresh,RefreshComposition,CommandStyle.Accent);
                popup.Add(first,40);
                Link("Открыть документ…",Symbol.Folder,ChooseDocument);
                if (!data.StandalonePart || data.Product.CanDxf) OfferDxf();
                if (!data.StandalonePart || data.Product.FileTime!=default)
                    Link("Прочитать сохранённую версию…",Symbol.Clock,ReadSavedVersion);
                if (data.Complete is { SourceDetails.Length: >0 } blocked)
                {
                    popup.Section(blocked.IgnoringAssemblyChanges ? "Изменения игнорируются" : "Источник изменился");
                    if (blocked.CanIgnoreAssemblyChanges)
                        Link(blocked.IgnoringAssemblyChanges ? "Игнорировать изменения" : "Игнорировать изменения…",
                            Symbol.Warning,()=>ChooseAssemblySource(blocked));
                    if (!blocked.IgnoringAssemblyChanges)
                        Link("Почему остановлена выгрузка…",Symbol.Info,()=>ShowBlockedSource(this,blocked));
                }
            }
            popup.NextPage();
            OfferNetworkCheck();
            if (!data.StandalonePart)
            {
                if (!FromDisk) Link("Восстановить связи…",Symbol.Restart,FindLinks);
                Link("Сверить спецификации A3D и CDW…",Symbol.ReportTable,CompareSpecifications);
                Link("Замены по спецификации…",Symbol.List,ChooseAlternatives);
                if (data.Omitted.Length>0) Link("Вернуть полный состав",Symbol.Assembly,()=>ApplyVariant(data.Complete));
            }
            popup.NextPage();
            popup.Add(Command("Сохранить версию",Symbol.Bookmark,()=>VersionAction(true)),40);
            Link("Сравнить с последней версией…",Symbol.Layers,()=>VersionAction(false));
            Link("Сравнить с файлом версии…",Symbol.Folder,ChooseVersion);
        }
        else if (source==inspect)
        {
            popup.Hint(data.StandalonePart ? data.Product.Description : "Всё изделие · независимо от отметок");
            first=Command("Проверить изделие",Symbol.Search,()=>Review(),CommandStyle.Accent);
            popup.Add(first,40);
            if (partIssues.Count>0 || FilteringIssues)
            {
                var counts=new ReviewCounts(partIssues.Values.SelectMany(list=>list));
                popup.Section("Позиции с замечаниями · "+partIssues.Count);
                popup.Hint(counts.Summary);
                var filter=new OptionCheck("Только с замечаниями") { Checked=onlyIssues.Checked };
                filter.CheckedChanged+=(_,_)=>{
                    popup.Dismiss();
                    if (!Busy && data==composition) onlyIssues.Checked=filter.Checked;
                };
                popup.Add(filter,32);
                var back=Command("Назад   Shift+F8",Symbol.Previous,()=>MoveToIssue(true),
                    full:"Предыдущая позиция с замечаниями",enabled:partIssues.Count>0);
                var next=Command("Далее   F8",Symbol.Next,()=>MoveToIssue(false),
                    full:"Следующая позиция с замечаниями",enabled:partIssues.Count>0);
                popup.Across(back,next);
                popup.KeyPreview=true;
                popup.KeyDown+=(_,e)=>{
                    if (e.KeyData!=Keys.F8 && e.KeyData!=(Keys.Shift|Keys.F8)) return;
                    e.SuppressKeyPress=true;
                    (e.Shift ? back : next).PerformClick();
                };
            }
            else if (verified.Count>0) popup.Hint("По проверенным позициям замечаний нет");
            Link("Отчёт о проверке · PDF",Symbol.Report,()=>ShowReportsWindow(ReportKind.Inspection));
            popup.Section("Диагностика");
            OfferNetworkCheck();
            if (!FromDisk)
                foreach (var node in data.UniqueComponents.Append(data.Root).Where(data.AllowsRebuild))
                    Link("Перестроить сборку "+node.Item.ExportMarking+"…",Symbol.Refresh,()=>OfferRebuild(data,node));
            Link("Проверить и сообщить об ошибке…",Symbol.Bug,()=>Review(offerReport:true));
        }
        else if (source==productionMenu)
        {
            var positions=data.Positions.Where(row=>selected.Count==0 || selected.Contains(row)).ToArray();
            string scope=selected.Count>0 ? $"выбрано {selected.Count}" : data.StandalonePart ? "деталь" : "вся сборка";
            int ready=positions.Count(row=>row.CanDxf);
            bool preview=positions.Any(LayoutPosition);
            string sheetCount=ready>0 ? ExportScope.Positions(ready)+" для DXF" :
                preview ? "проверьте развёртки" : "нет листовых заготовок";
            popup.Hint(char.ToUpper(scope[0])+scope.Substring(1)+"   ·   "+sheetCount);
            var show=Command("Предпросмотр",Symbol.Preview,PreviewLayout,CommandStyle.Accent,
                "Предпросмотр раскроя · "+scope,preview);
            var write=Command("Выгрузить DXF",Symbol.Download,
                ()=>Review(new ProductionOptions { SheetDxf=true,Subset=selected.Count>0 }),
                full:"Раскрой листов · DXF · "+scope,enabled:ready>0);
            popup.Across(show,write);
            if (selected.Count>0 && filtering)
            {
                int hidden=selected.Except(FoundItems()).Count();
                if (hidden!=0) popup.Hint($"В выбор включены скрытые позиции · {hidden}");
            }
            popup.Section("Параметры раскроя");
            var formats=production.Formats;
            string format=formats.Length==0 ? "Формат по модели" :
                formats.Length==1 && formats[0].Key=="" ? formats[0].Size+" мм" : $"Задано форматов · {formats.Length}";
            popup.Hint($"{format}   ·   зазор {ProductMaterial.Mm(production.SheetGap)} мм");
            Link("Габариты листа…",Symbol.Ruler,ConfigureFormats);
            Link("Подготовка заготовок…",Symbol.Sliders,ConfigureBlanks);
            Link("Выбрать заготовку…",Symbol.Details,ChooseStock);
            if (table.CurrentRow?.Tag is ComponentNode cut && cut.Item.CanDxf)
                Link("Контуры реза…",Symbol.Cut,()=>ReviewCut(cut.Item));
            popup.Section("Продолжить работу");
            if (lastLayout is { } last)
            {
                string lastScope=last.Subset ? "по выбору" : data.StandalonePart ? "деталь" : "вся сборка";
                string info=lastScope+" · листов "+last.Sheets+(last.Edits?.Changed==true ? " · ручная правка" : "");
                popup.Add(Command("Последний раскрой",Symbol.Clock,()=>ShowLayout(last),full:"Последний раскрой · "+info),38);
                popup.Hint(info);
            }
            var openFile=Command("Открыть раскрой…",Symbol.Folder,()=>{
                if (SheetLayoutPreview.ChooseFile(this,data.Product,ExportFolder,lastLayout?.Edits?.FileName) is string path)
                    OpenLayout(path);
            },CommandStyle.Quiet);
            popup.Add(openFile);
            if (RecoveryFolder(data.Product) is string recovery && Directory.Exists(recovery))
                Link("Восстановить раскрой…",Symbol.Restart,()=>RestoreLayout(recovery,false));
            first=preview ? show : openFile;
        }
        else
        {
            width=336;
            first=BuildMarkChoices(popup,data);
        }
        popup.Build(width,first);
        popup.Show(owner);
    }

    internal static bool LayoutPosition(ComponentRow item) =>
        item.CanDxf || item.IsItem && item.Spec.Sheet;

    private Control BuildMarkChoices(AnchoredPopup popup,AssemblyComposition data)
    {
        var all=data.Rows.Where(row=>Eligible(row,"select")).ToArray();
        var found=filtering ? FoundItems().Where(row=>Eligible(row,"select")).ToArray() : null;
        var heading=popup.Hint("");
        var groups=new List<(OptionCheck Choice,ComponentRow[] Items)>();
        void RefreshMarks()
        {
            int hidden=found==null ? 0 : selected.Except(found).Count();
            SetLiveText(heading,all.Length==0 ? "Нет доступных заготовок" :
                selected.Count==0 ? $"Без отметок — экспорт всех заготовок ({all.Length})" :
                $"Отмечено {selected.Count} из {all.Length}"+(hidden>0 ? $" · скрыто {hidden}" : ""));
            foreach (var (choice,items) in groups)
            {
                int count=items.Count(selected.Contains);
                choice.CheckState=count==0 ? CheckState.Unchecked :
                    count==items.Length ? CheckState.Checked : CheckState.Indeterminate;
                choice.Text=$"{choice.AccessibleName}  ·  {count} из {items.Length}";
            }
        }
        void Group(string label,Symbol icon,Color color,ComponentRow[] items)
        {
            if (items.Length==0) return;
            var choice=new OptionCheck(label,rowChoice:true) { RowIcon=icon,RowIconColor=color,AutoCheck=false };
            choice.Click+=(_,_)=>{
                if (Busy || composition!=data) return;
                if (choice.CheckState==CheckState.Checked) selected.ExceptWith(items);
                else selected.UnionWith(items);
                SyncChecks("select");
                RefreshMarks();
            };
            groups.Add((choice,items));
            popup.Add(choice,38);
        }
        if (found!=null)
        {
            if (found.Length>0) Group("Найденные",Symbol.Search,Positive,found);
            else popup.Hint("Среди найденных нет заготовок");
            popup.Section("Во всём изделии");
        }
        Group("Все листы",Symbol.Sheets,Blue,all.Where(row=>row.CanDxf).ToArray());
        Group("Все трубы",Symbol.Pipe,Tube,all.Where(row=>row.CanIges).ToArray());
        var check=new CommandButton("Выбрать все") { Icon=Symbol.SelectAll,IconColor=Blue,Enabled=all.Length>0 };
        var clear=new CommandButton("Снять все") { Icon=Symbol.ClearSelection,IconColor=Blue,Enabled=all.Length>0 };
        void SetAll(bool mark)
        {
            if (Busy || composition!=data) return;
            SetColumn("select",mark);
            RefreshMarks();
        }
        check.Click+=(_,_)=>SetAll(true);
        clear.Click+=(_,_)=>SetAll(false);
        popup.Across(check,clear);
        RefreshMarks();
        return groups.Count>0 ? groups[0].Choice : check;
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPage
{
    private static bool SheetOption(ComponentRow r) => r.CanDxf || r.NeedsPreparation && r.BaseDxf;
    private bool InGroup(ComponentRow r) => parameterView == ParameterView.Sheets ? SheetOption(r) :
        parameterView != ParameterView.Tubes || r.CanIges;

    private static ParameterView InitialGroupFor(AssemblyComposition data) =>
        data.Rows.Any(SheetOption) ? ParameterView.Sheets :
        data.Rows.Any(r => r.CanIges) ? ParameterView.Tubes : ParameterView.All;

    private ParameterView InitialGroup()
    {
        if (table.CurrentRow?.Tag is ComponentNode node)
        {
            if (node.Item.CanIges) return ParameterView.Tubes;
            if (SheetOption(node.Item)) return ParameterView.Sheets;
        }
        return InitialGroupFor(composition!);
    }

    internal void ChangeParameters(ParameterView mode)
    {
        if (Busy || composition == null || mode == parameterView) return;
        table.EndEdit();
        var current = table.CurrentRow?.Tag as ComponentNode;
        if (!EditingParameters) returnPosition = current;
        parameterView = mode;
        if (!EditingParameters)
        {
            current = returnPosition ?? current;
            returnPosition = null;
        }
        UpdateTree();
        // Keep the exact occurrence if the tree still contains it. Switching
        // to the summary can replace it with another occurrence of this item.
        if (current != null)
        {
            var target = Occurrences(current.Item).Where(r => r.Visible)
                .OrderByDescending(r => r.Tag == current).FirstOrDefault();
            if (target != null) table.GoToPosition(target);
        }
        table.HorizontalScrollingOffset = 0;
        table.Focus();
        ViewChanged?.Invoke();
    }

    private static string ShortMaterial(ComponentRow item)
    {
        if (item.FullMaterial.Length == 0) return "";
        var spec = item.Spec;
        if (spec.Stock.Length == 0 || !spec.Sheet && !spec.BarStock) return item.FullMaterial;
        return spec.Grade.Length == 0 || spec.Stock == spec.Grade ? spec.Stock : spec.Stock + "\n" + spec.Grade;
    }

    private string PositionSummary(ComponentRow item)
    {
        var parts = new List<string>();
        if (item.RolledShell) parts.Add(item.RollDiameter is double diameter
            ? $"Обечайка · внутр. Ø{ProductMaterial.Mm(diameter)} мм" : "Обечайка");
        if (item.FullMaterial.Length != 0) parts.Add(ShortMaterial(item).Replace("\n"," · "));
        if (item.Dimensions.Length != 0 && item.Dimensions != "н/д") parts.Add(item.Dimensions + " мм");
        if (parts.Count == 0) parts.Add(item.TypeName);
        string summary = string.Join("  ·  ",parts);
        if (!item.CanDxf && !item.CanIges) return summary;
        var flags = OptionFlags.Keys.Where(key => key!="rightAngles" && Eligible(item,key) && Checked(item,key))
            .Select(key => key=="angles" ? Checked(item,"rightAngles") ? "Все углы" : "Углы кроме 90°" : table.Columns[key].HeaderText);
        return summary + "\n" + string.Join("  ·  ", new[] { item.CanDxf ? "DXF" : "IGES" }.Concat(flags));
    }

    private static string? SheetCause(string message)
    {
        if (message.StartsWith("Коническая поверхность.",StringComparison.Ordinal)) return "Коническая грань";
        if (message.StartsWith("В листовых операциях разные толщины",StringComparison.Ordinal))
            return "Разная толщина листа";
        if (!message.StartsWith("Материал ",StringComparison.Ordinal) || !message.Contains("мм, модель ")) return null;
        // The conflict can come from a later occurrence in the same row.
        // Both values must come from that finding, not from the first solid.
        var sizes=Regex.Match(message,@"^Материал ([0-9]+(?:[,.][0-9]+)?) мм, модель ([0-9]+(?:[,.][0-9]+)?) мм");
        return sizes.Success && sizes.Groups[1].Value!=sizes.Groups[2].Value
            ? $"Лист {sizes.Groups[1].Value} · модель {sizes.Groups[2].Value} мм" : "Разная толщина";
    }

    internal static string SummaryOf(ComponentRow item, string message)
    {
        if (message.Length == 0) return "";
        int n = 1 + message.Count(c => c == '\n');
        if (item.MissingLink) return "Нет файла" + (n == 1 ? "" : $"  +{n-1}");
        if (n > 1)
        {
            string word = n%100 is >=11 and <=14 ? "замечаний" : (n%10) switch
                { 1 => "замечание", 2 or 3 or 4 => "замечания", _ => "замечаний" };
            return n + " " + word;
        }
        if (message.StartsWith("Гиб ", StringComparison.Ordinal))
        {
            int end = message.IndexOf('·');
            if (end > 0) return message.Substring(0,end).TrimEnd() +
                (message.Contains("диаметр вальцовки") ? " · вальцовка" :
                message.Contains("внутренний угол") ? " · угол < 90°" :
                message.Contains("радиус") ? " · радиус" : message.Contains("кромк") ? " · до края" : " · расстояние");
        }
        if (message.StartsWith("Обечайка · ")) return message.Contains("толщина") ? "Толщина листа" : "Диаметр вальцовки";
        if (message.StartsWith("Пластина БЧ · ")) return "Размеры БЧ и DXF";
        if (message==StockChecks.ObliqueCut) return "Косой рез · нужен чертёж";
        if (message.StartsWith("Труба БЧ · ")) return "Длина трубы БЧ";
        if (message.StartsWith("Труба · в детали ")) return "Сечение трубы";
        if (message.StartsWith(StockPlan.FormatNotice,StringComparison.Ordinal)) return StockPlan.FormatNotice;
        if (message == StockChecks.SourceNotice) return "Заготовка по M3D";
        if (message.StartsWith("Подставлен единственный формат",StringComparison.Ordinal)) return "Автоподбор листа";
        if (message.StartsWith("Не задан однозначный формат",StringComparison.Ordinal)) return "Задайте формат листа";
        if (message.StartsWith("Зеркальное ",StringComparison.Ordinal) || message.StartsWith("Зеркальные ",StringComparison.Ordinal))
            return "Зеркальная деталь";
        if (message.StartsWith("Совпадает геометрия",StringComparison.Ordinal)) return "Одинаковая геометрия";
        if (SheetCause(message) is string reason) return reason;
        return message.Length <= 36 ? message : message.Substring(0, 34).TrimEnd() + "…";
    }

    private static string? ErrorStatus(ComponentRow item,ReviewIssue[] issues,Font font,int width)
    {
        bool Fits(string text) => TextRenderer.MeasureText(text,font,Size.Empty,
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width <= width;
        string Short(string prefix,string text) => prefix + (Fits(prefix+text) ? text :
            WorkshopGrid.ShortenCell(text,s=>Fits(prefix+s)));
        if (issues[0].Level!=IssueLevel.Error) return null;
        string caption=issues.Length>1 ? $"Ошибка  +{issues.Length-1}" : "Ошибка";
        if (SheetCause(issues[0].Text) is string sheet)
        {
            // A shortened dimension can be mistaken for another thickness.
            if (sheet.StartsWith("Лист ",StringComparison.Ordinal) && !Fits(sheet))
            {
                sheet=sheet.Replace("модель ","тело ").Replace(" мм","");
                if (!Fits(sheet)) sheet="Разная толщина";
            }
            return caption+"\n"+sheet;
        }
        if (item.ModelHint is not { } hint || issues[0].Text!=item.Problem) return null;
        if (hint.Source.Length==0)
        {
            if (ComponentRow.ErrorMeaning(item.ModelErrorCode) is { } cause && cause!=hint.Reason && Fits(caption+" · "+cause))
                caption+=" · "+cause;
            return caption+"\n"+Short("",hint.Reason);
        }

        // A bare designation after "Ошибка" looks like an error number.
        // Keep the operation next to the status and label the source separately.
        string label=hint.Part ? "Деталь " : "Сборка ";
        string source=hint.Source;
        if (!Fits(label+source))
            source=WorkshopGrid.ShortenCell(source,s=>Fits(label+s),suffixOnly:true);
        return Short(caption+" · ",hint.Reason)+"\n"+label+source;
    }

    // Display values only. Sorting, searching, copying and exports continue
    // to use the original cells and component properties.
    private void FormatPosition(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0 ||
            table.Rows[e.RowIndex].Tag is not ComponentNode node) return;
        var item = node.Item;
        if (detailed.Checked)
        {
            if (table.Columns[e.ColumnIndex].Name == "result" && partIssues.ContainsKey(item))
                e.Value = table.Rows[e.RowIndex].Cells[e.ColumnIndex].ToolTipText;
            return;
        }
        switch (table.Columns[e.ColumnIndex].Name)
        {
            case "name":
                string code = (item.Marking + (item.NoDrawing ? " БЧ" : "")).Trim();
                if (item.RolledShell) code = code.Length == 0 ? "Обечайка" : code + " · Обечайка";
                if (code.Length != 0) e.Value = e.Value + "\n" + code;
                break;
            case "material":
                e.Value = ShortMaterial(item);
                if (!table.Columns["size"].Visible && item.Dimensions.Length > 0)
                    e.Value = (e.Value + "\n" + item.Dimensions).Trim();
                break;
            case "result":
                if (e.Value is string { Length: > 0 } text)
                {
                    if (partIssues.TryGetValue(item,out var issues))
                    {
                        int width=table.Columns[e.ColumnIndex].Width-e.CellStyle.Padding.Horizontal-table.HeaderPixels(5);
                        e.Value=ErrorStatus(item,issues,e.CellStyle.Font ?? table.Font,width) ??
                            (issues.Length == 1 || item.MissingLink ? issues[0].Caption+"\n"+SummaryOf(item,text) :
                            string.Join("\n",issues.GroupBy(i=>i.Level).Select(g=>ReviewIssue.Counter(g.Key,g.Count()))));
                    }
                }
                else if (verified.Contains(item))
                {
                    e.Value = "Проверено";
                    e.CellStyle.ForeColor = e.CellStyle.SelectionForeColor = Positive;
                }
                break;
        }
    }

    private readonly Dictionary<ComponentRow,BlankKind> positionKinds = new();

    private void FormatName(DataGridViewRow row, BlankKind kind)
    {
        var node=Node(row);
        var cell=row.Cells["name"];
        int indent=Summary ? 5 : 13*node.Depth+(node.Children.Count>0 ? 4 : 20);
        bool symbol=kind!=BlankKind.Unknown;
        cell.Style.Padding=new Padding(this.Dp(indent)+(symbol ? this.Dp(29) : 0),this.Dp(3),this.Dp(3),this.Dp(3));
        string hint=Summary ? node.Item.TypeName : node.Path;
        cell.ToolTipText=symbol ? BlankIcons.Caption(kind)+Environment.NewLine+hint : hint;
    }

    private void UpdatePositionKind(ComponentRow item, BlankKind kind)
    {
        kind=BlankTypes.Position(item,kind);
        if (!positionKinds.TryGetValue(item,out var previous) || previous==kind) return;
        positionKinds[item]=kind;
        foreach (var row in Occurrences(item))
        {
            FormatName(row,kind);
            table.InvalidateCell(row.Cells["name"]);
        }
    }

    private void PaintPosition(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0 ||
            table.Columns[e.ColumnIndex].Name != "name" || e.FormattedValue is not string text ||
            table.Rows[e.RowIndex].Tag is not ComponentNode node) return;
        positionKinds.TryGetValue(node.Item,out var kind);
        int split = detailed.Checked ? -1 : text.LastIndexOf('\n');
        if (split < 0 && kind==BlankKind.Unknown) return;
        var style = e.CellStyle;
        var area = e.CellBounds;
        area.X += style.Padding.Left;
        area.Width -= style.Padding.Horizontal;
        bool active = (e.State & DataGridViewElementStates.Selected) != 0;
        // Let WinForms handle wrapping, separate columns and names without a marking.
        if (split<0 || area.Width<1 || !PaintName(e,area,text,split,active))
        {
            if (kind==BlankKind.Unknown) return;
            e.Paint(e.ClipBounds,e.PaintParts);
        }
        if (kind!=BlankKind.Unknown)
        {
            int side=this.Dp(24);
            var icon=new Rectangle(area.Left-this.Dp(29),area.Top+(area.Height-side)/2,side,side);
            BlankIcons.Draw(e.Graphics,kind,icon,active ? style.SelectionBackColor : style.BackColor,active);
        }
        e.Handled=true;
    }

    private bool PaintName(DataGridViewCellPaintingEventArgs e, Rectangle area, string text, int split, bool active)
    {
        var nameFont = this.UiFont(Strong);
        var codeFont = this.UiFont(Small);
        string name = text.Substring(0,split), code = text.Substring(split+1);
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
        if (TextRenderer.MeasureText(e.Graphics,name,nameFont,Size.Empty,flags).Width > area.Width ||
            TextRenderer.MeasureText(e.Graphics,code,codeFont,Size.Empty,flags).Width > area.Width) return false;
        e.Paint(e.ClipBounds, e.PaintParts & ~DataGridViewPaintParts.ContentForeground);
        area.Y += (area.Height - nameFont.Height - codeFont.Height) / 2;
        area.Height = nameFont.Height;
        TextRenderer.DrawText(e.Graphics,name,nameFont,area,active ? SystemInformation.HighContrast?SelectedInk:Blue : Ink,flags);
        area.Y += area.Height;
        area.Height = codeFont.Height;
        TextRenderer.DrawText(e.Graphics,code,codeFont,area,active && SystemInformation.HighContrast?SelectedInk:Muted,flags);
        return true;
    }

    private void ShowPosition(ComponentNode? node, string text, string problems)
    {
        var item = node?.Item;
        positionTitle.Text = item == null ? "" : (item.DisplayName + "  " + item.Marking).Trim();
        hints.SetToolTip(positionTitle,positionTitle.Text);
        detail.Text = problems.Length != 0 ? problems : text;
        detail.ForeColor = problems.Length == 0 ? Muted : table.CurrentRow?.Cells["result"].Style.ForeColor ?? Ink;
        hints.SetToolTip(detail,detail.Text);
        positionInfo.Enabled = node != null;
        openModel.Enabled = !Busy && !FromDisk && node != null;
        openModel.Text = node?.ModelOwner.Item.MissingLink == true ? "Восстановить связи…" : "Открыть в КОМПАСе";
        hints.SetToolTip(openModel,node == null ? "" : node.ModelOwner.Item.MissingLink ?
            KompasAssembly.MissingModel : node.OpenModelCaption+" · Ctrl+Enter");
    }
}

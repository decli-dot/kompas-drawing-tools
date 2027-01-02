using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPage
{
    // While the part is active, background measurements would otherwise run
    // against the wrong document and report spurious failures on every row.
    private bool inspectingModel;
    private readonly LinkLabel backToProduct = new()
    {
        Text = "К сборке", AccessibleName = "Вернуться к исходной сборке", Visible = false,
        AutoSize = true, Font = Body, Anchor = AnchorStyles.Right, Margin = new Padding(6, 0, 8, 0),
        LinkColor = Accent, ActiveLinkColor = Accent, VisitedLinkColor = Accent
    };

    private void OpenInKompas(ComponentNode node, bool resume = false)
    {
        var data = composition;
        if (Busy || closeAfter || data == null || !data.Rows.Contains(node.Item)) return;
        if (FromDisk) { Message("Сначала выберите «С диска → Вернуться к открытому документу»."); return; }
        if (node.ModelOwner.Item.MissingLink)
        {
            Message(KompasAssembly.MissingModel, true);
            return;
        }
        NavigateModel(node.Item.Description, resume, token =>
        {
            var session = preview.Worker.Connect();
            return session.OpenComponent(data, node, token);
        });
    }

    private void OfferRebuild(AssemblyComposition data, ComponentNode node)
    {
        if (Busy || closeAfter || FromDisk || inspectingModel || composition!=data || !data.AllowsRebuild(node)) return;
        if (!ContentDialog.Ask(this,"Перестроить сборку в КОМПАСе?",
            "Работайте на копии комплекта. При сохранении сборки КОМПАС может записать и подсборки.\r\n\r\n"+
            "После пересчёта геометрии проверьте результат, сохраните модель в КОМПАСе и обновите состав. Автосохранения нет.",
            "Перестроить",new DialogSubject(node.Item.Description,node.Item.InvalidOperation.Length>0 ?
                "Операция с ошибкой · "+node.Item.InvalidOperation : "Изменения в головной сборке",Symbol.Assembly))) return;
        NavigateModel(node.Item.Description,false,
            token=>preview.Worker.Connect().OpenComponent(data,node,token,rebuild:true,
                confirmChanged:()=>(bool)Invoke(new Func<bool>(()=>!closeAfter && !token.IsCancellationRequested &&
                    ContentDialog.Ask(this,"Перестроить с несохранёнными изменениями?",
                        "Перестроение затронет текущие правки в КОМПАСе. Проверьте, что открыта нужная копия. "+
                        "Файл останется открытым без автоматического сохранения.","Перестроить",
                        new DialogSubject(node.Item.Description,"Несохранённые изменения",Symbol.Assembly))))));
    }

    internal void NavigateModel(string description, bool resume,
        Func<CancellationToken, (bool Away, string Message, string Warning, int Frame)> activate)
    {
        Run(resume ? "Возврат к сборке…" : "Открытие модели в КОМПАСе…", activate, result =>
        {
            inspectingModel = result.Away;
            if (closeAfter) return;
            if (result.Warning.Length > 0)
            {
                Message(result.Warning, true);
                ContentDialog.Warn(this,"Проверьте модель",result.Warning,
                    subject:new DialogSubject(description,"КОМПАС-3D",Symbol.Drawing));
            }
            else Message(resume ? "Сборка активна. Если модель изменилась, обновите состав." : result.Message);
            if (!resume && result.Frame != 0) ShowModelWindow(result.Frame);
        }, "Открытие модели отменено.", keepTable: true);
    }

    // Use the active document's own frame, including with multiple instances.
    private static void ShowModelWindow(int frame)
    {
        IntPtr window = GetAncestor(new IntPtr(frame), 2); // GA_ROOT
        if (window == IntPtr.Zero) return;
        if (IsIconic(window)) ShowWindowAsync(window, 9); // SW_RESTORE
        SetForegroundWindow(window);
    }

    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
}

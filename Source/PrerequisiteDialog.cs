using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class PrerequisiteDialog : Form
{
    private readonly Func<ComponentReport> read;
    private readonly bool startup;
    private ComponentReport? report;
    private readonly Label title = Caption("", Section);
    private readonly Label summary = Caption("", Body);
    private readonly Label name = Caption("", Strong);
    private readonly Label note = Caption("", Small, Muted);
    private readonly Label instructions = Caption("", Body);
    private readonly Label detailHint = Caption("", Body, Muted);
    private readonly Label[] values = new Label[5];
    private readonly Panel details = new() { Dock=DockStyle.Fill, Margin=Padding.Empty };
    private readonly Panel steps = new() { Dock=DockStyle.Fill, Margin=Padding.Empty };
    private readonly TableLayoutPanel problem = Grid(1, 2);
    private readonly OperationMeter meter = new();
    private readonly CommandButton help = new("Как исправить", style:CommandStyle.Accent)
        { Name="componentHelp", Anchor=AnchorStyles.Right, Icon=Symbol.Arrow };
    private readonly CommandButton site = new("Открыть сайт Microsoft")
        { Icon=Symbol.Link, IconColor=Blue, Dock=DockStyle.Bottom };
    private readonly CommandButton more = new("", style:CommandStyle.Quiet) { Name="componentDetails" };
    private readonly CommandButton retry = new("Проверить снова") { Name="componentRetry", Icon=Symbol.Refresh };
    private readonly CommandButton exit = new("Закрыть") { Name="componentClose" };
    private readonly ToolTip hints = new();
    private Symbol headingIcon, subjectIcon;
    private Color headingColor;
    private bool checking;

    internal static void ShowReport(Control owner)
    {
        using var dialog = new PrerequisiteDialog();
        dialog.ShowDialog(owner.FindForm());
    }

    internal PrerequisiteDialog(ComponentReport? initial = null, Func<ComponentReport>? probe = null,
        bool showHelp = false, bool showAll = false)
    {
        report = initial;
        startup = initial != null;
        read = probe ?? ComponentReport.Read;
        Configure(this, "Проверка компонентов", new Size(588, 406), new Size(485, 330));
        FormBorderStyle=FormBorderStyle.FixedDialog;
        ShowInTaskbar = MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        var body = DialogLayout.Body(48, 0);
        title.Name = "componentTitle";
        title.Padding = new Padding(36,0,0,0);
        title.Paint += (_,e) => WorkshopIcons.Draw(e.Graphics,headingIcon,
            new Rectangle(0,(title.Height-title.Dp(26))/2,title.Dp(26),title.Dp(26)),headingColor);
        body.Controls.Add(title,0,0);
        var host = new Panel { Dock=DockStyle.Fill, Margin=Padding.Empty };
        body.Controls.Add(host,0,1);
        host.Controls.AddRange(new Control[] { problem, details, steps, meter });

        Rows(problem,0,86);
        summary.TextAlign = ContentAlignment.TopLeft;
        summary.Padding = new Padding(0,7,0,0);
        problem.Controls.Add(summary,0,0);
        var card = new SurfacePanel(Subtle) { Dock=DockStyle.Fill, Padding=new Padding(44,8,12,8) };
        card.Paint += (_,e) => WorkshopIcons.Draw(e.Graphics,subjectIcon,
            new Rectangle(card.Dp(11),(card.Height-card.Dp(24))/2,card.Dp(24),card.Dp(24)),Blue);
        var subject = Grid(2,2);
        subject.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        subject.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Rows(subject,33,0);
        name.TextAlign=ContentAlignment.BottomLeft;
        note.TextAlign=ContentAlignment.TopLeft;
        note.Padding=new Padding(0,4,0,0);
        subject.Controls.Add(name,0,0);
        subject.Controls.Add(note,0,1);
        subject.Controls.Add(help,1,0);
        subject.SetRowSpan(help,2);
        card.Controls.Add(subject);
        problem.Controls.Add(card,0,1);

        instructions.TextAlign = ContentAlignment.TopLeft;
        instructions.Padding = new Padding(0,8,0,0);
        steps.Controls.Add(instructions);
        steps.Controls.Add(site);
        var list = new SurfacePanel(Surface) { Dock=DockStyle.Fill, Padding=new Padding(12,2,12,2) };
        var grid = Grid(2,values.Length);
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,53));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,47));
        for (int i=0;i<values.Length;i++)
        {
            int index=i;
            grid.RowStyles.Add(new RowStyle(SizeType.Percent,20));
            var label=Caption("",Body);
            label.Padding=new Padding(30,0,0,0);
            label.Paint+=(_,e)=>
            {
                if (report!=null) WorkshopIcons.Draw(e.Graphics,report.Rows[index].Icon,
                    new Rectangle(0,(label.Height-label.Dp(20))/2,label.Dp(20),label.Dp(20)),Blue);
            };
            var result=Caption("",Small);
            result.TextAlign=ContentAlignment.MiddleRight;
            result.Name="componentValue"+index;
            result.Tag=label;
            values[i]=result;
            grid.Controls.Add(label,0,i);
            grid.Controls.Add(result,1,i);
        }
        grid.CellPaint+=(_,e)=>
        {
            if(e.Row<=0) return;
            using var pen=new Pen(Border);
            e.Graphics.DrawLine(pen,e.CellBounds.Left,e.CellBounds.Top,e.CellBounds.Right,e.CellBounds.Top);
        };
        list.Controls.Add(grid);
        var resultBody=Grid(1,2);
        Rows(resultBody,40,0);
        detailHint.TextAlign=ContentAlignment.TopLeft;
        resultBody.Controls.Add(detailHint,0,0);
        resultBody.Controls.Add(list,0,1);
        details.Controls.Add(resultBody);
        DialogLayout.Mount(this,body,more,retry,exit);
        help.Click+=(_,_)=>Display(Page.Help);
        more.Click+=(_,_)=>Display(problem.Visible ? Page.Results : Page.Problem);
        site.Click+=(_,_)=>OpenMicrosoft();
        retry.Click+=async (_,_)=>await CheckAgain();
        exit.Click+=(_,_)=>Close();
        Disposed+=(_,_)=>hints.Dispose();
        Shown+=async (_,_)=>
        {
            if (report==null) await CheckAgain();
            else Display(showHelp ? Page.Help : showAll || report.Ready ? Page.Results : Page.Problem);
        };
    }

    private enum Page { Problem, Help, Results }

    private void Display(Page page)
    {
        if (report==null) return;
        var data = Advice(report.Issue);
        bool main = page==Page.Problem, how = page==Page.Help, all = page==Page.Results;
        bool ready=report.Ready;
        int height=this.Dp(main ? 312 : how ? 366 : 406);
        if (ClientSize.Height!=height)
        {
            var area=Screen.FromControl(this).WorkingArea;
            int wanted=Math.Min(area.Height,height+Height-ClientSize.Height);
            int top=Math.Max(area.Top,Math.Min(Top+(Height-wanted)/2,area.Bottom-wanted));
            Bounds=new Rectangle(Left,top,Width,wanted);
        }
        headingIcon = ready || how ? Symbol.Info : report.Required ? Symbol.Error : Symbol.Warning;
        headingColor = ready ? Positive : how ? Blue : report.Required ? Error : Warning;
        subjectIcon = data.Icon;
        SetLiveText(title,ready ? "Все компоненты на месте" : all ? "Результаты проверки" :
            how ? data.Help : report.Issue==ComponentReport.Problem.Pdf && report.PdfUnknown ?
                "Проверьте конвертер PDF" : data.Title,main);
        title.Invalidate();
        summary.Text = data.Text;
        detailHint.Text = ready ? "КОМПАС можно открыть позже, когда понадобится документ." :
            "Нажмите «Назад», чтобы посмотреть, как исправить проблему.";
        name.Text = data.Name;
        note.Text = data.Note;
        help.Text = report.Issue==ComponentReport.Problem.Runtime ? "Как установить" : "Как исправить";
        instructions.Text = data.Steps;
        site.Visible = report.Issue==ComponentReport.Problem.Runtime;
        for (int i=0;i<values.Length;i++)
        {
            var row=report.Rows[i];
            var result=values[i];
            ((Label)result.Tag).Text=row.Name;
            result.Text=row.Status;
            result.AccessibleName=row.Name+" · "+row.Status;
            result.ForeColor=row.Attention ? i<2 ? Error : Warning :
                row.Status.StartsWith("Не ",StringComparison.Ordinal) ? Muted : Positive;
        }
        problem.Visible = main;
        details.Visible = all;
        steps.Visible = how;
        more.Icon = main ? Symbol.List : Symbol.Back;
        more.Text = more.AccessibleName = main ? "Все компоненты" : "Назад";
        hints.SetToolTip(more,more.Text);
        more.Visible = !ready;
        retry.Visible = !ready || !startup;
        retry.Enabled = true;
        retry.Style = how || (all && !ready) ? CommandStyle.Accent : CommandStyle.Standard;
        exit.Text = startup && !report.Required ? ready ? "Открыть программу" : "Продолжить" : "Закрыть";
        exit.Style = ready && startup ? CommandStyle.Accent : CommandStyle.Standard;
        exit.Parent?.PerformLayout();
        if (how || all && !ready) more.Focus();
        else exit.Focus();
    }

    private async Task CheckAgain()
    {
        if (checking) return;
        checking = true;
        retry.Enabled = false;
        more.Visible = problem.Visible = details.Visible = steps.Visible = false;
        headingIcon=Symbol.Info;
        headingColor=Blue;
        title.Text="Проверка компонентов";
        title.Invalidate();
        meter.Start("Проверяем установку…");
        try
        {
            var current=await Task.Run(read);
            if (IsDisposed || Disposing || !Visible) return;
            report=current;
            meter.Stop();
            Display(current.Ready ? Page.Results : Page.Problem);
        }
        catch(Exception ex)
        {
            if(IsDisposed || Disposing || !Visible) return;
            meter.Stop();
            ContentDialog.Fail(this,"Не удалось проверить компоненты",ex);
            Close();
        }
        finally { checking=false; }
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData!=Keys.Escape) return base.ProcessDialogKey(keyData);
        if (more.Visible && !problem.Visible) Display(Page.Problem);
        else Close();
        return true;
    }

    private void OpenMicrosoft()
    {
        try { Process.Start(new ProcessStartInfo(FrameworkCheck.DownloadPage) { UseShellExecute=true })?.Dispose(); }
        catch(Exception ex) { ContentDialog.Fail(this,"Не удалось открыть сайт Microsoft",ex); }
    }

    private static (Symbol Icon,string Title,string Text,string Name,string Note,string Help,string Steps)
        Advice(ComponentReport.Problem issue) => issue switch
    {
        ComponentReport.Problem.Runtime => (Symbol.Layers,"Для запуска нужен .NET Framework",
            "Установите среду выполнения с сайта Microsoft и перезапустите программу.",
            "Microsoft .NET Framework","Нужна версия 4.8 или новее","Установка .NET Framework 4.8",
            "1. Откройте сайт Microsoft.\r\n\r\n2. Выберите .NET Framework 4.8 Runtime и запустите установщик.\r\n\r\n3. Если Windows попросит перезагрузку, выполните её. Откройте программу заново."),
        ComponentReport.Problem.Windows => (Symbol.Windows,"Нужна 64-разрядная Windows",
            "Эта версия программы работает на компьютерах с Windows x64.",
            "Windows x64","Проверьте тип системы","Как проверить Windows",
            "Откройте «Параметры» → «Система» → «О системе». В строке «Тип системы» должна быть указана 64-разрядная операционная система."),
        ComponentReport.Problem.Registry => (Symbol.Info,"Не удалось проверить установку",
            "Не все сведения об установленных компонентах доступны. Посмотрите результаты проверки.",
            "Сведения Windows","Не удалось прочитать версию или путь","Как уточнить результат",
            "Проверьте установленные приложения Windows. Если доступ к сведениям об установке ограничен, обратитесь к администратору. Повторите проверку через «О программе»."),
        ComponentReport.Problem.Version => (Symbol.Assembly,"Проверьте версию КОМПАСа",
            "Интерфейсы Windows указывают на другую версию. Работа с документами проверена в КОМПАС-3D v23.",
            "КОМПАС-3D v23","Проверьте регистрацию нужной версии","Как выбрать версию",
            "Если установлено несколько версий КОМПАСа, попросите администратора проверить регистрацию API 5 и API 7 для версии 23. Затем повторите проверку."),
        ComponentReport.Problem.Api => (Symbol.Link,"Проверьте связь с КОМПАСом",
            "Проверьте регистрацию API 5 и API 7 для одной версии КОМПАСа. Часть операций с документами может быть недоступна.",
            "Интерфейсы КОМПАСа","Подробности в списке компонентов","Восстановление связи с КОМПАСом",
            "1. Сохраните документы и закройте КОМПАС.\r\n\r\n2. Восстановите установку КОМПАС-3D v23 из дистрибутива АСКОН.\r\n\r\n3. Повторите проверку регистрации интерфейсов."),
        ComponentReport.Problem.Pdf => (Symbol.Drawing,"Выгрузка КД в PDF недоступна",
            "Не удалось подтвердить наличие конвертера PDF. Остальные функции доступны.",
            "Конвертер PDF","Проверьте файл Pdf2d.dll","Как вернуть выгрузку в PDF",
            "1. Сохраните документы и закройте КОМПАС.\r\n\r\n2. Восстановите установку КОМПАС-3D v23 из дистрибутива АСКОН.\r\n\r\n3. Повторите проверку. Для выгрузки чертежей нужен конвертер Pdf2d.dll из комплекта КОМПАСа."),
        _ => (Symbol.Assembly,"КОМПАС-3D v23 не найден",
            "Для работы с чертежами и моделями нужен КОМПАС. Пока можно настроить профиль организации и технические требования.",
            "КОМПАС-3D v23","Проверьте установку и регистрацию API","Настройка КОМПАС-3D",
            "1. Проверьте список установленных приложений Windows.\r\n\r\n2. Установите КОМПАС-3D v23 из дистрибутива АСКОН или восстановите текущую установку.\r\n\r\n3. Повторите проверку. Открывать документ для неё не нужно.")
    };
}

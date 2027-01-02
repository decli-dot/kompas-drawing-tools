using System;
using System.Drawing;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

// Part of the main window, not a new top-level window. Showing an automatic
// notice must not activate the app, take the keyboard or move the workspace.
internal sealed class StartupNotice
{
    internal readonly SurfacePanel View = new(Surface,10)
        { Name="startupNotice", Visible=false, TabStop=false, AccessibleRole=AccessibleRole.Grouping };
    internal readonly CommandButton Dismiss = new("","\uE711",CommandStyle.Quiet)
        { Name="closeNotice", AccessibleName="Закрыть", TabIndex=5 };
    internal readonly CommandButton Details = new("Что нового",style:CommandStyle.Quiet)
        { Name="noticeDetails", Icon=Symbol.List, IconColor=Blue, TabIndex=0 };
    internal readonly CommandButton Later = new("Позже",style:CommandStyle.Quiet)
        { Name="noticeLater", TabIndex=4 };
    // Keep cancellation and installation on different controls. A mouse-up
    // after the last progress event must never turn into a restart.
    internal readonly CommandButton Cancel = new("Отменить загрузку")
        { Name="cancelDownload", Icon=Symbol.Stop, TabIndex=1 };
    internal readonly CommandButton Install = new("Установить и перезапустить",style:CommandStyle.Accent)
        { Name="installUpdate", Icon=Symbol.Restart, TabIndex=2 };
    internal readonly CommandButton Action = new("Повторить загрузку")
        { Name="noticeAction", Icon=Symbol.Refresh, IconColor=Blue, TabIndex=3 };
    private readonly Label title = Caption("",Strong);
    private readonly Label summary = Caption("",Body,Muted);
    private readonly OperationMeter meter = new() { Dock=DockStyle.None, PercentOnly=true };
    private Symbol symbol;
    private Color iconColor;
    private CommandButton? primary;
    private bool hasDetails;

    internal StartupNotice()
    {
        title.Dock=summary.Dock=DockStyle.None;
        title.Name="noticeTitle";
        summary.Name="noticeSummary";
        View.Paint+=(_,e)=>WorkshopIcons.Draw(e.Graphics,symbol,
            new Rectangle(View.Dp(16),View.Dp(18),View.Dp(26),View.Dp(26)),iconColor);
        View.Controls.AddRange(new Control[] { title,summary,meter,Dismiss,Details,Cancel,Install,Action,Later });
    }

    internal void Hide()
    {
        if (meter.Running) meter.Stop();
        View.Visible=false;
    }

    internal void Installed(CommandButton anchor)
    {
        hasDetails=false;
        Later.Text="Закрыть";
        Later.Style=CommandStyle.Quiet;
        Display(anchor,"Установлена версия "+SupportMail.Version,
            "Программа обновлена. Можно продолжать работу.",Symbol.Info,Positive,null);
    }

    internal void Pdf(CommandButton anchor, bool unknown)
    {
        hasDetails=true;
        Details.Icon=Symbol.Arrow;
        Details.Text="Как исправить";
        Action.Text="Все компоненты";
        Action.Icon=Symbol.List;
        Later.Text="Продолжить";
        Later.Style=CommandStyle.Accent;
        Display(anchor,unknown ? "Проверьте конвертер PDF" : "Выгрузка КД в PDF недоступна",
            unknown ? "Не удалось проверить конвертер. Остальные функции доступны." :
            "Не удалось найти конвертер PDF. Остальные функции доступны.",Symbol.Warning,Warning,Action);
    }

    internal void Update(CommandButton anchor, UpdateSession session, bool occupied)
    {
        if (session.Available==null) { Hide(); return; }
        string version=session.Available.ToString(3);
        hasDetails=!string.IsNullOrWhiteSpace(session.Notes);
        Details.Icon=Symbol.List;
        Details.Text="Что нового";
        Action.Text="Повторить загрузку";
        Action.Icon=Symbol.Refresh;
        Later.Text=session.Busy ? "Скрыть" : "Позже";
        Later.Style=CommandStyle.Quiet;
        if (session.Busy)
        {
            Display(anchor,"Доступна версия "+version, "", Symbol.Download,Blue,Cancel,session);
            return;
        }
        if (!session.Ready)
        {
            Display(anchor,session.DownloadCancelled ? "Загрузка отменена" : "Ошибка загрузки "+version,
                session.DownloadCancelled ? "Версию "+version+" можно скачать позже через F1." : session.Status,
                session.DownloadCancelled ? Symbol.Download : Symbol.Warning,
                session.DownloadCancelled ? Blue : Warning,Action);
            return;
        }
        Display(anchor,"Доступна версия "+version,
            occupied ? "Установка будет доступна после обработки сборки." : "КОМПАС останется открыт.",
            occupied ? Symbol.Clock : Symbol.Download,occupied ? Warning : Blue,occupied ? null : Install);
    }

    private void Display(CommandButton anchor,string heading,string text,Symbol icon,Color color,
        CommandButton? command,UpdateSession? download=null)
    {
        bool focusLater=primary!=command && primary?.Focused==true;
        View.SuspendLayout();
        symbol=icon;
        iconColor=color;
        primary=command;
        SetLiveText(title,heading);
        View.AccessibleName=heading;
        SetLiveText(summary,text);
        summary.Visible=download==null;
        if (download!=null)
        {
            if (!meter.Running) meter.Start(download.Status);
            meter.Report(download.Status,Math.Max(0,download.Percent),download.Percent>=0 ? 100 : 0);
        }
        else if (meter.Running) meter.Stop();
        Cancel.Visible=command==Cancel;
        Install.Visible=command==Install;
        Action.Visible=command==Action;
        Details.Visible=hasDetails;
        if (focusLater) Later.Focus();
        View.ResumeLayout(false);
        Place(anchor);
        View.Visible=true;
        View.Invalidate();
    }

    internal void Place(CommandButton anchor)
    {
        if (anchor.Parent==null || View.Parent==null || title.Text.Length==0) return;
        int D(int n)=>anchor.Dp(n);
        int width=Math.Min(D(416),anchor.Parent.ClientSize.Width-D(16));
        if(width<D(200)) return;
        int pad=D(16), left=D(52), row=D(34);
        int closeWidth=Dismiss.GetPreferredSize(Size.Empty).Width;
        int available=width-left-closeWidth-D(6);
        int HeightOf(Label label,int span)=>TextRenderer.MeasureText(label.Text,label.Font,
            new Size(span,int.MaxValue),TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix).Height+D(4);
        int y=D(13), h=Math.Max(D(27),HeightOf(title,available));
        title.SetBounds(left,y,available,h);
        Dismiss.SetBounds(width-closeWidth-D(2),D(6),closeWidth,row);
        y+=h+D(2);
        if (meter.Running)
        {
            meter.SetBounds(D(8),y,width-D(16),D(43));
            y+=D(43);
        }
        else
        {
            int span=width-left-pad;
            int height=Math.Max(D(23),HeightOf(summary,span));
            summary.SetBounds(left,y,span,height);
            y+=height;
        }
        if (hasDetails)
        {
            Details.SetBounds(left-D(9),y,Details.GetPreferredSize(Size.Empty).Width,row);
            y+=row;
        }
        y+=D(hasDetails ? 9 : 14);
        int last=Later.GetPreferredSize(Size.Empty).Width;
        int right=width-pad;
        if(primary!=null)
        {
            int size=Math.Min(width-pad*2,primary.GetPreferredSize(Size.Empty).Width);
            bool stack=size+D(8)+last>width-pad*2;
            primary.SetBounds(pad,y,stack ? width-pad*2 : size,row);
            if (stack) y+=row+D(6);
        }
        Later.SetBounds(right-last,y,last,row);
        int x=Math.Max(D(8),anchor.Right-width);
        View.SetBounds(x,anchor.Bottom+D(6),width,y+row+D(14));
    }
}

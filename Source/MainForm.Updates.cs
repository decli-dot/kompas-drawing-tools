using System;
using System.Linq;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class MainForm
{
    private readonly UpdateSession updateSession;
    private readonly CommandButton about = new("О программе",style:CommandStyle.Quiet)
        { Name="about", CompactGlyph="", IconColor=Blue, AccessibleName="О программе и связь с автором" };
    private readonly StartupNotice notice = new();
    private readonly ToolTip updateHints = new();
    private readonly Timer updateClock = new() { Interval=(int)TimeSpan.FromHours(6).TotalMilliseconds };
    private readonly Timer availability = new() { Interval=400 };
    private bool installOnClose, checkingComponents, occupied;
    private Version? deferred;
    private ComponentReport? pendingComponents;
    internal bool JustUpdated { private get; set; }

    private bool AssemblyOccupied => tabs.TabPages[1] is AssemblyPage page && (page.Busy || page.Measuring)
        || tabs.TabPages[2] is AssemblyPackagePage package && package.Busy;

    // Post after Shown so an update can acknowledge its successful startup
    // before any first-run dialog opens. Both probes start on the first turn.
    internal async Task StartChecksAsync(Func<ComponentReport>? probe=null)
    {
        if (IsDisposed || Disposing || updateClock.Enabled) return;
        updateClock.Start();
        checkingComponents = !preferences.ComponentsChecked;
        if (!checkingComponents && JustUpdated) RefreshNotice();
        var components = checkingComponents ? Task.Run(probe ?? ComponentReport.Read) : null;
        var updates = CheckAutomatically();
        if (components!=null)
        {
            try
            {
                var result = await components;
                if (IsDisposed || Disposing) return;
                if (!result.Ready) pendingComponents=result;
                else RememberComponents();
            }
            catch (Exception ex)
            {
                SessionDiagnostics.Note("Проверка компонентов · "+ex.GetType().Name);
            }
            finally { checkingComponents=false; }
            ShowPendingComponents();
            RefreshNotice();
        }
        await updates;
    }

    private Task CheckAutomatically() =>
        preferencesError==null && !updateSession.Local && !IsDisposed && !Disposing
            ? updateSession.CheckAsync() : Task.CompletedTask;

    private void RememberComponents()
    {
        if (!preferencesAvailable || preferences.ComponentsChecked || preferencesError!=null) return;
        try { SavePreferences(p=>p.ComponentsChecked=true); }
        catch (Exception ex)
        {
            SessionDiagnostics.Note("Результат проверки компонентов не сохранён · "+ex.GetType().Name);
            SetStatus("Не удалось запомнить проверку компонентов. При запуске она повторится.",true);
        }
    }

    private void ShowPendingComponents()
    {
        var result=pendingComponents;
        if (result==null || result.Issue==ComponentReport.Problem.Pdf || !Enabled || !Visible ||
            IsDisposed || Disposing || WindowState==FormWindowState.Minimized || (!ContainsFocus && ActiveForm!=this)) return;
        pendingComponents=null;
        checkingComponents=true;
        try
        {
            using var dialog=new PrerequisiteDialog(result);
            dialog.ShowDialog(this);
            if (!IsDisposed && !Disposing) RememberComponents();
        }
        finally { checkingComponents=false; }
        RefreshNotice();
    }

    private void BindUpdates()
    {
        updateClock.Tick+=async (_,_)=>await CheckAutomatically();
        availability.Tick+=(_,_)=>{ if (occupied!=AssemblyOccupied) RefreshNotice(); };
        Activated+=(_,_)=>
        {
            if (pendingComponents!=null && pendingComponents.Issue!=ComponentReport.Problem.Pdf)
                BeginInvoke(new Action(ShowPendingComponents));
        };
        notice.Dismiss.Click+=(_,_)=>DismissNotice();
        notice.Later.Click+=(_,_)=>DismissNotice();
        notice.Cancel.Click+=(_,_)=>updateSession.Cancel();
        notice.Install.Click+=(_,_)=>InstallUpdate();
        notice.Details.Click+=(_,_) =>
        {
            if (pendingComponents!=null) OpenComponents(true);
            else AboutDialog.ShowNotes(this,updateSession);
        };
        notice.Action.Click+=async (_,_) =>
        {
            if (pendingComponents!=null) OpenComponents(false);
            else if (!updateSession.Busy && !updateSession.Local && !updateSession.Ready)
                await updateSession.CheckAsync(this);
        };
        updateSession.Changed+=RefreshNotice;
        TicketStore.Current.Changed+=RefreshNotice;
        TicketStore.Current.All();
        RefreshNotice();
        Disposed+=(_,_) =>
        {
            updateClock.Dispose();
            availability.Dispose();
            updateHints.Dispose();
            TicketStore.Current.Changed-=RefreshNotice;
            updateSession.Dispose();
        };
    }

    private void OpenComponents(bool help)
    {
        if (pendingComponents==null) return;
        using var dialog = new PrerequisiteDialog(pendingComponents,showHelp:help,showAll:!help);
        dialog.ShowDialog(this);
        DismissNotice();
    }

    private void DismissNotice()
    {
        if (!notice.View.Visible) return;
        if (notice.View.ContainsFocus && about.CanFocus) about.Focus();
        if (pendingComponents!=null)
        {
            pendingComponents=null;
            RememberComponents();
        }
        else
        {
            JustUpdated=false;
            deferred=updateSession.Available;
        }
        RefreshNotice();
    }

    private void RefreshNotice()
    {
        if (IsDisposed || Disposing) return;
        var version=updateSession.Available;
        int unread=TicketStore.Current.Unread;
        string suffix=unread>0 ? $" · Обращения ({unread})" : "";
        string title=(version!=null ? "Доступна версия "+version.ToString(3) : "О программе, обновления и связь с автором")+suffix;
        if (title!=about.AccessibleName)
        {
            about.Text=(version!=null ? "О программе · "+version.ToString(3) : "О программе")+suffix;
            about.Highlight=version!=null || unread>0;
            about.Icon=version!=null ? Symbol.Refresh : unread>0 ? Symbol.List : Symbol.Info;
            about.AccessibleName=title;
            updateHints.SetToolTip(about,title+" (F1)");
            about.Parent?.PerformLayout();
        }
        availability.Stop();
        if (pendingComponents?.Issue==ComponentReport.Problem.Pdf)
        {
            notice.Pdf(about,pendingComponents.PdfUnknown);
            return;
        }
        if (version!=null)
        {
            JustUpdated=false;
            if (OwnedForms.Any(f=>f is AboutDialog)) deferred=version;
        }
        if (JustUpdated && !checkingComponents && pendingComponents==null)
        {
            notice.Installed(about);
            return;
        }
        if (checkingComponents || pendingComponents!=null || version==null || deferred==version || updateSession.Local)
        {
            notice.Hide();
            return;
        }
        occupied=AssemblyOccupied;
        notice.Update(about,updateSession,occupied);
        if (updateSession.Ready) availability.Start();
    }

    private void InstallUpdate()
    {
        if (!updateSession.Ready || updateSession.Busy) return;
        if (!updateSession.RefreshSource())
        {
            ContentDialog.Warn(this,"Проверьте источник обновлений",updateSession.Status);
            return;
        }
        if (AssemblyOccupied)
        {
            RefreshNotice();
            ContentDialog.Warn(this,"Обновление готово",
                "Дождитесь завершения операции со сборкой. После этого выберите установку в окне «О программе».");
            return;
        }
        installOnClose=true;
        try { Close(); }
        finally { installOnClose=false; }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel || !installOnClose || e.CloseReason != CloseReason.UserClosing) return;
        try { updateSession.Install(); }
        catch (Exception ex)
        {
            e.Cancel = true;
            ContentDialog.Fail(this, "Не удалось начать обновление", ex);
        }
    }
}

internal sealed class ReleaseDigestDialog : Form
{
    private readonly TextBox input = new TextBox();
    internal string Digest => input.Text.Trim();

    internal ReleaseDigestDialog(string folder, Version version)
    {
        Configure(this,"Проверка обновления",new Size(618,352),new Size(490,388));
        StartPosition=FormStartPosition.CenterParent;
        MaximizeBox=MinimizeBox=ShowInTaskbar=false;
        var body=DialogLayout.Body(42,76,0,34,34);
        body.Controls.Add(DialogLayout.Heading("Доступна версия "+version.ToString(3),Symbol.Download,Blue),0,0);
        var hints=new ToolTip { ShowAlways=true,AutoPopDelay=12000 };
        Disposed+=(_,_)=>hints.Dispose();
        var file=new DialogSubject(ReleaseUpdates.FileName,folder,Symbol.Folder,Path.Combine(folder,ReleaseUpdates.FileName));
        var card=DialogLayout.SubjectCard(file,hints,Clipboard.SetText);
        card.Margin=new Padding(0,6,0,0);
        body.Controls.Add(card,0,1);
        body.Controls.Add(Caption("Вставьте SHA-256 файла EXE от автора из независимого источника. " +
            "Не используйте контрольную сумму из той же папки.",Body),0,2);
        body.Controls.Add(new InputField(input,"Ожидаемая контрольная сумма SHA-256") { TabIndex=2 },0,3);
        var hint=Caption("Нужны 64 шестнадцатеричных знака.",Small,Muted);
        body.Controls.Add(hint,0,4);
        var verify=new CommandButton("Проверить",style:CommandStyle.Accent) { DialogResult=DialogResult.OK,Enabled=false };
        DialogLayout.Editor(this,body,verify);
        input.TextChanged += (_, _) =>
        {
            verify.Enabled = ReleaseUpdates.ValidDigest(Digest);
            hint.Text = verify.Enabled ? "Формат SHA-256 верный." : "Нужны 64 знака от 0 до 9 и от A до F.";
        };
        ActiveControl = input;
    }
}

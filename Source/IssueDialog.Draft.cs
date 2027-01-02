using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class IssueDialog
{
    // Keep the edited values and captured bytes in memory across a tab switch.
    // Do not keep the old form, assembly, CAD worker or any source paths alive.
    internal sealed class Draft
    {
        internal readonly SupportTicket? Parent;
        private readonly string section, title, description, eventId;
        private readonly string? accepted, last;
        private readonly ReportAttachment[] files;
        private readonly ReportAttachment[]? sent;
        private readonly SupportText names;
        private readonly SupportTicket? ticket;
        private readonly bool waiting;

        internal Draft(IssueDialog form)
        {
            Parent = form.parentTicket;
            section = form.area.Text;
            title = form.subject.Text;
            description = form.message.Text;
            names = form.privateNames;
            files = form.files;
            sent = form.sentFiles;
            ticket = form.ticket;
            eventId = form.eventId;
            accepted = form.acceptedReport;
            last = form.lastReport;
            waiting = form.confirmationPending;
        }

        internal void Restore(IssueDialog form)
        {
            form.area.SelectedItem = section;
            form.subject.Text = title;
            form.message.MaxLength = System.Math.Max(form.message.MaxLength, description.Length);
            form.message.Text = description;
            form.privateNames.Include(names);
            form.SetAttachments(files);
            form.sentFiles = sent;
            form.ticket = ticket;
            form.eventId = eventId;
            form.acceptedReport = accepted;
            form.lastReport = last;
            form.confirmationPending = waiting;
        }
    }

    internal Draft? Suspended { get; private set; }
    private CommandButton? navigate;
    private readonly bool canSelect;

    private Control ComponentHint(bool canNavigate)
    {
        var row = Grid(2, 1);
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        string note = "Для выбора компонентов нужен состав в разделе «" + AssemblyPage.PageTitle + "».";
        note += canNavigate ? "\r\nПосле чтения черновик откроется снова. Вернуться вручную можно по F1."
            : "\r\nОбновите состав и откройте обращение из этого раздела.";
        row.Controls.Add(Caption(note, Small, Muted), 0, 0);
        if (canNavigate)
        {
            navigate = new CommandButton("Открыть раздел")
            {
                Icon = Symbol.Assembly, Name = "openTechnology", Anchor = AnchorStyles.Right,
                AccessibleName = "Открыть раздел «Технологическая проработка» с сохранением черновика"
            };
            row.Controls.Add(navigate, 1, 0);
            navigate.Click += (_, _) =>
            {
                Suspended = new Draft(this);
                DialogResult = DialogResult.Retry;
            };
        }
        return row;
    }
}

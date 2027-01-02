using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPreview
{
    private readonly Panel bendNotice = new() { Visible = false, AccessibleName = "Замечания по гибам" };
    private readonly Label noticeTitle = new() { Font = Strong, ForeColor = Error, AutoEllipsis = true };
    private readonly Label noticeText = new() { Font = Small, ForeColor = Ink, AutoEllipsis = true };
    private readonly Label noticeCount = new() { Font = Small, ForeColor = Muted, TextAlign = ContentAlignment.MiddleCenter };
    private readonly CommandButton previousIssue = new("\uE76B") { AccessibleName = "Предыдущее замечание", Font = Icons };
    private readonly CommandButton nextIssue = new("\uE76C") { AccessibleName = "Следующее замечание", Font = Icons };
    private int noticeHeight;

    private void ConfigureBendNotice()
    {
        bendNotice.BackColor = SystemInformation.HighContrast ? Subtle : Blend(Subtle, BendError, .065f);
        noticeTitle.TextAlign = ContentAlignment.MiddleLeft;
        bendNotice.Controls.AddRange(new Control[] { noticeTitle, noticeText, previousIssue, noticeCount, nextIssue });
        Controls.Add(bendNotice);
        previousIssue.Click += (_, _) => StepIssue(-1);
        nextIssue.Click += (_, _) => StepIssue(1);
    }

    private void StepIssue(int delta)
    {
        if (!Flat || sheet?.CurrentIssue == null) return;
        sheet.StepIssue(delta);
        ShowBendNotice();
        Invalidate();
    }

    private void ShowBendNotice()
    {
        if (noticeHeight == 0 || sheet?.CurrentIssue is not { } issue) return;
        noticeTitle.Text = issue.Title;
        if (bendNotice.AccessibleDescription!=issue.Message)
        {
            fitHint.SetToolTip(noticeTitle,issue.Message);
            fitHint.SetToolTip(noticeText,issue.Message);
        }
        SetLiveText(noticeText, issue.Description);
        noticeCount.Text = $"{sheet.IssueIndex + 1} из {sheet.Issues.Length}";
        bendNotice.AccessibleDescription = issue.Message;
    }

    private void LocateBendNotice(int bottom,int maxHeight)
    {
        noticeHeight = 0;
        if (!Flat || sheet?.CurrentIssue == null || Width < Px(80))
        {
            bendNotice.Visible = false;
            bendNotice.AccessibleDescription = "";
            return;
        }
        noticeText.Font=noticeCount.Font=this.UiFont(Small);
        previousIssue.Font=nextIssue.Font=this.UiFont(Icons);
        int width = Math.Min(Width - Px(12), Px(510));
        int pad = Px(7), textWidth = width - 2 * pad;
        bool compact=maxHeight<Px(80);
        int button = Px(compact || width < Px(210) ? 24 : 28), top = Px(compact ? 2 : 4), body = button + 2 * top;
        // Reserve the tallest message once. Changing the active bend must
        // not move the drawing out from under the pointer.
        int height = sheet.Issues.Max(issue => TextRenderer.MeasureText(issue.Description, this.UiFont(Small),
            new Size(Math.Max(1,textWidth-Px(8)), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height);
        noticeHeight = Math.Min(body + height + pad, maxHeight);
        if (noticeHeight < body+this.UiFont(Small).Height+Px(2))
        {
            noticeHeight = 0;
            bendNotice.Visible = false;
            return;
        }
        bendNotice.SetBounds((Width - width) / 2, bottom - noticeHeight, width, noticeHeight);
        bool many = sheet.Issues.Length > 1;
        previousIssue.Visible = nextIssue.Visible = many;
        int count = width >= Px(210) ? Px(62) : Px(4);
        noticeCount.Visible = many && width >= Px(210);
        nextIssue.SetBounds(width - pad - button, top, button, button);
        noticeCount.SetBounds(nextIssue.Left - count, top, count, button);
        previousIssue.SetBounds(noticeCount.Left - button, top, button, button);
        noticeTitle.Font = this.UiFont(width < Px(210) ? Small : Strong);
        noticeTitle.SetBounds(pad, top, many ? previousIssue.Left - pad : textWidth, button);
        noticeText.SetBounds(pad, body, textWidth, noticeHeight - body - Px(2));
        ShowBendNotice();
        bendNotice.Visible = true;
    }

    internal sealed partial class SheetPicture
    {
        private readonly BendRules.Report? report;
        private readonly int[] firstIssue;
        internal BendRules.Issue[] Issues => report?.Issues ?? Array.Empty<BendRules.Issue>();
        internal int IssueIndex { get; private set; }
        internal BendRules.Issue? CurrentIssue => Issues.Length == 0 ? null : Issues[IssueIndex];
        internal void StepIssue(int delta)
        {
            if (Issues.Length > 1) IssueIndex = (IssueIndex + delta + Issues.Length) % Issues.Length;
        }
        private bool HasIssue(int index) => index >= 0 && index < firstIssue.Length && firstIssue[index] >= 0;
    }
}

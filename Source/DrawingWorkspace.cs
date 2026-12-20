using System;
using System.Drawing;
using System.Windows.Forms;

namespace KompasDrawingTools;

internal sealed class DrawingWorkspace : Panel
{
    private readonly Panel content = new Panel { Margin = Padding.Empty, TabStop = false };
    private readonly Control stamp, roughness, demands;
    private bool arranging;

    internal DrawingWorkspace(Control stamp, Control roughness, Control demands)
    {
        this.stamp = stamp;
        this.roughness = roughness;
        this.demands = demands;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        AutoScroll = true;
        content.Controls.AddRange(new[] { stamp, roughness, demands });
        Controls.Add(content);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (arranging || content == null || content.Parent == null) { base.OnLayout(e); return; }
        arranging = true;
        try
        {
            int gap = this.Dp(12);
            int stampHeight = this.Dp(245);
            int roughHeight = this.Dp(300);
            int demandsHeight = this.Dp(425);
            bool wide = Width >= this.Dp(816);
            int required = wide ? stampHeight + gap + roughHeight : stampHeight + gap + roughHeight + gap + demandsHeight;
            // Size the scrollable child in viewport coordinates. AutoScroll owns its negative position.
            int width = Math.Max(1, Width - (required > Height ? SystemInformation.VerticalScrollBarWidth : 0));
            int height = Math.Max(required, Height);
            content.Size = new Size(width, height);
            if (wide)
            {
                // Keep both stamp commands visible when the signature count is shown.
                int left = Math.Max(this.Dp(392), (int)Math.Round((width - gap) * .41));
                stamp.SetBounds(0, 0, left, stampHeight);
                roughness.SetBounds(0, stampHeight + gap, left, height - stampHeight - gap);
                demands.SetBounds(left + gap, 0, width - left - gap, height);
            }
            else
            {
                stamp.SetBounds(0, 0, width, stampHeight);
                roughness.SetBounds(0, stampHeight + gap, width, roughHeight);
                int y = stampHeight + gap + roughHeight + gap;
                demands.SetBounds(0, y, width, height - y);
            }
            base.OnLayout(e);
        }
        finally { arranging = false; }
    }
}

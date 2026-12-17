using System.Drawing.Drawing2D;

namespace WalkingPad;

internal sealed class TrayMenu : ContextMenuStrip
{
    private static readonly Color Surface = Color.FromArgb(29, 29, 29);
    private static readonly Color Ink = Color.FromArgb(239, 239, 239);
    private static readonly Color Outline = Color.FromArgb(61, 61, 61);
    private static readonly ToolStripRenderer Dark = new MenuRenderer();

    public TrayMenu()
    {
        ShowImageMargin = false;
        ShowCheckMargin = true;
        if (SystemInformation.HighContrast) return;
        Renderer = Dark;
        BackColor = Surface;
        ForeColor = Ink;
        Padding = new Padding(5, 5, 5, 5);
    }

    protected override void OnItemAdded(ToolStripItemEventArgs e)
    {
        base.OnItemAdded(e);
        if (!SystemInformation.HighContrast && e.Item is ToolStripMenuItem item)
            item.Padding = new Padding(4, 3, 5, 3);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        UpdateCorners();
    }

    protected override void OnOpened(EventArgs e)
    {
        UpdateCorners();
        base.OnOpened(e);
    }

    private void UpdateCorners()
    {
        if (Renderer != Dark || Width < 20 || Height < 20) return;
        using var shape = Dashboard.Rounded(new RectangleF(0, 0, Width, Height), 8 * DeviceDpi / 96f);
        var old = Region;
        Region = new Region(shape);
        old?.Dispose();
    }

    private sealed class MenuRenderer : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using var brush = new SolidBrush(Surface);
            e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(Outline);
            using var path = Dashboard.Rounded(new RectangleF(.5f, .5f, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1),
                8 * e.ToolStrip.DeviceDpi / 96f);
            g.DrawPath(pen, path);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Enabled || !e.Item.Selected && !e.Item.Pressed) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = (e.ToolStrip?.DeviceDpi ?? 96) / 96f;
            using var brush = new SolidBrush(Color.FromArgb(52, 52, 52));
            using var path = Dashboard.Rounded(new RectangleF(2 * scale, 0, e.Item.Width - 4 * scale, e.Item.Height), 5 * scale);
            e.Graphics.FillPath(brush, path);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Ink : Color.FromArgb(146, 146, 146);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Color.FromArgb(181, 181, 181);
            base.OnRenderArrow(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(Outline);
            e.Graphics.DrawLine(pen, 8, e.Item.Height / 2, e.Item.Width - 8, e.Item.Height / 2);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            if (r.Width < 4 || r.Height < 4) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(Ink, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            e.Graphics.DrawLines(pen, [
                new PointF(r.Left + r.Width * .22f, r.Top + r.Height * .52f),
                new PointF(r.Left + r.Width * .43f, r.Top + r.Height * .72f),
                new PointF(r.Left + r.Width * .8f, r.Top + r.Height * .29f)
            ]);
        }
    }
}

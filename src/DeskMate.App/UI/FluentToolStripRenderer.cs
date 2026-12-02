using System.Drawing.Drawing2D;

namespace DeskMate.App.UI;

/// <summary>
/// Renders ContextMenuStrip with crisp Windows 11 Light/Dark styling instead of mismatched system white chrome.
/// </summary>
internal sealed class FluentToolStripRenderer : ToolStripProfessionalRenderer
{
    private readonly bool _dark;

    public FluentToolStripRenderer(bool dark)
        : base(new FluentMenuColorTable(dark))
    {
        _dark = dark;
        RoundedEdges = true;
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Enabled)
        {
            return;
        }

        Rectangle rect = new(4, 2, Math.Max(1, e.Item.Width - 8), Math.Max(1, e.Item.Height - 4));
        if (e.Item.Selected)
        {
            Color hover = _dark ? Color.FromArgb(62, 66, 78) : Color.FromArgb(232, 238, 248);
            using GraphicsPath path = CreateRoundedRect(rect, 6);
            using SolidBrush brush = new(hover);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.FillPath(brush, path);
        }
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = !e.Item.Enabled
            ? (_dark ? Color.FromArgb(120, 125, 138) : Color.FromArgb(150, 155, 165))
            : (_dark ? Color.FromArgb(242, 244, 248) : Color.FromArgb(28, 32, 38));
        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        int y = e.Item.Height / 2;
        Color line = _dark ? Color.FromArgb(64, 68, 80) : Color.FromArgb(224, 228, 236);
        using Pen pen = new(line, 1);
        e.Graphics.DrawLine(pen, 10, y, Math.Max(10, e.Item.Width - 10), y);
    }

    private static GraphicsPath CreateRoundedRect(Rectangle r, int radius)
    {
        int d = radius * 2;
        GraphicsPath path = new();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed class FluentMenuColorTable(bool dark) : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground =>
            dark ? Color.FromArgb(34, 36, 44) : Color.FromArgb(250, 251, 253);

        public override Color MenuBorder =>
            dark ? Color.FromArgb(68, 72, 86) : Color.FromArgb(210, 215, 224);

        public override Color ImageMarginGradientBegin => ToolStripDropDownBackground;
        public override Color ImageMarginGradientMiddle => ToolStripDropDownBackground;
        public override Color ImageMarginGradientEnd => ToolStripDropDownBackground;

        public override Color CheckBackground =>
            dark ? Color.FromArgb(56, 98, 178) : Color.FromArgb(215, 230, 252);

        public override Color CheckSelectedBackground => CheckBackground;
    }
}

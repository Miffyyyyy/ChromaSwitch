using System.Drawing;
using System.Windows.Forms;

namespace ChromaSwitch.Services;

/// <summary>Notification-area icon with a dark context menu.</summary>
public sealed class TrayService : IDisposable
{
    readonly NotifyIcon _icon;
    readonly ContextMenuStrip _menu;
    readonly Func<IEnumerable<ToolStripItem>> _buildMenu;

    public event Action? OpenRequested;

    public TrayService(Icon icon, Func<IEnumerable<ToolStripItem>> buildMenu)
    {
        _buildMenu = buildMenu;
        _menu = new ContextMenuStrip
        {
            Renderer = new DarkRenderer(),
            ShowImageMargin = false,
            ShowCheckMargin = true,
            Font = new Font("Segoe UI", 9.5f),
            Padding = new Padding(4),
        };
        _menu.Opening += (_, e) =>
        {
            _menu.Items.Clear();
            foreach (var item in _buildMenu()) _menu.Items.Add(Style(item));
            e.Cancel = false;
        };
        _icon = new NotifyIcon { Icon = icon, Text = "ChromaSwitch", ContextMenuStrip = _menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenRequested?.Invoke(); };
    }

    static ToolStripItem Style(ToolStripItem item)
    {
        item.ForeColor = Color.FromArgb(232, 236, 244);
        item.Padding = new Padding(2, 3, 2, 3);
        if (item is ToolStripMenuItem mi)
            foreach (ToolStripItem child in mi.DropDownItems) Style(child);
        if (item is ToolStripMenuItem m && m.DropDown is ToolStripDropDownMenu dd)
        {
            dd.Renderer = new DarkRenderer();
            dd.ShowImageMargin = false;
            dd.ShowCheckMargin = true;
        }
        return item;
    }

    public void SetTooltip(string text)
    {
        // NotifyIcon.Text is limited to 127 characters.
        _icon.Text = text.Length > 127 ? text[..124] + "…" : text;
    }

    public void ShowBalloon(string title, string text)
    {
        try { _icon.ShowBalloonTip(4000, title, text, ToolTipIcon.None); } catch { }
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
    }

    sealed class DarkRenderer : ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Color.FromArgb(232, 236, 244) : Color.FromArgb(120, 128, 145);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Color.FromArgb(160, 168, 185);
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            using var brush = new SolidBrush(Color.FromArgb(139, 123, 255));
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int d = Math.Min(r.Width, r.Height) / 2;
            g.FillEllipse(brush, r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
        }
    }

    sealed class DarkColors : ProfessionalColorTable
    {
        static readonly Color Bg = Color.FromArgb(22, 26, 35);
        static readonly Color Hover = Color.FromArgb(40, 46, 64);
        static readonly Color Border = Color.FromArgb(48, 54, 72);
        public override Color ToolStripDropDownBackground => Bg;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color MenuItemPressedGradientBegin => Hover;
        public override Color MenuItemPressedGradientEnd => Hover;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Border;
        public override Color CheckBackground => Bg;
        public override Color CheckSelectedBackground => Hover;
        public override Color CheckPressedBackground => Hover;
    }
}

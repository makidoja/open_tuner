using System.Drawing;
using System.Windows.Forms;

namespace opentuner.Utilities
{
    /// <summary>Dark menus: every item readable (Windows drew unavailable items dark grey on dark),
    /// a blue highlight, ticks in the accent colour.</summary>
    public sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public static readonly Color Back = Color.FromArgb(18, 38, 60), Hover = Color.FromArgb(28, 70, 120),
            TextC = Color.FromArgb(242, 247, 252), Muted = Color.FromArgb(140, 160, 180), Line = Color.FromArgb(37, 67, 94);

        public DarkMenuRenderer() : base(new Colours()) { RoundedEdges = false; }

        /// <summary>Make a menu dark (call before showing it).</summary>
        public static void Apply(ToolStrip menu)
        {
            menu.Renderer = new DarkMenuRenderer();
            menu.BackColor = Back;
            menu.ForeColor = TextC;
            if (menu is ToolStripDropDownMenu dd) dd.ShowImageMargin = false;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? TextC : Muted;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Rectangle r = e.ImageRectangle;
            TextRenderer.DrawText(e.Graphics, "✓", e.Item.Font, r, Color.FromArgb(30, 136, 229), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        private sealed class Colours : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground => Back;
            public override Color MenuItemSelected => Hover;
            public override Color MenuItemSelectedGradientBegin => Hover;
            public override Color MenuItemSelectedGradientEnd => Hover;
            public override Color MenuItemBorder => Hover;
            public override Color MenuBorder => Line;
            public override Color SeparatorDark => Line;
            public override Color SeparatorLight => Line;
            public override Color ImageMarginGradientBegin => Back;
            public override Color ImageMarginGradientMiddle => Back;
            public override Color ImageMarginGradientEnd => Back;
            public override Color CheckBackground => Back;
            public override Color CheckSelectedBackground => Hover;
            public override Color CheckPressedBackground => Hover;
        }
    }
}

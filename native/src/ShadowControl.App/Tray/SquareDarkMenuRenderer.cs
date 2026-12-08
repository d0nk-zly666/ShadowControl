namespace ShadowControl.App.Tray;

internal sealed class SquareDarkColorTable : ProfessionalColorTable
{
    public static readonly Color MenuBg = Color.FromArgb(17, 19, 24);         // #111318
    public static readonly Color MenuBorderColor = Color.FromArgb(46, 51, 64); // #2e3340
    public static readonly Color HoverBg = Color.FromArgb(29, 33, 42);         // #1d212a
    public static readonly Color SepColor = Color.FromArgb(36, 40, 50);        // #242832

    public static readonly Color LightMenuBg = Color.FromArgb(250, 247, 242);      // #faf7f2
    public static readonly Color LightMenuBorderColor = Color.FromArgb(214, 207, 194); // #d6cfc2
    public static readonly Color LightHoverBg = Color.FromArgb(237, 231, 220);     // #ede7dc
    public static readonly Color LightSepColor = Color.FromArgb(226, 220, 208);    // #e2dcd0

    public bool IsLightTheme { get; set; }

    public SquareDarkColorTable()
    {
        UseSystemColors = false;
    }

    private Color ActiveBg => IsLightTheme ? LightMenuBg : MenuBg;
    private Color ActiveHover => IsLightTheme ? LightHoverBg : HoverBg;

    public override Color ToolStripDropDownBackground => ActiveBg;
    public override Color ImageMarginGradientBegin => ActiveBg;
    public override Color ImageMarginGradientMiddle => ActiveBg;
    public override Color ImageMarginGradientEnd => ActiveBg;
    public override Color MenuBorder => IsLightTheme ? LightMenuBorderColor : MenuBorderColor;
    public override Color MenuItemBorder => Color.Transparent;
    public override Color MenuItemSelected => ActiveHover;
    public override Color MenuItemSelectedGradientBegin => ActiveHover;
    public override Color MenuItemSelectedGradientEnd => ActiveHover;
    public override Color MenuItemPressedGradientBegin => ActiveHover;
    public override Color MenuItemPressedGradientMiddle => ActiveHover;
    public override Color MenuItemPressedGradientEnd => ActiveHover;
    public override Color SeparatorDark => IsLightTheme ? LightSepColor : SepColor;
    public override Color SeparatorLight => Color.Transparent;
    public override Color CheckBackground => Color.Transparent;
    public override Color CheckSelectedBackground => Color.Transparent;
    public override Color CheckPressedBackground => Color.Transparent;
}

internal sealed class SquareDarkMenuRenderer : ToolStripProfessionalRenderer
{
    private readonly SquareDarkColorTable _table;

    public Color AccentColor { get; set; } = TrayIconRenderer.IceBlueAccent;

    public bool IsLightTheme
    {
        get => _table.IsLightTheme;
        set => _table.IsLightTheme = value;
    }

    public static readonly Color TextPrimary = Color.FromArgb(236, 238, 242); // #eceef2
    public static readonly Color TextDisabled = Color.FromArgb(104, 111, 126);

    public static readonly Color LightTextPrimary = Color.FromArgb(28, 27, 25); // #1c1b19
    public static readonly Color LightTextDisabled = Color.FromArgb(143, 136, 123);

    public Color CurrentBg => IsLightTheme ? SquareDarkColorTable.LightMenuBg : SquareDarkColorTable.MenuBg;
    public Color CurrentBorder => IsLightTheme ? SquareDarkColorTable.LightMenuBorderColor : SquareDarkColorTable.MenuBorderColor;
    public Color CurrentHover => IsLightTheme ? SquareDarkColorTable.LightHoverBg : SquareDarkColorTable.HoverBg;
    public Color CurrentSep => IsLightTheme ? SquareDarkColorTable.LightSepColor : SquareDarkColorTable.SepColor;
    public Color CurrentTextPrimary => IsLightTheme ? LightTextPrimary : TextPrimary;
    public Color CurrentTextDisabled => IsLightTheme ? LightTextDisabled : TextDisabled;

    public SquareDarkMenuRenderer()
        : this(new SquareDarkColorTable())
    {
    }

    private SquareDarkMenuRenderer(SquareDarkColorTable table)
        : base(table)
    {
        _table = table;
        RoundedEdges = false;
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var brush = new SolidBrush(CurrentBg);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        Rectangle rect = new(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        using var pen = new Pen(CurrentBorder, 1f);
        e.Graphics.DrawRectangle(pen, rect);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        Rectangle bounds = new(1, 0, e.Item.Width - 2, e.Item.Height);
        if (e.Item.Selected && e.Item.Enabled)
        {
            using var hoverBrush = new SolidBrush(CurrentHover);
            e.Graphics.FillRectangle(hoverBrush, bounds);

            using var accentBrush = new SolidBrush(AccentColor);
            e.Graphics.FillRectangle(accentBrush, new Rectangle(1, 3, 2, e.Item.Height - 6));
        }
        else
        {
            using var bgBrush = new SolidBrush(CurrentBg);
            e.Graphics.FillRectangle(bgBrush, bounds);
        }
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        bool isChecked = e.Item is ToolStripMenuItem mi && mi.Checked;
        e.TextColor = !e.Item.Enabled
            ? CurrentTextDisabled
            : (isChecked ? AccentColor : CurrentTextPrimary);
        base.OnRenderItemText(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        // Square 6x6 solid accent dot instead of rounded checkmark
        int size = 6;
        int x = e.ImageRectangle.Left + (e.ImageRectangle.Width - size) / 2;
        int y = (e.Item.Height - size) / 2;
        using var brush = new SolidBrush(AccentColor);
        e.Graphics.FillRectangle(brush, new Rectangle(x, y, size, size));
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        int y = e.Item.Height / 2;
        using var pen = new Pen(CurrentSep, 1f);
        e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item?.Enabled == true ? CurrentTextPrimary : CurrentTextDisabled;
        base.OnRenderArrow(e);
    }
}

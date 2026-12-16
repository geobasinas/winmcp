namespace WinMcp.Automation;

public static class ControlTypes
{
    public const int Button = 50000, Calendar = 50001, CheckBox = 50002, ComboBox = 50003, Edit = 50004, Hyperlink = 50005, Image = 50006,
        ListItem = 50007, List = 50008, Menu = 50009, MenuBar = 50010, MenuItem = 50011, ProgressBar = 50012, RadioButton = 50013,
        ScrollBar = 50014, Slider = 50015, Spinner = 50016, StatusBar = 50017, Tab = 50018, TabItem = 50019, Text = 50020, ToolBar = 50021,
        ToolTip = 50022, Tree = 50023, TreeItem = 50024, Custom = 50025, Group = 50026, Thumb = 50027, DataGrid = 50028, DataItem = 50029,
        Document = 50030, SplitButton = 50031, Window = 50032, Pane = 50033, Header = 50034, HeaderItem = 50035, Table = 50036,
        TitleBar = 50037, Separator = 50038, SemanticZoom = 50039, AppBar = 50040;
}

public static class Roles
{
    private static readonly Dictionary<int, string> Map = new()
    {
        [ControlTypes.Button] = "button", [ControlTypes.Calendar] = "calendar", [ControlTypes.CheckBox] = "checkbox",
        [ControlTypes.ComboBox] = "combobox", [ControlTypes.Edit] = "edit", [ControlTypes.Hyperlink] = "link", [ControlTypes.Image] = "image",
        [ControlTypes.ListItem] = "item", [ControlTypes.List] = "list", [ControlTypes.Menu] = "menu", [ControlTypes.MenuBar] = "menubar",
        [ControlTypes.MenuItem] = "menuitem", [ControlTypes.ProgressBar] = "progress", [ControlTypes.RadioButton] = "radio",
        [ControlTypes.ScrollBar] = "scrollbar", [ControlTypes.Slider] = "slider", [ControlTypes.Spinner] = "spinner",
        [ControlTypes.StatusBar] = "statusbar", [ControlTypes.Tab] = "tabs", [ControlTypes.TabItem] = "tab", [ControlTypes.Text] = "text",
        [ControlTypes.ToolBar] = "toolbar", [ControlTypes.ToolTip] = "tooltip", [ControlTypes.Tree] = "tree", [ControlTypes.TreeItem] = "treeitem",
        [ControlTypes.Custom] = "custom", [ControlTypes.Group] = "group", [ControlTypes.Thumb] = "thumb", [ControlTypes.DataGrid] = "grid",
        [ControlTypes.DataItem] = "row", [ControlTypes.Document] = "document", [ControlTypes.SplitButton] = "splitbutton",
        [ControlTypes.Window] = "window", [ControlTypes.Pane] = "pane", [ControlTypes.Header] = "header", [ControlTypes.HeaderItem] = "headeritem",
        [ControlTypes.Table] = "table", [ControlTypes.TitleBar] = "titlebar", [ControlTypes.Separator] = "separator",
        [ControlTypes.SemanticZoom] = "zoom", [ControlTypes.AppBar] = "appbar",
    };

    private static readonly Dictionary<string, int> Reverse = BuildReverse();

    private static Dictionary<string, int> BuildReverse()
    {
        var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in Map) d[kv.Value] = kv.Key;
        d["textbox"] = ControlTypes.Edit; d["input"] = ControlTypes.Edit; d["hyperlink"] = ControlTypes.Hyperlink;
        d["listitem"] = ControlTypes.ListItem; d["check"] = ControlTypes.CheckBox; d["radiobutton"] = ControlTypes.RadioButton;
        d["tabitem"] = ControlTypes.TabItem; d["dataitem"] = ControlTypes.DataItem; d["heading"] = ControlTypes.Text; d["combo"] = ControlTypes.ComboBox;
        return d;
    }

    public static string Of(RawNode n)
    {
        if (n.HeadingLevel is > 0 and < 10) return "h" + n.HeadingLevel;
        return Of(n.ControlType);
    }

    public static bool TryParse(string role, out int controlType)
    {
        role = role.Trim().ToLowerInvariant();
        foreach (var kv in Map) if (kv.Value == role) { controlType = kv.Key; return true; }
        controlType = 0;
        return false;
    }

    public static string Of(int controlType) => Map.TryGetValue(controlType, out var r) ? r : "element";

    public static int? ControlTypeOf(string role) => Reverse.TryGetValue(role.Trim(), out var ct) ? ct : null;

    /// <summary>Maps MSAA ROLE_SYSTEM_* to the closest UIA control type.</summary>
    public static int FromMsaaRole(int role, bool editable) => role switch
    {
        0x02 => ControlTypes.MenuBar, 0x09 => ControlTypes.Window, 0x0A => ControlTypes.Pane, 0x0B => ControlTypes.Menu,
        0x0C => ControlTypes.MenuItem, 0x0D => ControlTypes.ToolTip, 0x0F => ControlTypes.Document, 0x10 => ControlTypes.Pane,
        0x11 => ControlTypes.Group, 0x14 => ControlTypes.Group, 0x15 => ControlTypes.Separator, 0x16 => ControlTypes.ToolBar,
        0x17 => ControlTypes.StatusBar, 0x18 => ControlTypes.Table, 0x19 => ControlTypes.HeaderItem, 0x1A => ControlTypes.HeaderItem,
        0x1B => ControlTypes.DataItem, 0x1C => ControlTypes.DataItem, 0x1D => ControlTypes.Custom, 0x1E => ControlTypes.Hyperlink,
        0x21 => ControlTypes.List, 0x22 => ControlTypes.ListItem, 0x23 => ControlTypes.Tree, 0x24 => ControlTypes.TreeItem,
        0x25 => ControlTypes.TabItem, 0x26 => ControlTypes.Custom, 0x28 => ControlTypes.Image, 0x29 => ControlTypes.Text,
        0x2A => editable ? ControlTypes.Edit : ControlTypes.Text, 0x2B => ControlTypes.Button, 0x2C => ControlTypes.CheckBox,
        0x2D => ControlTypes.RadioButton, 0x2E => ControlTypes.ComboBox, 0x30 => ControlTypes.ProgressBar, 0x33 => ControlTypes.Slider,
        0x34 => ControlTypes.Spinner, 0x38 => ControlTypes.SplitButton, 0x39 => ControlTypes.Button, 0x3C => ControlTypes.Tab,
        0x3E => ControlTypes.Button, 0x03 => ControlTypes.ScrollBar, 0x04 => ControlTypes.Thumb, 0x12 => ControlTypes.Pane,
        _ => ControlTypes.Custom,
    };
}

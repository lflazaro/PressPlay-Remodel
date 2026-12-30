using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PressPlay.Common;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Media;
using PressPlay.Models;
using PressPlay.Rendering;
using PressPlay.Themes;

namespace PressPlay.Views;

/// <summary>
/// Free drawing of titles over the picture they will have behind. The result goes to the timeline as one more graphic,
/// which can be opened here again at any time.
/// </summary>
public sealed class TitleEditor : ChromeWindow
{
    private readonly EditorSession _session;
    private readonly TitleDesk _desk;
    private readonly TitleCanvas _canvas;
    private readonly PropertyRows _rows;
    private readonly ContentControl _properties = new() { Focusable = false };
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Extended, BorderThickness = new Thickness(0) };
    private readonly TileGrid _tiles = new() { Margin = new Thickness(0, 4, 6, 0) };
    private readonly FrameworkElement _pieces, _designs;
    private readonly RadioButton _piecesTab, _designsTab;
    private readonly Button _undo, _redo;
    private readonly List<Button> _needSelection = new(), _needThree = new();
    private readonly bool _isNew;
    private TextBox? _words;
    private bool _isFilling;

    private static readonly List<string> FontNames = System.Windows.Media.Fonts.SystemFontFamilies.Select(f => f.Source).Order(StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>What was drawn, if it was accepted.</summary>
    public TitleDesign? Result { get; private set; }

    /// <param name="existing">The design to change, or null for a new one.</param>
    public TitleEditor(EditorSession session, TitleDesign? existing)
    {
        _session = session;
        _isNew = existing is null;
        (Title, Width, Height, MinWidth, MinHeight, WindowStartupLocation, IsDialog) = ("Title editor", 1320, 790, 1020, 600, WindowStartupLocation.CenterOwner, true);
        var (width, height) = TitleTemplates.SizeFor(session.Project.AspectRatio);
        _desk = new TitleDesk(existing ?? new TitleDesign { Width = width, Height = height });
        _canvas = new TitleCanvas(_desk, session.Frames);
        _rows = new PropertyRows(_desk);

        // ── On the left, what there is to draw with ─────────────────────────
        Button Adder(string name, IconKind icon, Action add) => Ui.Button(name, add, icon, null).With(b => (b.HorizontalContentAlignment, b.Margin, b.Padding) = (HorizontalAlignment.Left, new Thickness(0, 0, 6, 6), new Thickness(9, 4, 6, 4)));
        var adders = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 6) };
        foreach (var button in new[]
        {
            Adder("Text", IconKind.Text, AddText), Adder("Rectangle", IconKind.Rectangle, () => AddShape(TitleLayerKind.Rectangle, 520, 220)), Adder("Ellipse", IconKind.Ellipse, () => AddShape(TitleLayerKind.Ellipse, 300, 300)),
            Adder("Line", IconKind.Line, () => AddShape(TitleLayerKind.Rectangle, 520, 6, "Line")), Adder("Shade", IconKind.Sun, AddShade), Adder("Picture…", IconKind.Image, () => AddPicture())
        }) adders.Children.Add(button);
        _list.SelectionChanged += (_, _) => TakeSelection();
        AutomationProperties.SetName(_list, "Layers");
        _pieces = new DockPanel { Children = { DockTop(adders), DockTop(Ui.Text("Layers", "Small", margin: new Thickness(2, 4, 0, 4))), _list } };
        _designs = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _tiles, Visibility = Visibility.Collapsed };
        (_piecesTab, _designsTab) = (Tab("Layers"), Tab("Designs"));
        _piecesTab.Checked += (_, _) => ShowTab(false);
        _designsTab.Checked += (_, _) => ShowTab(true);
        var left = new DockPanel { Margin = new Thickness(14, 12, 0, 0), Children = { DockTop(new Border { Style = Ui.Style("SegmentBar"), Margin = new Thickness(0, 0, 12, 10), Child = new UniformGrid { Rows = 1, Children = { _piecesTab, _designsTab } } }), new Grid { Children = { _pieces, _designs } } } };

        // ── In the middle, the drawing ──────────────────────────────────────
        Button Tool(IconKind icon, string tip, Action action, List<Button>? needs = null)
        {
            var button = Ui.Button(null, action, icon, "Tool", tip);
            button.Focusable = false;
            needs?.Add(button);
            return button;
        }
        FrameworkElement Gap() => new Groove { IsVertical = true, Height = 22, Margin = new Thickness(5, 0, 5, 0) };
        (_undo, _redo) = (Tool(IconKind.Undo, "Undo  (Ctrl+Z)", _desk.Undo), Tool(IconKind.Redo, "Redo  (Ctrl+Y)", _desk.Redo));
        var limits = Ui.Toggle(IconKind.SafeAreas, "Safe margins", true, v => _canvas.ShowsLimits = v, "ToolToggle");
        limits.Focusable = false;
        var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var piece in new[]
        {
            _undo, _redo, Gap(),
            Tool(IconKind.AlignLeft, "Align left", () => _desk.Align(0, null), _needSelection), Tool(IconKind.AlignCenter, "Align centre", () => _desk.Align(0.5, null), _needSelection), Tool(IconKind.AlignRight, "Align right", () => _desk.Align(1, null), _needSelection),
            Tool(IconKind.AlignTop, "Align top", () => _desk.Align(null, 0), _needSelection), Tool(IconKind.AlignMiddle, "Align middle", () => _desk.Align(null, 0.5), _needSelection), Tool(IconKind.AlignBottom, "Align bottom", () => _desk.Align(null, 1), _needSelection),
            Tool(IconKind.SpreadAcross, "Distribute across", () => _desk.Distribute(false), _needThree), Tool(IconKind.SpreadDown, "Distribute down", () => _desk.Distribute(true), _needThree), Gap(),
            Tool(IconKind.BringForward, "Bring forward  (Ctrl+↑)", () => _desk.Raise(1), _needSelection), Tool(IconKind.SendBackward, "Send backward  (Ctrl+↓)", () => _desk.Raise(-1), _needSelection),
            Tool(IconKind.Duplicate, "Duplicate  (Ctrl+D)", _desk.Duplicate, _needSelection), Tool(IconKind.Trash, "Delete  (Del)", _desk.Delete, _needSelection), Gap(), limits
        }) tools.Children.Add(piece);
        var middle = new DockPanel { Margin = new Thickness(12, 10, 12, 0), Children = { DockTop(tools.Margin(0, 0, 0, 8)), new Plate { Kind = PlateKind.Well, CornerRadius = new CornerRadius(4), Padding = new Thickness(2, 2, 2, 3), Child = _canvas } } };

        // ── On the right, the piece that is selected ────────────────────────
        var right = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _properties, Padding = new Thickness(2, 14, 12, 14), Focusable = false };

        var body = Ui.Columns("236,*,300", left, middle, right);
        var files = Ui.Button("Files", ShowFiles, IconKind.ChevronUp, null, "Save, open or export the design");
        var accept = Ui.Button(_isNew ? "Add to story" : "Apply", Accept, style: "Primary", tip: "Ctrl+Enter");
        Content = Dialogs.Dialogs.Page(body, Ui.Row(files), Ui.Button("Cancel", Close), accept);

        _canvas.TextRequested += FocusWords;
        _canvas.MouseRightButtonUp += (_, _) => ShowMenu();
        _desk.Changed += Update;
        _desk.Rearranged += Rebuild;
        TitleLibrary.Changed += ShowDesigns;
        Closed += (_, _) => TitleLibrary.Changed -= ShowDesigns;
        (_isNew ? _designsTab : _piecesTab).IsChecked = true;
        Rebuild();
        Loaded += (_, _) =>
        {
            ShowDesigns();
            _canvas.Focus();
        };
    }

    /// <summary>What the story has behind at that moment.</summary>
    public ImageSource? Backdrop { get => _canvas.Backdrop; set => _canvas.Backdrop = value; }

    private static T DockTop<T>(T element) where T : UIElement
    {
        DockPanel.SetDock(element, Dock.Top);
        return element;
    }

    private static RadioButton Tab(string name) => new() { Style = Ui.Style("Segment"), GroupName = "TitleEditor", Content = name, Focusable = false };

    private void ShowTab(bool isDesigns) => (_pieces.Visibility, _designs.Visibility) = (isDesigns ? Visibility.Collapsed : Visibility.Visible, isDesigns ? Visibility.Visible : Visibility.Collapsed);

    // ── Adding ──────────────────────────────────────────────────────────────

    private BrandKit Brand => _session.Project.Brand;

    private void Add(TitleLayer layer, double width, double height)
    {
        (layer.Width, layer.Height) = (width, height);
        (layer.X, layer.Y) = ((_desk.Design.Width - width) / 2, (_desk.Design.Height - height) / 2);
        _desk.Add(layer);
        _piecesTab.IsChecked = true;
        _canvas.Focus();
    }

    private void AddText()
    {
        Add(new TitleLayer { Kind = TitleLayerKind.Text, Text = "Text", Font = Brand.HeadingFont, IsBold = true, Size = 84, LineHeight = 1.1 }, Math.Min(900, _desk.Design.Width * 0.8), 100);
        FocusWords();
    }

    private void AddShape(TitleLayerKind kind, double width, double height, string name = "") => Add(new TitleLayer { Kind = kind, Name = name, Fill = name.Length > 0 ? Colors.White : Brand.AccentColor }, width, height);

    /// <summary>Darkens the lower half, so white letters can be read over any picture.</summary>
    private void AddShade()
    {
        var d = _desk.Design;
        d.Layers.Insert(0, new TitleLayer { Name = "Shade", Kind = TitleLayerKind.Rectangle, X = 0, Y = d.Height * 0.45, Width = d.Width, Height = d.Height * 0.55, Fill = Color.FromArgb(0, 0, 0, 0), FillEnd = Color.FromArgb(0xD0, 0, 0, 0), FillAngle = 90 });
        _desk.Select(d.Layers[0]);
        _desk.CommitEdit("Add shade");
        _piecesTab.IsChecked = true;
    }

    private void AddPicture(TitleLayer? existing = null)
    {
        var dialog = new OpenFileDialog { Filter = $"Pictures|{string.Join(";", FileFormats.Image.Select(e => "*" + e))}|All files|*.*", Title = "Picture" };
        if (dialog.ShowDialog(this) == true) UsePicture(dialog.FileName, existing);
    }

    private void UsePicture(string file, TitleLayer? existing)
    {
        double aspect;
        try
        {
            using var picture = StillImages.Load(file);
            aspect = (double)picture.Width / picture.Height;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException or FileFormatException or System.Runtime.InteropServices.COMException)
        {
            Dialogs.Dialogs.Tell(this, "Can't open the picture", ex.Message, IconKind.Warning);
            return;
        }
        if (existing is not null)
        {
            existing.ImagePath = file;
            // Round portraits stay round.
            if (existing.Corner < Math.Min(existing.Width, existing.Height) / 2 - 1) existing.Height = existing.Width / aspect;
            _desk.CommitEdit("Picture");
            return;
        }
        double height = Math.Min(_desk.Design.Height * 0.5, _desk.Design.Width * 0.6 / aspect);
        Add(new TitleLayer { Kind = TitleLayerKind.Image, ImagePath = file }, height * aspect, height);
    }

    // ── The list ────────────────────────────────────────────────────────────

    private void Rebuild()
    {
        FillList();
        ShowProperties();
        Update();
    }

    private void Update()
    {
        (_undo.IsEnabled, _redo.IsEnabled) = (_desk.CanUndo, _desk.CanRedo);
        foreach (var button in _needSelection) button.IsEnabled = _desk.Selection.Count > 0;
        foreach (var button in _needThree) button.IsEnabled = _desk.Selection.Count > 2;
        _rows.Refresh();
        foreach (ListBoxItem item in _list.Items) if (item.Tag is TitleLayer layer && item.Content is Grid grid) grid.Children.OfType<TextBlock>().First().Text = layer.Label;
    }

    private static IconKind IconOf(TitleLayer layer) => layer.Kind switch
    {
        TitleLayerKind.Text => IconKind.Text, TitleLayerKind.Ellipse => IconKind.Ellipse, TitleLayerKind.Image => IconKind.Image,
        _ => layer.Height < 14 || layer.Width < 14 ? IconKind.Line : IconKind.Rectangle
    };

    private void FillList()
    {
        _isFilling = true;
        _list.Items.Clear();
        foreach (var layer in _desk.Design.Layers.AsEnumerable().Reverse())
        {
            var name = Ui.Text(layer.Label, brush: layer.IsHidden ? Palette.TextFaint : null);
            (name.TextTrimming, name.VerticalAlignment) = (TextTrimming.CharacterEllipsis, VerticalAlignment.Center);
            var line = Ui.Columns("Auto,*,Auto,Auto", Ui.Icon(IconOf(layer), 16, layer.IsHidden ? Palette.TextFaint : Palette.TextSoft, new Thickness(0, 0, 8, 0)), name,
                Ui.Button(null, () => Flip(layer, l => l.IsLocked = !l.IsLocked, "Lock"), layer.IsLocked ? IconKind.Lock : IconKind.LockOpen, "SmallTool", layer.IsLocked ? "Unlock" : "Lock").With(b => b.Opacity = layer.IsLocked ? 1 : 0.35),
                Ui.Button(null, () => Flip(layer, l => l.IsHidden = !l.IsHidden, "Hide"), layer.IsHidden ? IconKind.EyeOff : IconKind.Eye, "SmallTool", layer.IsHidden ? "Show it" : "Hide it").With(b => b.Opacity = layer.IsHidden ? 1 : 0.6));
            var item = new ListBoxItem { Content = line, Tag = layer, IsSelected = _desk.Selection.Contains(layer), Padding = new Thickness(8, 2, 2, 2) };
            AutomationProperties.SetName(item, layer.Label);
            item.MouseDoubleClick += (_, _) =>
            {
                if (layer.Kind == TitleLayerKind.Text) FocusWords();
            };
            _list.Items.Add(item);
        }
        _isFilling = false;
    }

    private void Flip(TitleLayer layer, Action<TitleLayer> change, string name)
    {
        change(layer);
        _desk.CommitEdit(name);
    }

    private void TakeSelection()
    {
        if (_isFilling)
            return;
        var wanted = _list.SelectedItems.Cast<ListBoxItem>().Select(i => (TitleLayer)i.Tag).ToList();
        _isFilling = true;
        _desk.Rearranged -= Rebuild;
        _desk.Select(null);
        foreach (var layer in wanted) _desk.Select(layer, adds: true);
        _desk.Rearranged += Rebuild;
        _isFilling = false;
        ShowProperties();
        Update();
    }

    // ── Properties ──────────────────────────────────────────────────────────

    private Color[] Suggestions => new[] { Brand.PrimaryColor, Brand.AccentColor, Brand.TextColor, Colors.White, Colors.Black };

    private void Each(Action<TitleLayer> change)
    {
        foreach (var layer in _desk.Selection) change(layer);
    }

    private void ShowProperties()
    {
        _rows.Clear();
        _words = null;
        if (_desk.Primary is not { } p)
        {
            _properties.Content = Ui.Column(10, Ui.Text("Nothing selected", "PanelTitle"), Ui.Text(_desk.Design.Layers.Count == 0 ? "Pick a design on the left, or add a layer." : "Click a layer to edit it.", "Label", wraps: true),
                Ui.Text("Shift keeps proportions · Alt turns snapping off", "Small", wraps: true));
            return;
        }
        var kinds = _desk.Selection.Select(l => l.Kind).Distinct().ToList();
        bool isText = kinds.All(k => k == TitleLayerKind.Text), isImage = kinds.All(k => k == TitleLayerKind.Image), isSingle = _desk.Selection.Count == 1;
        var rows = new List<UIElement?>();
        void Title(string text) => rows.Add(Ui.Text(text, "Subtitle", margin: new Thickness(0, rows.Count == 0 ? 0 : 12, 0, 0)));
        FrameworkElement Number(string name, Func<TitleLayer, double> get, Action<TitleLayer, double> set, double min, double max, double usual, string suffix = "", int decimals = 0) =>
            _rows.Number(new NumberRow(name, () => get(p), v => Each(l => set(l, v)), min, max, usual) { Suffix = suffix, Decimals = decimals });

        Title(isSingle ? p.Kind switch { TitleLayerKind.Text => "Text", TitleLayerKind.Image => "Picture", TitleLayerKind.Ellipse => "Ellipse", _ => IconOf(p) == IconKind.Line ? "Line" : "Rectangle" } : $"{_desk.Selection.Count} pieces");
        if (isText)
        {
            if (isSingle)
            {
                _words = _rows.Text(() => p.Text, v => p.Text = v, "Text", "Text", isParagraph: true);
                _words.MinHeight = 64;
                rows.Add(_words);
            }
            rows.Add(_rows.Choice("Font", FontNames, f => f, () => p.Font, v => Each(l => l.Font = v)));
            rows.Add(Number("Size", l => l.Size, (l, v) => l.Size = v, 10, 400, 84));
            ToggleButton Letter(IconKind icon, string tip, Func<bool> get, Action<bool> set)
            {
                var button = Ui.Toggle(icon, tip, get(), v =>
                {
                    set(v);
                    _desk.Commit(tip);
                }, "ToolToggle");
                _rows.Follow(() => button.IsChecked = get());
                return button;
            }
            rows.Add(_rows.Labelled("Style", Ui.Row(Letter(IconKind.Bold, "Bold", () => p.IsBold, v => Each(l => l.IsBold = v)), Letter(IconKind.Italic, "Italic", () => p.IsItalic, v => Each(l => l.IsItalic = v)))));
            rows.Add(_rows.Segments("Align", new[] { (TextSide.Left, "", IconKind.TextLeft, "Left"), (TextSide.Center, "", IconKind.TextCenter, "Centred"), (TextSide.Right, "", IconKind.TextRight, "Right") }, () => p.Side, v => Each(l => l.Side = v), "Alignment"));
            rows.Add(Number("Line height", l => l.LineHeight * 100, (l, v) => l.LineHeight = v / 100, 70, 220, 115, " %"));
            rows.Add(Number("Tracking", l => l.Spacing, (l, v) => l.Spacing = v, -6, 40, 0));
        }
        if (isImage)
            rows.Add(Ui.Columns("*,Auto", Ui.Text(p.ImagePath.Length == 0 ? "No picture yet" : Path.GetFileName(p.ImagePath), "Label").With(t => (t.TextTrimming, t.VerticalAlignment) = (TextTrimming.CharacterEllipsis, VerticalAlignment.Center)), Ui.Button("Choose…", () => AddPicture(p), IconKind.Image)));

        if (!isImage)
        {
            Title("Colour");
            rows.Add(_rows.Colour("Colour", () => p.Fill, v => Each(l => l.Fill = v ?? Colors.White), () => Colors.White, "", Suggestions, hasOpacity: true));
            rows.Add(_rows.Colour("Gradient to", () => p.FillEnd, v => Each(l => l.FillEnd = v), () => p.Fill, "none", Suggestions, hasOpacity: true));
            rows.Add(Only(() => p.FillEnd is not null, Number("Direction", l => l.FillAngle, (l, v) => l.FillAngle = v, 0, 360, 90, "°")));
        }
        Title("Outline and shadow");
        rows.Add(_rows.Colour("Outline", () => p.Outline, v => Each(l => l.Outline = v), () => Colors.Transparent, "none", Suggestions, hasOpacity: true));
        rows.Add(Only(() => p.Outline is not null, Number("Thickness", l => l.OutlineWidth, (l, v) => l.OutlineWidth = v, 1, 60, 4)));
        if (kinds.All(k => k is TitleLayerKind.Rectangle or TitleLayerKind.Image)) rows.Add(Number("Corner radius", l => Math.Min(l.Corner, Math.Min(l.Width, l.Height) / 2), (l, v) => l.Corner = v, 0, 400, 0));
        rows.Add(_rows.Colour("Shadow", () => p.Shadow, v => Each(l => l.Shadow = v), () => Colors.Transparent, "none", new[] { Color.FromArgb(0x90, 0, 0, 0), Colors.Black, Brand.PrimaryColor }, hasOpacity: true));
        rows.Add(Only(() => p.Shadow is not null, Ui.Column(8, Number("Softness", l => l.ShadowBlur, (l, v) => l.ShadowBlur = v, 0, 120, 8), Number("Across", l => l.ShadowX, (l, v) => l.ShadowX = v, -80, 80, 4), Number("Down", l => l.ShadowY, (l, v) => l.ShadowY = v, -80, 80, 4))));

        Title("Place");
        rows.Add(Number("Opacity", l => l.Opacity * 100, (l, v) => l.Opacity = v / 100, 0, 100, 100, " %"));
        if (isSingle)
        {
            var d = _desk.Design;
            rows.Add(Number("Rotation", l => l.Rotation, (l, v) => l.Rotation = v, -180, 180, 0, "°", 1));
            rows.Add(Number("Left", l => l.X, (l, v) => l.X = v, -d.Width, d.Width, 0));
            rows.Add(Number("Top", l => l.Y, (l, v) => l.Y = v, -d.Height, d.Height, 0));
            rows.Add(Number("Width", l => l.Width, (l, v) => l.Width = v, 4, d.Width * 1.5, 400));
            if (!isText) rows.Add(Number("Height", l => l.Height, (l, v) => l.Height = v, 2, d.Height * 1.5, 100));
        }
        _properties.Content = Ui.Column(8, rows.ToArray());
    }

    /// <summary>A row that is only there when it does something.</summary>
    private FrameworkElement Only(Func<bool> when, FrameworkElement row)
    {
        var holder = new ContentControl { Content = row, Focusable = false };
        _rows.Follow(() => holder.Visibility = when() ? Visibility.Visible : Visibility.Collapsed);
        return holder;
    }

    private void FocusWords()
    {
        Dispatcher.BeginInvoke(() =>
        {
            _words?.Focus();
            _words?.SelectAll();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    // ── Designs to start from ───────────────────────────────────────────────

    private void ShowDesigns()
    {
        _tiles.Children.Clear();
        _tiles.Aspect = _session.Project.AspectRatio;
        var own = TitleLibrary.Load();
        foreach (var (template, isOwn) in own.Select(t => (t, true)).Concat(TitleTemplates.For(Brand, _session.Project.AspectRatio).Select(t => (t, false))))
        {
            var tile = new Tile(template.Name, isOwn ? "Right-click to delete" : null);
            tile.Picture = PictureOf(template.Design);
            tile.Clicked += () => Use(template);
            if (isOwn)
            {
                var menu = new ContextMenu();
                var delete = new MenuItem { Header = "Delete design" };
                Look.SetIcon(delete, IconKind.Trash);
                delete.Click += (_, _) =>
                {
                    if (Dialogs.Dialogs.Ask(this, $"Delete “{template.Name}”?", "Graphics already placed don't change.", IconKind.Trash, "Delete", "Keep") == 0) TitleLibrary.Delete(template.Name);
                };
                menu.Items.Add(delete);
                tile.ContextMenu = menu;
            }
            _tiles.Children.Add(tile);
        }
    }

    private BitmapSource PictureOf(TitleDesign design) => PictureOf(design, _session.Frames, _session.Project.AspectRatio, 220);

    /// <summary>A design over something like a picture, for the lists.</summary>
    internal static BitmapSource PictureOf(TitleDesign design, FrameSource images, double aspect, int width)
    {
        int height = Math.Max(2, (int)Math.Round(width / aspect));
        using var picture = TitleLibrary.Draw(design, images, width, height);
        var over = ThumbnailService.ToBitmap(picture);
        var visual = new DrawingVisual();
        using (var c = visual.RenderOpen())
        {
            c.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x7B, 0x8A, 0x99), Color.FromRgb(0x3C, 0x46, 0x52), 90), null, new Rect(0, 0, width, height));
            c.DrawImage(over, new Rect(0, 0, width, height));
        }
        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        return target;
    }

    private void Use(TitleTemplate template)
    {
        _desk.Use(template.Design, template.Name);
        if (_desk.Design.Layers.Count > 0) _piecesTab.IsChecked = true;
        _canvas.Focus();
    }

    // ── Files ───────────────────────────────────────────────────────────────

    private void ShowFiles(Button button)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Top };
        void Item(string text, IconKind icon, Action action, bool isEnabled = true)
        {
            var item = new MenuItem { Header = text, IsEnabled = isEnabled };
            Look.SetIcon(item, icon);
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        bool hasSomething = _desk.Design.Layers.Count > 0;
        Item("Save as design…", IconKind.Save, Keep, hasSomething);
        Item("Import design…", IconKind.Open, OpenFile);
        Item("Export design…", IconKind.SaveAs, SaveFile, hasSomething);
        menu.Items.Add(new Separator());
        Item("Export as PNG…", IconKind.Image, SavePicture, hasSomething);
        menu.IsOpen = true;
    }

    private void Keep()
    {
        if (Dialogs.Dialogs.AskText(this, "Save design", "Its name", _desk.Design.Words.Split('\n')[0], "Keep it") is not { Length: > 0 } name)
            return;
        name = MainWindow.SafeName(name);
        if (TitleLibrary.Has(name) && Dialogs.Dialogs.Ask(this, $"“{name}” already exists", "", IconKind.Warning, "Replace", "Cancel") != 0)
            return;
        Try("Can't save the design", () => TitleLibrary.Save(name, _desk.Design));
    }

    private void OpenFile()
    {
        var dialog = new OpenFileDialog { Filter = "Titles|*.pptitle;*.json|All files|*.*", Title = "Open a design" };
        if (dialog.ShowDialog(this) == true) Try("Can't open the file", () => _desk.Use(TitleLibrary.Read(dialog.FileName), "Open a design"));
        if (_desk.Design.Layers.Count > 0) _piecesTab.IsChecked = true;
    }

    private void SaveFile()
    {
        var dialog = new SaveFileDialog { Filter = "Title|*.pptitle", DefaultExt = TitleLibrary.Extension, FileName = MainWindow.SafeName(_desk.Design.Words.Split('\n')[0] is { Length: > 0 } words ? words : "Title") };
        if (dialog.ShowDialog(this) == true) Try("Can't save there", () => TitleLibrary.Write(dialog.FileName, _desk.Design));
    }

    private void SavePicture()
    {
        var dialog = new SaveFileDialog { Filter = "PNG with transparency|*.png", DefaultExt = ".png", FileName = MainWindow.SafeName(_desk.Design.Words.Split('\n')[0] is { Length: > 0 } words ? words : "Title") };
        if (dialog.ShowDialog(this) != true)
            return;
        Try("Can't save there", () => WritePicture(dialog.FileName));
    }

    internal void WritePicture(string file)
    {
        using var picture = TitleLibrary.Draw(_desk.Design, _session.Frames, _session.Project.Width, _session.Project.Height);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(ThumbnailService.ToBitmap(picture)) } };
        using var stream = File.Create(file);
        encoder.Save(stream);
    }

    private void Try(string failure, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            Dialogs.Dialogs.Tell(this, failure, ex.Message, IconKind.Warning);
        }
    }

    // ── Keyboard and closing ────────────────────────────────────────────────

    private void ShowMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _canvas };
        void Item(string text, IconKind icon, string keys, Action action, bool isEnabled)
        {
            var item = new MenuItem { Header = text, InputGestureText = keys, IsEnabled = isEnabled };
            Look.SetIcon(item, icon);
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        bool any = _desk.Selection.Count > 0;
        Item("Copy", IconKind.Copy, "Ctrl+C", _desk.Copy, any);
        Item("Paste", IconKind.Paste, "Ctrl+V", _desk.Paste, _desk.CanPaste);
        Item("Duplicate", IconKind.Duplicate, "Ctrl+D", _desk.Duplicate, any);
        menu.Items.Add(new Separator());
        Item("Bring forward", IconKind.BringForward, "Ctrl+↑", () => _desk.Raise(1), any);
        Item("Send backward", IconKind.SendBackward, "Ctrl+↓", () => _desk.Raise(-1), any);
        menu.Items.Add(new Separator());
        Item("Delete", IconKind.Trash, "Del", _desk.Delete, any);
        menu.IsOpen = true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled)
            return;
        bool isCtrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control), isShift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (isCtrl && e.Key == Key.Enter)
        {
            e.Handled = true;
            Accept();
            return;
        }
        // In a field the keys are for writing.
        if (Keyboard.FocusedElement is TextBox)
        {
            if (e.Key != Key.Escape)
                return;
            e.Handled = true;
            _canvas.Focus();
            return;
        }
        if (Keyboard.FocusedElement is ComboBox or ComboBoxItem or MenuItem)
            return;
        double step = isShift ? 10 : 1;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Z when isCtrl && isShift: _desk.Redo(); break;
            case Key.Z when isCtrl: _desk.Undo(); break;
            case Key.Y when isCtrl: _desk.Redo(); break;
            case Key.A when isCtrl: _desk.SelectAll(); break;
            case Key.C when isCtrl: _desk.Copy(); break;
            case Key.X when isCtrl: _desk.Copy(); _desk.Delete(); break;
            case Key.V when isCtrl: _desk.Paste(); break;
            case Key.D when isCtrl: _desk.Duplicate(); break;
            case Key.Up when isCtrl: _desk.Raise(1); break;
            case Key.Down when isCtrl: _desk.Raise(-1); break;
            case Key.Delete or Key.Back: _desk.Delete(); break;
            case Key.Left or Key.Right or Key.Up or Key.Down when _desk.Selection.Count > 0:
                _desk.MoveBy(e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0, e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0);
                _desk.CommitSoon("Move");
                break;
            case Key.Escape:
                if (_desk.Selection.Count > 0) _desk.Select(null);
                else Close();
                break;
            default: e.Handled = false; break;
        }
    }

    private void Accept()
    {
        _desk.FinishTyping();
        if (_desk.Design.Layers.Count == 0)
        {
            Close();
            return;
        }
        Result = _desk.Design.Copy();
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        _desk.FinishTyping();
        if (e.Cancel || Result is not null || !_desk.IsChanged)
            return;
        e.Cancel = Dialogs.Dialogs.Ask(this, "Discard the design?", "Your changes will be lost.", IconKind.Warning, "Keep editing", "Leave") != 1;
    }
}

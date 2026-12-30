using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using PressPlay.Controls;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Views;

/// <summary>Graphics and captions.</summary>
public sealed partial class Inspector
{
    private UIElement ForGraphic(GraphicTrackItem item)
    {
        Head(GraphicNames.IconOf(item.Kind), Palette.Graphics, () => GraphicNames.NameOf(item.Kind), () => TimesOf(item), EnabledSwitch(item));
        var content = new List<UIElement?>();
        var (title, subtitle, kicker) = GraphicNames.FieldsOf(item.Kind);
        bool isLong = item.Kind is GraphicKind.Ticker or GraphicKind.BulletList or GraphicKind.Credits or GraphicKind.Quote or GraphicKind.Headline or GraphicKind.Title;
        // The words belong to one graphic; everything else may be changed in several at once.
        TextBox? Field(string? name, Func<string> get, Action<string> set, bool isParagraph = false) => name is null ? null : _rows.Text(get, set, name, name, isParagraph);
        var above = Field(kicker, () => item.Kicker, v => item.Kicker = v);
        var main = Field(title, () => item.Title, v => item.Title = v, isLong);
        var second = Field(subtitle, () => item.Subtitle, v => item.Subtitle = v);
        _mainText = main;
        if (kicker is not null) content.Add(_rows.Labelled(kicker, above!, isAbove: true));
        if (title is not null) content.Add(_rows.Labelled(title, main!, isAbove: true));
        if (subtitle is not null) content.Add(_rows.Labelled(subtitle, second!, isAbove: true));
        content.Add(SuggestionsFor(item));
        if (item.Kind == GraphicKind.Design) AddDesign(item, content);
        if (item.Kind == GraphicKind.Logo) content.Add(LogoRow(item));

        var brand = Project.Brand;
        var colours = new[] { brand.PrimaryColor, brand.AccentColor, brand.TextColor };
        return Page(
            Ui.Column(9, content.ToArray()),
            item.Kind == GraphicKind.Logo ? null
            : item.Kind == GraphicKind.Design ? Section("Style", true, null, _rows.Choice("Animation", Enum.GetValues<GraphicAnimation>(), NameOf, () => item.Animation, v => Each<GraphicTrackItem>(i => i.Animation = v), "Animation"))
            : Section("Style", true, null,
                _rows.Choice("Design", Enum.GetValues<GraphicStyle>(), NameOf, () => item.Style, v => Each<GraphicTrackItem>(i => i.Style = v)),
                _rows.Choice("Animation", Enum.GetValues<GraphicAnimation>(), NameOf, () => item.Animation, v => Each<GraphicTrackItem>(i => i.Animation = v), "Animation"),
                _rows.Choice("Position", Enum.GetValues<GraphicAnchor>(), NameOf, () => item.Anchor, v => Each<GraphicTrackItem>(i => i.Anchor = v), "Position"),
                _rows.Number(new NumberRow("Text size", () => item.TextScale * 100, v => Each<GraphicTrackItem>(i => i.TextScale = v / 100), 50, 200, 100) { Suffix = " %" }),
                _rows.Colour("Background", () => item.PrimaryColor, v => Each<GraphicTrackItem>(i => i.PrimaryColor = v), () => brand.PrimaryColor, "station's", colours),
                _rows.Colour("Accent", () => item.AccentColor, v => Each<GraphicTrackItem>(i => i.AccentColor = v), () => brand.AccentColor, "station's", colours),
                _rows.Colour("Text", () => item.TextColor, v => Each<GraphicTrackItem>(i => i.TextColor = v), () => brand.TextColor, "station's", colours)),
            Section("Time", true, null, LengthRow(item)),
            Section("Frame", false, Ui.Button(null, ResetPlace, IconKind.Reset, "SmallTool", "Reset"), PlaceRows(item).ToArray()));
    }

    /// <summary>The words of a free design can be corrected here, without opening the editor.</summary>
    private void AddDesign(GraphicTrackItem item, List<UIElement?> content)
    {
        foreach (var text in item.Design?.Texts.OrderBy(t => t.Y).ToList() ?? new List<TitleLayer>())
        {
            var id = text.Id;
            TitleLayer? Now() => item.Design?.Layers.FirstOrDefault(l => l.Id == id);
            var name = text.Name.Length > 0 ? text.Name : "Text";
            var box = _rows.Text(() => Now()?.Text ?? "", v => item.Design = item.Design?.With(d =>
            {
                if (d.Layers.FirstOrDefault(l => l.Id == id) is { } layer) (layer.Text, layer.Height) = (v, Rendering.TitlePainter.HeightOf(layer.With(v)));
            }), name, name, isParagraph: text.Text.Length > 40 || text.Text.Contains('\n'));
            _mainText ??= box;
            content.Add(_rows.Labelled(name, box, isAbove: true));
        }
        content.Add(Ui.Button("Edit in title editor", () => DesignRequested?.Invoke(item), IconKind.Palette));
    }

    /// <summary>The user wants to draw in a free design.</summary>
    public event Action<GraphicTrackItem>? DesignRequested;

    /// <summary>What can be written with one click.</summary>
    private UIElement? SuggestionsFor(GraphicTrackItem item)
    {
        var chips = new List<(string Text, Action Apply)>();
        switch (item.Kind)
        {
            case GraphicKind.LowerThird or GraphicKind.Quote:
                var people = Project.Clips.Where(c => c.Speaker.Length > 0).Select(c => (c.Speaker, Role: c.SpeakerRole)).ToList();
                if (Project.Story.Reporter.Length > 0) people.Add((Project.Story.Reporter, Role: "Reporter"));
                chips.AddRange(people.DistinctBy(p => p.Speaker.ToLowerInvariant()).Take(8).Select(p => (p.Speaker, (Action)(() =>
                {
                    if (item.Kind == GraphicKind.LowerThird) (item.Title, item.Subtitle) = (p.Speaker, p.Role);
                    else (item.Kicker, item.Subtitle) = (p.Speaker, p.Role);
                }))));
                break;
            case GraphicKind.Tag:
                chips.AddRange(new[] { "LIVE", "ARCHIVE", "EXCLUSIVE", "RECORDED EARLIER", "AMATEUR FOOTAGE", "RECONSTRUCTION" }.Select(t => (t, (Action)(() => item.Title = t))));
                break;
            case GraphicKind.Location:
                chips.AddRange(Project.Clips.Select(c => c.Location).Where(l => l.Length > 0).Distinct().Take(5).Select(l => (l, (Action)(() => item.Title = l))));
                chips.AddRange(new[] { "Today", "This morning", "Yesterday", DateTime.Today.ToString("d MMMM yyyy") }.Select(d => (d, (Action)(() => item.Subtitle = d))));
                break;
            case GraphicKind.SourceCredit:
                chips.AddRange(Project.Clips.Select(c => c.CreditText).Where(c => c.Length > 0).Distinct().Take(6).Select(c => (c, (Action)(() => item.Title = c))));
                break;
        }
        if (chips.Count == 0)
            return null;
        var panel = new WrapPanel();
        foreach (var (text, apply) in chips)
        {
            var chip = Ui.Button(text, () =>
            {
                apply();
                _session.Commit("Text of the graphic");
                _rows.Refresh();
            }, style: null);
            (chip.Height, chip.MinHeight, chip.Padding, chip.Margin, chip.FontSize) = (22, 22, new Thickness(8, 0, 8, 0), new Thickness(0, 0, 4, 4), 11.5);
            panel.Children.Add(chip);
        }
        return panel;
    }

    private UIElement LogoRow(GraphicTrackItem item)
    {
        var name = Remark("");
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        _rows.Follow(() => name.Text = item.ImagePath.Length > 0 ? Path.GetFileName(item.ImagePath) : Project.Brand.LogoPath.Length > 0 ? $"Station: {Path.GetFileName(Project.Brand.LogoPath)}" : "No logo yet");
        return Ui.Column(8, name, Ui.Row(Ui.Button("Browse…", () =>
        {
            var dialog = new OpenFileDialog { Filter = "Pictures|*.png;*.svg;*.jpg;*.jpeg;*.webp;*.bmp|All files|*.*", Title = "Logo" };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true)
                return;
            // The first logo is taken as the station's, so it is there next time.
            if (Project.Brand.LogoPath.Length == 0) Project.Brand.LogoPath = _session.Settings.Brand.LogoPath = dialog.FileName;
            else item.ImagePath = dialog.FileName;
            _session.Commit("Logo");
        }, IconKind.Image)), _rows.Choice("Position", Enum.GetValues<GraphicAnchor>(), NameOf, () => item.Anchor, v => Each<GraphicTrackItem>(i => i.Anchor = v)));
    }

    internal static string NameOf(GraphicStyle style) => style switch { GraphicStyle.Block => "Block", GraphicStyle.Line => "Line", GraphicStyle.Glass => "Glass", _ => "Two-tone" };
    private static string NameOf(GraphicAnimation animation) => animation switch { GraphicAnimation.None => "None", GraphicAnimation.Fade => "Fade", GraphicAnimation.Wipe => "Wipe", _ => "Slide" };

    private static string NameOf(GraphicAnchor anchor) => anchor switch
    {
        GraphicAnchor.Auto => "Default",
        GraphicAnchor.BottomLeft => "Bottom left",
        GraphicAnchor.BottomCenter => "Bottom centre",
        GraphicAnchor.BottomRight => "Bottom right",
        GraphicAnchor.TopLeft => "Top left",
        GraphicAnchor.TopCenter => "Top centre",
        GraphicAnchor.TopRight => "Top right",
        _ => "Centre"
    };

    // ── Captions ────────────────────────────────────────────────────────────

    private UIElement ForCaption(CaptionTrackItem item)
    {
        Head(IconKind.Captions, Palette.Captions, () => "Caption", () => TimesOf(item), EnabledSwitch(item));
        _mainText = _rows.Text(() => item.Text, v => item.Text = v, "Caption", "Caption text", isParagraph: true);
        var speed = Remark("");
        _rows.Follow(() =>
        {
            var (text, isFast) = Captions.CaptionRules.Describe(item.Text, FrameRates.ToSeconds(item.Length, Fps));
            speed.Text = text;
            speed.Foreground = isFast ? Palette.Warn : Palette.TextFaint;
        });
        return Page(Ui.Column(8, _mainText, speed), Section("Time", true, null, LengthRow(item)), Ui.Row(Command("show-captions", "Caption style…")));
    }
}

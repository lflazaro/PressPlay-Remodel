using System.Windows;
using System.Windows.Controls;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Models;

namespace PressPlay.Views.Dialogs;

/// <summary>Name, picture, frame rate and length of the project. They can be changed at any moment.</summary>
public sealed class ProjectSettingsDialog : ChromeWindow
{
    private readonly EditorSession _session;
    private readonly TextBox _name;
    private readonly ComboBox _size = new(), _fps = new();
    private readonly NumberBox _width, _height, _length, _pace;
    private readonly TextBlock _remark = Ui.Text("", "Small", wraps: true);
    private bool _isFilling;

    public ProjectSettingsDialog(EditorSession session)
    {
        _session = session;
        var project = session.Project;
        (Title, Width, SizeToContent, IsDialog, ResizeMode, WindowStartupLocation) = ("Project settings", 560, SizeToContent.Height, true, ResizeMode.NoResize, WindowStartupLocation.CenterOwner);
        _name = new TextBox { Text = project.Name };
        foreach (var size in FrameSize.Common)
            _size.Items.Add(new ComboBoxItem { Content = size.Label, Tag = size });
        _size.Items.Add(new ComboBoxItem { Content = "Custom", Tag = null });
        _width = new NumberBox { Minimum = 64, Maximum = 8192, Step = 2, Value = project.Width, Width = 96 };
        _height = new NumberBox { Minimum = 64, Maximum = 8192, Step = 2, Value = project.Height, Width = 96 };
        System.Windows.Automation.AutomationProperties.SetName(_width, "Width");
        System.Windows.Automation.AutomationProperties.SetName(_height, "Height");
        foreach (double fps in FrameRates.Common.Append(project.Fps).Distinct().Order())
            _fps.Items.Add(new ComboBoxItem { Content = FrameRates.ToLabel(fps), Tag = fps, IsSelected = Math.Abs(fps - project.Fps) < 0.001 });
        _length = new NumberBox
        {
            Minimum = 0, Maximum = 7200, Step = 5, Value = project.Story.TargetSeconds, Width = 110, HorizontalAlignment = HorizontalAlignment.Left, Format = s => s <= 0 ? "Free" : TimeCode.FormatShort(s),
            Parse = text => TimeCode.TryParseLength(text, out double seconds) ? seconds : null
        };
        _pace = new NumberBox { Minimum = 60, Maximum = 320, Step = 5, Value = project.Story.WordsPerMinute, Suffix = " words/min", Width = 150, HorizontalAlignment = HorizontalAlignment.Left };

        ShowSize();
        _size.SelectionChanged += (_, _) =>
        {
            if (_isFilling || _size.SelectedItem is not ComboBoxItem { Tag: FrameSize size })
                return;
            _isFilling = true;
            (_width.Value, _height.Value) = (size.Width, size.Height);
            _isFilling = false;
            Update();
        };
        foreach (var box in new[] { _width, _height })
            box.Changing += _ =>
            {
                if (_isFilling) return;
                ShowSize();
                Update();
            };
        _fps.SelectionChanged += (_, _) => Update();

        // The format of the camera is nearly always the right one.
        var main = project.Clips.Where(c => c.Info is { HasVideo: true, IsImage: false, Width: > 0, Fps: > 0 }).OrderByDescending(c => c.Info.Duration).FirstOrDefault();
        var asClip = main is null ? null : Ui.Button($"Same as “{main.DisplayName}”", () =>
        {
            (_width.Value, _height.Value) = (main.Info.Width / 2 * 2, main.Info.Height / 2 * 2);
            var fps = FrameRates.Common.OrderBy(f => Math.Abs(f - main.Info.Fps)).First();
            _fps.SelectedItem = _fps.Items.OfType<ComboBoxItem>().First(i => i.Tag is double f && Math.Abs(f - fps) < 0.001);
            ShowSize();
            Update();
        }, IconKind.Film, tip: $"{main.Info.Width}×{main.Info.Height} at {FrameRates.ToLabel(main.Info.Fps)}").With(b => b.HorizontalAlignment = HorizontalAlignment.Left);

        var form = Ui.Column(10,
            Dialogs.Field("Name", _name),
            Dialogs.Field("Picture", _size),
            Dialogs.Field("Width and height", Ui.Row(_width, Ui.Text("×", "Label"), _height)),
            Dialogs.Field("Frame rate", _fps, null),
            asClip is null ? null : Dialogs.Field("", asClip),
            Dialogs.Field("Target length", _length, null),
            Dialogs.Field("Reading speed", _pace, null),
            _remark);
        form.Margin = new Thickness(24, 14, 24, 18);
        var accept = Ui.Button("Apply", Accept, style: "Primary");
        (accept.IsDefault, accept.MinWidth) = (true, 100);
        Content = Dialogs.Page(form, null, Ui.Button("Cancel", Close).With(b => b.IsCancel = true), accept);
        Update();
    }

    private double Fps => _fps.SelectedItem is ComboBoxItem { Tag: double fps } ? fps : _session.Project.Fps;

    private void ShowSize()
    {
        bool wasFilling = _isFilling;
        _isFilling = true;
        _size.SelectedItem = _size.Items.OfType<ComboBoxItem>().First(i => i.Tag is not FrameSize s || s.Width == (int)_width.Value && s.Height == (int)_height.Value);
        _isFilling = wasFilling;
    }

    private void Update()
    {
        var project = _session.Project;
        bool changesTime = Math.Abs(Fps - project.Fps) > 0.001, changesShape = Math.Abs(_width.Value / _height.Value - project.AspectRatio) > 0.01;
        bool hasItems = project.AllItems.Any();
        _remark.Text = !hasItems ? "" : string.Join(" ", new[]
        {
            changesShape ? "Check the clips you had repositioned." : "",
            changesTime ? "Cuts may move by less than a frame." : ""
        }.Where(t => t.Length > 0));
        _remark.Visibility = _remark.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Accept()
    {
        var project = _session.Project;
        int width = (int)_width.Value / 2 * 2, height = (int)_height.Value / 2 * 2;
        if (width != project.Width || height != project.Height || Math.Abs(Fps - project.Fps) > 0.001)
            ProjectFormat.Change(project, Fps, width, height);
        if (_name.Text.Trim().Length > 0) project.Name = _name.Text.Trim();
        (project.Story.TargetSeconds, project.Story.WordsPerMinute) = (_length.Value, _pace.Value);
        _session.CommitEdit("Project settings");
        Close();
    }
}

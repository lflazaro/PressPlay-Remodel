using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using PressPlay.Commands;
using PressPlay.Common;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Themes;
using PressPlay.Timeline;
using PressPlay.Views.Panels;

namespace PressPlay.Views;

/// <summary>The window of the program: panels on the left, viewer, properties and timeline.</summary>
public partial class MainWindow : ChromeWindow
{
    private readonly AppSettings _settings;
    private readonly EditorSession _session;
    private readonly CommandSet _commands;
    private readonly ViewerPane _viewer;
    private readonly TimelineView _timeline;
    private readonly MediaPanel _media;
    private readonly Inspector _inspector;
    private readonly Dictionary<string, (RadioButton Button, Func<FrameworkElement> Create)> _panels = new();
    private readonly Dictionary<string, FrameworkElement> _openPanels = new();
    private string _panel = "";
    private bool _isClosing;

    private Project Project => _session.Project;

    public MainWindow(AppSettings settings, EditorSession session)
    {
        (_settings, _session) = (settings, session);
        InitializeComponent();
        _commands = CreateCommands();
        _commands.Failed += text => _session.Notify(text, NoticeKind.Error);

        _viewer = new ViewerPane(session, _commands);
        _timeline = new TimelineView(session, _commands);
        _media = new MediaPanel(session, _commands);
        _inspector = new Inspector(session, _commands, _viewer);
        ViewerHost.Content = _viewer;
        TimelineHost.Content = _timeline;
        RightHost.Child = _inspector;
        _commands.Bind(ExportButton, "export");

        AddPanels();
        ShowPanel("media");
        BuildMenu();
        ConnectEvents();
        FollowExports();
        RestoreLayout();
        UpdateTitle();
        _commands.Start();
    }

    // ── Panels ──────────────────────────────────────────────────────────────

    private void AddPanel(string id, string name, IconKind icon, string tip, Func<FrameworkElement> create)
    {
        var button = new RadioButton { Style = Ui.Style("Rail"), Content = name, GroupName = "Rail", ToolTip = tip, Focusable = false };
        Look.SetIcon(button, icon);
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetAutomationId(button, "panel-" + id);
        // Pressing the panel that is already open hides it, to give the picture more room.
        button.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (_panel != id || LeftColumn.Width.Value <= 0)
                return;
            HidePanel();
            e.Handled = true;
        };
        button.Checked += (_, _) => ShowPanel(id);
        _panels[id] = (button, create);
        Rail.Children.Add(button);
    }

    internal T? PanelOf<T>() where T : FrameworkElement => _openPanels.Values.OfType<T>().FirstOrDefault();

    internal void ShowPanel(string id)
    {
        if (!_openPanels.TryGetValue(id, out var panel))
        {
            _openPanels[id] = panel = _panels[id].Create();
            if (panel is Panels.PanelBase made)
            {
                made.GoneTo += frame =>
                {
                    _viewer.ShowStory();
                    _timeline.Viewport.Show(frame);
                };
                made.Finished += () => _timeline.Surface.Focus();
            }
            if (panel is Panels.LooksPanel looks)
            {
                looks.TransitionRequested += AddTransition;
                looks.ToolRequested += _inspector.ShowTool;
            }
            if (panel is Panels.PreflightPanel check)
                check.ClipRequested += clip =>
                {
                    ShowPanel("media");
                    _media.Select(clip);
                };
        }
        _panel = id;
        LeftHost.Child = panel;
        _panels[id].Button.IsChecked = true;
        if (LeftColumn.Width.Value < 60)
            LeftColumn.Width = new GridLength(Math.Max(260, _settings.LeftPanelWidth));
        LeftSplitter.Visibility = Visibility.Visible;
    }

    private void HidePanel()
    {
        if (LeftColumn.Width.Value >= 200)
            _settings.LeftPanelWidth = LeftColumn.Width.Value;
        LeftColumn.Width = new GridLength(0);
        LeftSplitter.Visibility = Visibility.Collapsed;
        foreach (var (button, _) in _panels.Values)
            button.IsChecked = false;
        _panel = "";
    }

    internal void SetBadge(string id, string text, Brush? brush = null)
    {
        if (!_panels.TryGetValue(id, out var panel))
            return;
        Look.SetBadge(panel.Button, text);
        Look.SetBadgeBrush(panel.Button, brush ?? Palette.Accent);
    }

    // ── Layout ──────────────────────────────────────────────────────────────

    private void RestoreLayout()
    {
        var area = SystemParameters.WorkArea;
        double left = SystemParameters.VirtualScreenLeft, top = SystemParameters.VirtualScreenTop, right = left + SystemParameters.VirtualScreenWidth, bottom = top + SystemParameters.VirtualScreenHeight;
        Width = Math.Clamp(_settings.WindowWidth, MinWidth, Math.Max(MinWidth, SystemParameters.VirtualScreenWidth));
        Height = Math.Clamp(_settings.WindowHeight, MinHeight, Math.Max(MinHeight, SystemParameters.VirtualScreenHeight));
        // The screen it was on may not be there any more.
        bool isVisible = !double.IsNaN(_settings.WindowLeft) && _settings.WindowLeft + 120 < right && _settings.WindowLeft + Width - 120 > left && _settings.WindowTop + 40 < bottom && _settings.WindowTop >= top - 10;
        if (isVisible)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            (Left, Top) = (_settings.WindowLeft, _settings.WindowTop);
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            (Left, Top) = (area.Left + Math.Max(0, (area.Width - Width) / 2), area.Top + Math.Max(0, (area.Height - Height) / 2));
        }
        if (_settings.IsWindowMaximized)
            WindowState = WindowState.Maximized;
        LeftColumn.Width = new GridLength(Math.Clamp(_settings.LeftPanelWidth, 240, 620));
        RightColumn.Width = new GridLength(Math.Clamp(_settings.RightPanelWidth, 240, 560));
        TimelineRow.Height = new GridLength(Math.Clamp(_settings.TimelineHeight, 180, Math.Max(220, area.Height * 0.6)));
    }

    private void SaveLayout()
    {
        _settings.IsWindowMaximized = WindowState == WindowState.Maximized;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (!bounds.IsEmpty)
            (_settings.WindowLeft, _settings.WindowTop, _settings.WindowWidth, _settings.WindowHeight) = (bounds.Left, bounds.Top, bounds.Width, bounds.Height);
        if (LeftColumn.Width.Value >= 200) _settings.LeftPanelWidth = LeftColumn.Width.Value;
        if (RightColumn.Width.Value >= 200) _settings.RightPanelWidth = RightColumn.Width.Value;
        _settings.TimelineHeight = TimelineRow.Height.Value;
    }

    // ── What is going on ────────────────────────────────────────────────────

    private void ConnectEvents()
    {
        _session.Notified += ShowNotice;
        _session.Changed += () =>
        {
            _commands.RefreshButtons();
            UpdateTitle();
        };
        _session.SelectionChanged += () =>
        {
            _commands.RefreshButtons();
            _inspector.Show(_session.Primary is null && _media.Selected is not null && _panel == "media" && _lastTouched == "media" ? _media.Selected : null);
        };
        _session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(_session.Title) or nameof(_session.IsModified))
                UpdateTitle();
        };
        _session.Programme.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(_session.Programme.IsPlaying))
            {
                _commands.RefreshButtons();
                UpdateBusy();
            }
        };
        _settings.PropertyChanged += (_, _) => _commands.RefreshButtons();
        _media.SelectionChanged += () =>
        {
            if (_media.Selected is null || !_media.IsKeyboardFocusWithin && !_media.IsMouseOver)
                return;
            _lastTouched = "media";
            _session.Select(null);
        };
        _viewer.ActiveChanged += _commands.RefreshButtons;
        _viewer.Programme.EditRequested += EditSelected;
        _inspector.DesignRequested += EditTitle;
        _timeline.HelpChanged += text => HelpText.Text = text;
        _timeline.Surface.EditRequested += EditSelected;
        _timeline.Surface.SourceRequested += (clip, seconds) => _session.OpenSource(clip, seconds);
        _timeline.Surface.ClipPlacing += SuggestFormat;
        _timeline.Surface.PreviewMouseDown += (_, _) => _lastTouched = "timeline";
        _timeline.Surface.ContextRequested += ShowTimelineMenu;
        _timeline.Headers.ContextRequested += ShowTrackMenu;
        _timeline.Headers.NewTrackRequested += button =>
        {
            var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
            AddTrackKinds(menu);
            menu.IsOpen = true;
        };
        _timeline.Ruler.ContextRequested += ShowRulerMenu;
        FormatButton.Click += (_, _) => _commands.Run("project-settings");

        PreviewKeyDown += OnKeys;
        Activated += (_, _) => _ = _session.Library.CheckAsync();
        DragOver += (_, e) =>
        {
            if (!e.Handled)
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            }
        };
        Drop += (_, e) =>
        {
            if (!e.Handled && e.Data.GetData(DataFormats.FileDrop) is string[] files)
                DropFiles(files);
        };
        ConnectPanels();
    }

    private string _lastTouched = "";

    private void OnKeys(object sender, KeyEventArgs e)
    {
        // Escape leaves the cell that is being written, not the whole table.
        if (e.Key == Key.Escape && Keyboard.FocusedElement is Commands.IOwnKeys owner && owner.Owns(new Commands.Shortcut(Key.Escape)))
            return;
        if (e.Key == Key.Escape)
        {
            if (PanelOf<Panels.VoicePanel>()?.CancelRecording() == true || _timeline.Surface.Cancel() || _viewer.Cancel() || CancelMode())
                e.Handled = true;
            else if (CommandSetFocusIsText())
            {
                // Leaves the text box so that the keys are shortcuts again.
                _timeline.Surface.Focus();
                e.Handled = true;
            }
            return;
        }
        if (_commands.Handle(e))
            e.Handled = true;
    }

    private static bool CommandSetFocusIsText() => Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase;

    private bool CancelMode()
    {
        if (_session.Tool != TimelineTool.Razor)
            return false;
        _session.Tool = TimelineTool.Select;
        return true;
    }

    private void UpdateTitle()
    {
        ProjectName.Text = _session.Title;
        SaveState.Text = _session.IsModified ? "edited" : _session.FilePath is null ? "" : "saved";
        SaveState.Foreground = _session.IsModified ? Palette.AccentLight : Palette.TextFaint;
        Title = $"{_session.Title} - PressPlay";
        FormatButton.Content = $"{Project.Width}×{Project.Height}  ·  {FrameRates.ToLabel(Project.Fps)}";
        UpdateBusy();
    }

    private void UpdateBusy()
    {
        int reading = Project.Clips.Count(c => c.IsAnalysing);
        int dropped = _session.Programme.DroppedFrames;
        BusyText.Text = reading > 0 ? $"Reading {reading} {(reading == 1 ? "file" : "files")}…" : !_session.Programme.IsPlaying && dropped > 5 ? $"{dropped} frames dropped" : "";
        BusyText.ToolTip = dropped > 5 ? "Lower the preview quality; exports aren't affected." : null;
    }

    private void ShowNotice(Notice notice)
    {
        var (icon, brush) = notice.Kind switch
        {
            NoticeKind.Good => (IconKind.Done, Palette.Good),
            NoticeKind.Warning => (IconKind.Warning, Palette.Warn),
            NoticeKind.Error => (IconKind.Error, Palette.Bad),
            _ => (IconKind.Info, Palette.AccentLight)
        };
        if (notice.Icon != IconKind.None) icon = notice.Icon;

        var card = new Plate { Kind = PlateKind.Popup, CornerRadius = new CornerRadius(5), Padding = new Thickness(12, 7, 6, 8), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.45 };
        AutomationProperties.SetLiveSetting(card, AutomationLiveSetting.Polite);
        var words = Ui.Text(notice.Text, wraps: true, margin: new Thickness(10, 0, 10, 0));
        words.VerticalAlignment = VerticalAlignment.Center;
        var action = notice.Action is null ? null : Ui.Button(notice.ActionName, () =>
        {
            Notices.Children.Remove(card);
            notice.Action();
        });
        var close = Ui.Button(null, () => Notices.Children.Remove(card), IconKind.Close, "SmallTool", "Close");
        card.Child = Ui.Columns("Auto,*,Auto,Auto", Ui.Icon(icon, 18, brush), words, action, close);
        // The same thing said twice in a row is one thing.
        foreach (var same in Notices.Children.OfType<Border>().Where(b => Equals(b.Tag, notice.Text)).ToList())
            Notices.Children.Remove(same);
        card.Tag = notice.Text;
        Notices.Children.Add(card);
        while (Notices.Children.Count > 3)
            Notices.Children.RemoveAt(0);

        card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        double seconds = Math.Clamp(3 + notice.Text.Length / 22.0, 4, 11) + (notice.Action is null ? 0 : 4);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) =>
        {
            if (card.IsMouseOver)
                return;
            timer.Stop();
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(260));
            fade.Completed += (_, _) => Notices.Children.Remove(card);
            card.BeginAnimation(OpacityProperty, fade);
        };
        timer.Start();
    }

    // ── Closing ─────────────────────────────────────────────────────────────

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_isClosing)
        {
            if (!CanLeaveExport() || !CanLeaveProject())
            {
                e.Cancel = true;
                return;
            }
            _isClosing = true;
            _session.DiscardRecovery();
            SaveLayout();
            _settings.Save();
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _session.Dispose();
    }
}

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using PressPlay.Common;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Models;

namespace PressPlay.Views.Dialogs;

/// <summary>Where everything starts: a recent project, or a new one with the shape of a kind of piece.</summary>
public partial class NewProjectDialog : ChromeWindow
{
    private readonly EditorSession _session;

    /// <summary>The project to start with, if a new one was chosen.</summary>
    public Project? Result { get; private set; }

    /// <summary>The file to open, if an existing one was chosen.</summary>
    public string? OpenPath { get; private set; }

    public NewProjectDialog(EditorSession session)
    {
        _session = session;
        InitializeComponent();
        NameHost.Content = SplashWindow.Wordmark(27);
        var settings = session.Settings;

        LoadRecent();
        RecentList.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (Ui.ParentOf<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is RecentProject recent)
                Open(recent);
        };
        RecentList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && RecentList.SelectedItem is RecentProject recent)
            {
                e.Handled = true;
                Open(recent);
            }
        };
        OpenButton.Click += (_, _) => Browse();

        foreach (var size in FrameSize.Common)
            SizeBox.Items.Add(size);
        foreach (double fps in FrameRates.Common)
            FpsBox.Items.Add(new ComboBoxItem { Content = FrameRates.ToLabel(fps), Tag = fps, IsSelected = Math.Abs(fps - settings.DefaultFps) < 0.001 });
        if (FpsBox.SelectedItem is null) FpsBox.SelectedIndex = 2;
        ReporterBox.Text = settings.Reporter;
        LengthBox.Minimum = 0;
        LengthBox.Maximum = 7200;
        LengthBox.Step = 5;
        LengthBox.Format = s => s <= 0 ? "Free" : TimeCode.FormatShort(s);
        LengthBox.Parse = text => TimeCode.TryParseLength(text, out double seconds) ? seconds : null;
        TemplateList.ItemsSource = StoryTemplates.All;
        TemplateList.SelectionChanged += (_, _) => ShowTemplate();
        TemplateList.MouseDoubleClick += (_, e) =>
        {
            if (Ui.ParentOf<ListBoxItem>(e.OriginalSource as DependencyObject) is not null)
                Create();
        };
        TemplateList.SelectedIndex = 0;

        CreateButton.Click += (_, _) => Create();
        CancelButton.Click += (_, _) => Close();
        Loaded += (_, _) => NameBox.Focus();
    }

    private void LoadRecent()
    {
        var recent = RecentProjects.Load();
        RecentList.ItemsSource = recent;
        NoRecent.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowTemplate()
    {
        if (TemplateList.SelectedItem is not StoryTemplate template)
            return;
        LengthBox.Value = template.TargetSeconds;
        var settings = _session.Settings;
        var (width, height) = template.IsVertical ? (1080, 1920) : (settings.DefaultWidth, settings.DefaultHeight);
        var size = SizeBox.Items.Cast<FrameSize>().FirstOrDefault(s => s.Width == width && s.Height == height);
        if (size is null)
            SizeBox.Items.Add(size = new FrameSize(width, height, "As in the preferences"));
        SizeBox.SelectedItem = size;
    }

    private void Create()
    {
        if (TemplateList.SelectedItem is not StoryTemplate template || SizeBox.SelectedItem is not FrameSize size || FpsBox.SelectedItem is not ComboBoxItem { Tag: double fps })
            return;
        var reporter = ReporterBox.Text.Trim();
        if (reporter.Length > 0)
            _session.Settings.Reporter = reporter;
        var project = _session.CreateDefault();
        (project.Width, project.Height, project.Fps) = (size.Width, size.Height, fps);
        template.ApplyTo(project);
        project.Story.TargetSeconds = LengthBox.Value;
        project.Story.Reporter = reporter;
        if (NameBox.Text.Trim() is { Length: > 0 } name)
            project.Name = project.Story.Slug = name;
        Result = project;
        Close();
    }

    private void Open(RecentProject recent)
    {
        if (!File.Exists(recent.FilePath))
        {
            if (Dialogs.Ask(this, "That project isn't there any more", recent.FilePath, IconKind.Warning, "Remove it from the list", "Cancel") == 0)
            {
                RecentProjects.Remove(recent.FilePath);
                LoadRecent();
            }
            return;
        }
        OpenPath = recent.FilePath;
        Close();
    }

    private void Browse()
    {
        var dialog = new OpenFileDialog { Filter = "PressPlay project (*.ppproj)|*.ppproj|All files|*.*", Title = "Open project" };
        if (Directory.Exists(_session.Settings.LastProjectFolder))
            dialog.InitialDirectory = _session.Settings.LastProjectFolder;
        if (dialog.ShowDialog(this) != true)
            return;
        OpenPath = dialog.FileName;
        Close();
    }
}

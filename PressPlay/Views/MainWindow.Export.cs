using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Shell;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Export;
using PressPlay.Icons;
using PressPlay.Media;
using PressPlay.Themes;
using PressPlay.Views.Dialogs;

namespace PressPlay.Views;

/// <summary>The export goes on with its window closed: here it is followed from the status bar and from the task bar of Windows.</summary>
public partial class MainWindow
{
    private readonly ProgressBar _jobBar = new() { Minimum = 0, Maximum = 1, Width = 96, Height = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _jobText = Ui.Text("", "Small");
    private ExportJob? _job;
    private ExportDialog? _exportDialog;

    private void ShowExport()
    {
        _session.FinishTyping();
        _session.Programme.Pause();
        _session.Source.Pause();
        if (!FFmpeg.IsAvailable)
        {
            AskForFFmpeg();
            if (!FFmpeg.IsAvailable) return;
        }
        _exportDialog = new ExportDialog(_session, () => ShowPanel("preflight")) { Owner = this };
        try
        {
            _exportDialog.ShowDialog();
        }
        finally
        {
            _exportDialog = null;
        }
    }

    private void FollowExports()
    {
        TaskbarItemInfo = new TaskbarItemInfo();
        _jobText.VerticalAlignment = VerticalAlignment.Center;
        var button = Ui.Button(null, ShowExport, style: "Quiet", tip: "Export");
        (button.Height, button.MinHeight, button.Padding, button.Focusable) = (21, 21, new Thickness(7, 0, 7, 0), false);
        button.Content = Ui.Row(Ui.Icon(IconKind.Export, 14), _jobBar, _jobText);
        AutomationProperties.SetName(button, "Export");
        JobHost.Content = button;
        void Attach()
        {
            if (_job is not null)
            {
                _job.PropertyChanged -= OnJob;
                _job.Ended -= OnJobEnded;
            }
            _job = _session.Export;
            if (_job is not null)
            {
                _job.PropertyChanged += OnJob;
                _job.Ended += OnJobEnded;
            }
            ShowJob();
        }
        _session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EditorSession.Export)) Attach();
        };
        Attach();
    }

    private void OnJob(object? sender, PropertyChangedEventArgs e) => ShowJob();

    private void ShowJob()
    {
        JobHost.Visibility = _job is null ? Visibility.Collapsed : Visibility.Visible;
        bool isRunning = _job is { State: ExportState.Running };
        TaskbarItemInfo.ProgressState = isRunning ? TaskbarItemProgressState.Normal : _job is { State: ExportState.Failed } ? TaskbarItemProgressState.Error : TaskbarItemProgressState.None;
        TaskbarItemInfo.ProgressValue = _job is null ? 0 : isRunning ? _job.Fraction : 1;
        if (_job is null)
            return;
        _jobBar.Visibility = isRunning ? Visibility.Visible : Visibility.Collapsed;
        _jobBar.Value = _job.Fraction;
        _jobText.Text = _job.State switch { ExportState.Running => $"{_job.Fraction * 100:0} %", ExportState.Done => "Exported", ExportState.Cancelled => "Export cancelled", _ => "Export failed" };
        _jobText.Foreground = _job.State == ExportState.Failed ? Palette.Bad : _job.State == ExportState.Done ? Palette.Good : Palette.TextSoft;
        ((FrameworkElement)JobHost.Content).ToolTip = isRunning ? _job.Detail.Length > 0 ? $"{_job.Stage}\n{_job.Detail}" : _job.Stage : "Show the result";
    }

    private void OnJobEnded(ExportJob job)
    {
        // Its own window already says it.
        if (_exportDialog is not null || _isClosing)
            return;
        switch (job.State)
        {
            case ExportState.Done:
                var files = job.Result!.Files;
                _session.Notify(files.Count == 1 ? $"{Path.GetFileName(files[0].File)} exported." : $"{files.Count} files exported.", NoticeKind.Good, "Show in folder", () =>
                {
                    Reveal(files[0].File);
                    if (_session.Export == job) _session.Export = null;
                });
                break;
            case ExportState.Failed:
                _session.Notify("The export failed.", NoticeKind.Error, "Details", ShowExport);
                break;
            default:
                if (_session.Export == job) _session.Export = null;
                break;
        }
    }

    /// <summary>With an export under way, leaving stops it: the user decides, and the unfinished files are cleared before closing.</summary>
    private bool CanLeaveExport()
    {
        if (_session.Export is not { State: ExportState.Running } job)
            return true;
        if (Dialogs.Dialogs.Ask(this, "An export is still running", $"{job.Fraction * 100:0} % done. It will stop if you exit.", IconKind.Export, "Keep exporting", "Stop and exit") != 1)
            return false;
        if (job.State != ExportState.Running)
            return true;
        job.Ended += _ => Dispatcher.BeginInvoke(Close);
        job.Cancel();
        return false;
    }
}

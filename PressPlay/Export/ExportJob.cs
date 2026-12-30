using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using PressPlay.Common;
using PressPlay.Media;

namespace PressPlay.Export;

public enum ExportState { Running, Done, Cancelled, Failed }

/// <summary>An export under way. It goes on by itself, so its window can be closed and the editing continue.</summary>
public sealed partial class ExportJob : ObservableObject
{
    private readonly CancellationTokenSource _cancel = new();

    [ObservableProperty]
    private ExportState _state;

    /// <summary>0 to 1.</summary>
    [ObservableProperty]
    private double _fraction;

    [ObservableProperty]
    private string _stage = "Preparing";

    /// <summary>Speed and time left.</summary>
    [ObservableProperty]
    private string _detail = "";

    public ExportRequest Request { get; }
    public ExportResult? Result { get; private set; }
    public string Error { get; private set; } = "";

    /// <summary>What ffmpeg said, for whoever knows how to read it.</summary>
    public string ErrorLog { get; private set; } = "";

    /// <summary>It has ended, well or badly.</summary>
    public event Action<ExportJob>? Ended;

    public ExportJob(ExportRequest request) => Request = request;

    public async Task RunAsync(Exporter exporter)
    {
        // The computer would go to sleep in the middle of a long one.
        using var awake = Awake.Keep();
        try
        {
            Result = await exporter.RunAsync(Request, new Progress<ExportProgress>(Show), _cancel.Token);
            (Fraction, Detail) = (1, "");
            State = ExportState.Done;
        }
        catch (OperationCanceledException)
        {
            State = ExportState.Cancelled;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Common.Log.Error("Export", ex);
            Error = ex is IOException && ex.HResult == unchecked((int)0x80070070) ? "The disk is full." : ex.Message;
            ErrorLog = ex is FFmpegException { Log.Length: > 0 } failed ? failed.Log : ex.ToString();
            State = ExportState.Failed;
        }
        finally
        {
            Ended?.Invoke(this);
        }
    }

    private void Show(ExportProgress p)
    {
        if (State != ExportState.Running)
            return;
        Fraction = p.Fraction;
        Stage = _cancel.IsCancellationRequested ? "Stopping" : p.Stage;
        var parts = new List<string>();
        if (p.Remaining is { } left) parts.Add(left.TotalSeconds < 3 ? "almost there" : $"{Models.TimeCode.FormatShort(left.TotalSeconds)} left");
        if (p.Speed > 0.05) parts.Add($"{p.Speed:0.0}× real time");
        if (p.FramesPerSecond > 1) parts.Add($"{p.FramesPerSecond:0} fps");
        Detail = string.Join("  ·  ", parts);
    }

    public void Cancel()
    {
        Stage = "Stopping";
        _cancel.Cancel();
    }
}

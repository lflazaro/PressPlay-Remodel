using System.Windows;
using PressPlay.Models;

namespace PressPlay.Timeline;

/// <summary>Something being dragged from a panel to the timeline.</summary>
public abstract record TimelineDrag(string Name)
{
    private const string Format = "PressPlay.Drag";
    public DataObject ToData() => new(Format, this);
    public static TimelineDrag? In(IDataObject data) => data.GetDataPresent(Format) ? data.GetData(Format) as TimelineDrag : null;
}

/// <summary>Files of the project. The range is in seconds and only makes sense with a single clip.</summary>
public sealed record MediaDrag(IReadOnlyList<ProjectClip> Clips, double? From = null, double? To = null) : TimelineDrag(Clips.Count == 1 ? Clips[0].DisplayName : $"{Clips.Count} files");

public sealed record GraphicDrag(string Name, Func<GraphicTrackItem> Create) : TimelineDrag(Name);

public sealed record TransitionDrag(string Name, TransitionKind Kind) : TimelineDrag(Name);

/// <summary>Something that is applied to the picture it is dropped on.</summary>
public sealed record LookDrag(string Name, Action<TrackItem> Apply) : TimelineDrag(Name);

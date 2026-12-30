using PressPlay.Models;
using PressPlay.Rendering;

namespace PressPlay.Editing;

/// <summary>What the menus, the properties and the panels do in the same way.</summary>
public sealed partial class EditorSession
{
    /// <summary>
    /// Changes the speed of the selected clips. What comes after a picture moves with it; a clip linked to
    /// another stays within its place so the two don't come apart.
    /// </summary>
    public void SetSpeed(double speed)
    {
        foreach (var item in Selection.OfType<MediaTrackItem>().Where(i => i is not TrackItem { IsImage: true }).OrderByDescending(i => i.Position).ToList())
            Editor.SetSpeed(item, speed, ripple: Project.TrackOf(item)?.Role == TrackRole.Picture && item.LinkId is null);
    }

    /// <summary>Things that last as long as one wants: stills, frozen pictures, graphics and captions.</summary>
    public static bool HasFreeLength(TrackItemBase item) => item is GraphicTrackItem or CaptionTrackItem or TrackItem { IsImage: true } or TrackItem { IsFreezeFrame: true };

    public void SetLength(int frames)
    {
        foreach (var item in Selection.Where(HasFreeLength).OrderByDescending(i => i.Position).ToList())
            Editor.TrimEnd(item, item.Position + Math.Max(1, frames), ripple: Project.TrackOf(item)?.Role == TrackRole.Picture);
    }

    /// <summary>Makes the change to a clip gradual, or a plain cut if there is no kind.</summary>
    public bool SetTransition(TrackItemBase item, TransitionKind? kind, int frames)
    {
        if (kind is null)
        {
            Editor.RemoveTransition(item);
            CommitEdit("Plain cut");
            return true;
        }
        if (Editor.AddTransition(item, kind.Value, frames))
        {
            CommitEdit("Transition");
            return true;
        }
        Notify(Editor.Remark ?? "Not enough media for a transition.", NoticeKind.Warning);
        Undo.Revert();
        Touch();
        return false;
    }

    /// <summary>First source frame shown at the position of the story, counted as keyframes are.</summary>
    public double SourceFrameOf(TrackItemBase item) =>
        item is MediaTrackItem media ? media.SourceFrameAt(Programme.Position) : item.Start + Programme.Position - item.Position;

    /// <summary>The picture of a clip as it is in its file, without effects, at the playhead or in the middle if the playhead is elsewhere.</summary>
    public async Task<PixelBuffer?> OriginalPictureOf(TrackItem item, int maxWidth = 480)
    {
        if (Project.ClipOf(item) is not { Status: MediaStatus.Ready } clip)
            return null;
        double frame = item.Contains(Programme.Position) ? SourceFrameOf(item) : (item.Start + item.SourceEnd) / 2;
        double seconds = FrameRates.ToSeconds((int)frame, Project.Fps);
        try
        {
            return await Task.Run(() => ClipPictures.Read(clip.FilePath, clip.Info, seconds, maxWidth));
        }
        catch (Exception ex) when (ex is System.IO.IOException or OpenCvSharp.OpenCVException or OpenCvSharp.OpenCvSharpException or UnauthorizedAccessException)
        {
            Common.Log.Warn($"Picture of {clip.FileName}: {ex.Message}");
            return null;
        }
    }
}

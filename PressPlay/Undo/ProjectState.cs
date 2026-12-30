using System.Collections;
using System.Collections.ObjectModel;
using PressPlay.Models;
using PressPlay.Serialization;

namespace PressPlay.Undo;

/// <summary>
/// Rewrites a live project from a recorded state. Objects that still exist are updated in place, so the
/// selection, open panels and decoders keep working. It walks the same properties that are saved to disk.
/// </summary>
internal static class ProjectState
{
    public static void Apply(byte[] state, Project live) => CopyInto(ProjectJson.Parse(state), live);

    private static void CopyInto(object source, object live)
    {
        foreach (var property in ProjectJson.Content.GetTypeInfo(live.GetType()).Properties)
        {
            if (property.Get is null || property.Set is null)
                continue;

            var value = property.Get(source);
            var current = property.Get(live);

            switch (current)
            {
                case ObservableCollection<Track> tracks: Sync(tracks, (IList)value!, t => t.Id); break;
                case ObservableCollection<TrackItemBase> items: Sync(items, (IList)value!, i => i.InstanceId); break;
                case ObservableCollection<ProjectClip> clips: Sync(clips, (IList)value!, c => c.Id); break;
                case ObservableCollection<Marker> markers: Sync(markers, (IList)value!, m => m.Id); break;
                case ObservableCollection<RundownSegment> segments: Sync(segments, (IList)value!, s => s.Id); break;
                case StoryInfo or BrandKit or CaptionStyle or AudioMix when value is not null: CopyInto(value, current); break;
                default:
                    if (!Equals(value, current))
                        property.Set(live, value!);
                    break;
            }
        }
    }

    /// <summary>Makes <paramref name="live"/> equal to <paramref name="target"/>, reusing objects with the same key and type.</summary>
    private static void Sync<T, TKey>(ObservableCollection<T> live, IList target, Func<T, TKey> key) where T : class where TKey : notnull
    {
        var wanted = target.Cast<T>().ToList();
        var keys = wanted.Select(key).ToHashSet();
        for (int i = live.Count - 1; i >= 0; i--)
            if (!keys.Contains(key(live[i])))
                live.RemoveAt(i);

        for (int i = 0; i < wanted.Count; i++)
        {
            int at = -1;
            for (int j = i; j < live.Count; j++)
                if (EqualityComparer<TKey>.Default.Equals(key(live[j]), key(wanted[i])))
                {
                    at = j;
                    break;
                }

            if (at < 0)
            {
                live.Insert(i, wanted[i]);
                continue;
            }

            if (at != i)
                live.Move(at, i);

            if (live[i].GetType() == wanted[i].GetType())
                CopyInto(wanted[i], live[i]);
            else
                live[i] = wanted[i];
        }
    }
}

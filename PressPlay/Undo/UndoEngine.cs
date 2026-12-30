using CommunityToolkit.Mvvm.ComponentModel;
using PressPlay.Models;
using PressPlay.Serialization;

namespace PressPlay.Undo;

/// <summary>
/// Undo by remembering the whole project after each step. A step is recorded by calling
/// <see cref="Record"/> once the change is done; if nothing really changed nothing is added, so clicks and
/// aborted drags never leave empty steps behind. A news package is a few tens of kilobytes, which makes
/// this both cheap and impossible to get out of sync with new features.
/// </summary>
public sealed class UndoEngine : ObservableObject
{
    private const int MaxSteps = 300;
    private const int MinSteps = 20;
    private const long MaxBytes = 96L * 1024 * 1024;

    private readonly record struct Step(string Name, byte[] State);

    private readonly List<Step> _steps = new();
    private Project? _project;
    private byte[] _saved = Array.Empty<byte>();
    private int _index = -1;
    private long _bytes;

    /// <summary>Raised after undo or redo has rewritten the project.</summary>
    public event Action? Restored;

    public bool CanUndo => _index > 0;
    public bool CanRedo => _index >= 0 && _index < _steps.Count - 1;
    public string UndoName => CanUndo ? _steps[_index].Name : "";
    public string RedoName => CanRedo ? _steps[_index + 1].Name : "";

    /// <summary>Are there recorded changes that aren't in the file?</summary>
    public bool IsModified => _index >= 0 && !ReferenceEquals(_steps[_index].State, _saved) && !_steps[_index].State.AsSpan().SequenceEqual(_saved);

    /// <summary>Starts a new history for a project that has just been created or opened.</summary>
    public void Attach(Project project, bool isSaved)
    {
        _project = project;
        _steps.Clear();
        var state = ProjectJson.ToContentBytes(project);
        _steps.Add(new Step("", state));
        _index = 0;
        _bytes = state.Length;
        _saved = isSaved ? state : Array.Empty<byte>();
        Notify();
    }

    /// <summary>Adds a step if the project differs from the last known state.</summary>
    /// <returns>True when something had changed.</returns>
    public bool Record(string name)
    {
        if (_project is null || _index < 0)
            return false;

        var state = ProjectJson.ToContentBytes(_project);
        if (state.AsSpan().SequenceEqual(_steps[_index].State))
            return false;

        for (int i = _steps.Count - 1; i > _index; i--)
        {
            _bytes -= _steps[i].State.Length;
            _steps.RemoveAt(i);
        }

        _steps.Add(new Step(name, state));
        _bytes += state.Length;
        _index = _steps.Count - 1;

        while (_steps.Count > MaxSteps || (_bytes > MaxBytes && _steps.Count > MinSteps))
        {
            _bytes -= _steps[0].State.Length;
            _steps.RemoveAt(0);
            _index--;
        }

        Notify();
        return true;
    }

    /// <summary>Puts the project back to the last recorded state, e.g. when a drag is cancelled.</summary>
    public void Revert()
    {
        if (_index >= 0)
            Restore();
    }

    public void Undo()
    {
        if (!CanUndo)
            return;
        _index--;
        Restore();
    }

    public void Redo()
    {
        if (!CanRedo)
            return;
        _index++;
        Restore();
    }

    public void MarkSaved()
    {
        if (_index >= 0)
            _saved = _steps[_index].State;
        Notify();
    }

    private void Restore()
    {
        ProjectState.Apply(_steps[_index].State, _project!);
        Notify();
        Restored?.Invoke();
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(UndoName));
        OnPropertyChanged(nameof(RedoName));
        OnPropertyChanged(nameof(IsModified));
    }
}

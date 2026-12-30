namespace PressPlay.Editing;

/// <summary>What a property row needs from whatever it is changing: the story, or a design on its own.</summary>
public interface IEdits
{
    /// <summary>Something has changed and has to be drawn, but the change isn't finished.</summary>
    void Touch();

    /// <summary>The change is complete and can be undone as one step.</summary>
    bool Commit(string name);

    /// <summary>The same, when what the panels show may have changed too.</summary>
    bool CommitEdit(string name);

    /// <summary>For typing: it becomes one step when the user pauses.</summary>
    void CommitSoon(string name);
    void FinishTyping();
}

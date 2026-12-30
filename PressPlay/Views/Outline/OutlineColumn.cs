using PressPlay.Models;

namespace PressPlay.Views.Outline;

/// <summary>A column of the outline on screen.</summary>
internal sealed class OutlineColumn(OutlineField field, double usual, double least = 44)
{
    public OutlineField Field => field;
    public string Name => field == OutlineField.Number ? "№" : RundownSheet.NameOf(field);
    public double Usual { get; } = usual;
    public double Least => least;

    /// <summary>What the user has asked for.</summary>
    public double Width { get; set; } = usual;
    public bool IsVisible { get; set; } = true;

    /// <summary>Where it is and how wide, once the spare room has been shared out.</summary>
    public double Left { get; set; }
    public double Actual { get; set; }

    /// <summary>It stays in place while the others scroll sideways.</summary>
    public bool IsFrozen => field is OutlineField.Number or OutlineField.Kind or OutlineField.Status or OutlineField.Title;

    /// <summary>Its cells are written by hand.</summary>
    public bool IsWritten => field is OutlineField.Title or OutlineField.Planned || IsText;

    /// <summary>Its cells are chosen from a list.</summary>
    public bool IsListed => field is OutlineField.Kind or OutlineField.Status;

    public bool IsFigure => field is OutlineField.Planned or OutlineField.Actual or OutlineField.Start;

    /// <summary>Free text, which can take several lines.</summary>
    public bool IsText => field is OutlineField.Pictures or OutlineField.Graphics or OutlineField.OutWords or OutlineField.Speaker or OutlineField.Notes;
}

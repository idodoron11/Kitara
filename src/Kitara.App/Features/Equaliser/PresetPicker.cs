using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Kitara.App.Features.Equaliser;

/// <summary>
/// A drop-down list that also says when the user picks the line that is selected already, which changes no selection.
/// To open and close it, or to move through it, is no pick.
/// </summary>
public sealed class PresetPicker : ComboBox
{
    /// <summary>Raised after such a pick.</summary>
    public event EventHandler? PickedAgain;

    protected override Type StyleKeyOverride => typeof(ComboBox);

    public override bool UpdateSelectionFromEvent(Control container, RoutedEventArgs eventArgs)
    {
        var before = SelectedItem;
        var isPick = base.UpdateSelectionFromEvent(container, eventArgs);
        if (isPick && before is not null && Equals(SelectedItem, before)) PickedAgain?.Invoke(this, EventArgs.Empty);
        return isPick;
    }
}

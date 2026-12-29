using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Kitara.App.Features.Messages;
using Kitara.App.Localisation;
using Kitara.Audio;

namespace Kitara.App.Features.Equaliser;

/// <summary>
/// The equaliser window, over an <see cref="EqualiserViewModel"/>. It is shown beside the main window and doesn't block it;
/// every change is heard and stored at once. Escape closes it.
/// </summary>
public sealed partial class EqualiserWindow : Window
{
    public EqualiserWindow()
    {
        InitializeComponent();
        HighestGain.Text = Decibels(EqualiserCurve.HighestGain);
        NoGain.Text = Decibels(0);
        LowestGain.Text = Decibels(-EqualiserCurve.HighestGain);
        // Also when the user comes back from copying a preset file.
        Activated += (_, _) => _ = ViewModel?.ReloadPresetsAsync();
        Deactivated += (_, _) => CloseGainTip();
        PresetPicker.SelectionChanged += (_, _) => Dispatcher.UIThread.Post(KeepChoice);
        PresetPicker.PickedAgain += (_, _) => ViewModel?.ChooseAgain();
        AddHandler(RangeBase.ValueChangedEvent, OnSliderMoved);
        AddHandler(LostFocusEvent, (_, _) => CloseGainTip());
    }

    private EqualiserViewModel? ViewModel => DataContext as EqualiserViewModel;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return; // the open preset list takes it first
        e.Handled = true;
        Close();
    }

    /// <summary>Ctrl+Space in the open list takes the selection away, though the preset stays chosen: selects it again.</summary>
    private void KeepChoice()
    {
        if (PresetPicker.SelectedItem is null && ViewModel?.Chosen is { } chosen) PresetPicker.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, chosen);
    }

    // ------------------------------------------------------------------ the sliders

    private Slider? _withGainTip;

    /// <summary>
    /// Passes the gain on, and takes the slider to where it snapped: a two-way binding doesn't do that when the gain stays
    /// what it was. A press closes a tooltip and keys don't open one, so the gain is shown from here while the user
    /// moves a slider.
    /// </summary>
    private void OnSliderMoved(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (e.Source is not Slider { DataContext: EqualiserSlider shown } slider) return;
        if (slider.Value == shown.Gain) return; // it shows another curve
        shown.Gain = slider.Value;
        if (slider.Value != shown.Gain) slider.SetCurrentValue(RangeBase.ValueProperty, shown.Gain);
        if (!slider.IsKeyboardFocusWithin) return;
        _withGainTip = slider;
        ToolTip.SetIsOpen(slider, true);
    }

    private void CloseGainTip()
    {
        if (_withGainTip is { } slider) ToolTip.SetIsOpen(slider, false);
        _withGainTip = null;
    }

    // ------------------------------------------------------------------ the user's own presets

    private void OnSavePresetClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel) _ = new SavePresetWindow(viewModel).ShowDialog(this);
    }

    private void OnDeletePresetClick(object? sender, RoutedEventArgs e) => _ = DeletePresetAsync();

    private async Task DeletePresetAsync()
    {
        if (ViewModel is not { OwnPreset: { } name } viewModel) return;
        var main = Owner as Window;
        if (await MessageDialog.AskYesNoAsync(this, Message.Format(Strings.EqualiserDeleteQuestion, ("name", name))) != MessageAnswer.Yes) return;
        try
        {
            await viewModel.DeletePresetAsync(name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The user may have closed this window meanwhile, and should still know that the preset is there.
            if ((IsVisible ? this : main) is { IsVisible: true } over)
                await MessageDialog.ShowAsync(over, Message.Format(Strings.EqualiserPresetNotDeleted, ("name", name), ("reason", ex.Message)));
        }
    }

    private static string Decibels(double gain) => Message.Format(Strings.EqualiserDecibels, ("gain", gain.ToString("+0;\u22120;0")));
}

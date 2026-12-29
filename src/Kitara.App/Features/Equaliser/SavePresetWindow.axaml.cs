using Avalonia.Controls;
using Avalonia.Interactivity;
using Kitara.App.Features.Messages;
using Kitara.App.Localisation;
using Kitara.Audio;
using Kitara.Playback;

namespace Kitara.App.Features.Equaliser;

/// <summary>
/// Asks for a name and saves the equaliser's curve as a preset of the user's. It asks before it replaces one of
/// theirs, and stays open while the name can't be used or the file can't be written.
/// </summary>
public sealed partial class SavePresetWindow : Window
{
    private readonly EqualiserViewModel? _equaliser;
    private readonly EqualiserCurve _curve = EqualiserCurve.Flat; // the one that was shown when the user asked: another Track can start meanwhile

    // For the XAML loader and previewer only.
    public SavePresetWindow()
    {
        InitializeComponent();
    }

    public SavePresetWindow(EqualiserViewModel equaliser)
        : this()
    {
        ArgumentNullException.ThrowIfNull(equaliser);
        _equaliser = equaliser;
        _curve = equaliser.Shown;
        NameBox.Text = equaliser.OwnPreset ?? "";
        Opened += (_, _) => FocusName();
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e) => _ = SaveAsync();

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private async Task SaveAsync()
    {
        if (_equaliser is null || !SaveButton.IsEnabled) return;
        var name = EqualiserPresetName.Tidy(NameBox.Text ?? "");
        if (ProblemWith(name) is { } problem)
        {
            Show(problem);
            return;
        }

        SaveButton.IsEnabled = false; // once is enough
        try
        {
            // The user may close the window at every await. Then nothing more happens, though a file being written is written.
            var saved = await _equaliser.SavePresetAsync(name, _curve, replace: false);
            if (!IsVisible) return;
            if (!saved.IsSaved)
            {
                var answer = await MessageDialog.AskYesNoAsync(this, Message.Format(Strings.EqualiserReplaceQuestion, ("name", saved.Name)));
                if (!IsVisible) return;
                if (answer != MessageAnswer.Yes)
                {
                    FocusName();
                    return;
                }

                saved = await _equaliser.SavePresetAsync(name, _curve, replace: true);
                if (!IsVisible) return;
            }

            _equaliser.ChoosePreset(saved.Name);
            Close();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (IsVisible) Show(Message.Format(Strings.EqualiserPresetNotSaved, ("reason", ex.Message)));
        }
        finally
        {
            SaveButton.IsEnabled = true;
        }
    }

    private void Show(string problem)
    {
        Problem.Text = problem;
        Problem.IsVisible = true;
        FocusName();
    }

    private void FocusName()
    {
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private static string? ProblemWith(string name) => EqualiserPresetName.Check(name) switch
    {
        // Also the entries' names in the user's language, or the list would have them twice.
        PresetNameProblem.None => name.Equals(Strings.EqualiserManual, StringComparison.CurrentCultureIgnoreCase) || name.Equals(Strings.EqualiserByGenre, StringComparison.CurrentCultureIgnoreCase)
            ? Strings.EqualiserNameReserved : null,
        PresetNameProblem.Empty => Strings.EqualiserNameEmpty,
        PresetNameProblem.Character => Strings.EqualiserNameCharacter,
        PresetNameProblem.Dot => Strings.EqualiserNameDot,
        PresetNameProblem.TooLong => Strings.EqualiserNameTooLong,
        _ => Strings.EqualiserNameReserved,
    };
}

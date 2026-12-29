using Avalonia.Controls;
using Avalonia.Interactivity;
using Kitara.App.Features.Messages;
using Kitara.App.Localisation;
using Kitara.Playback;

namespace Kitara.App.Features.Equaliser;

/// <summary>
/// Asks for a name and saves the equaliser's curve as a preset of the user's. It asks before it replaces one of
/// theirs, and stays open while the name can't be used or the file can't be written.
/// </summary>
public sealed partial class SavePresetWindow : Window
{
    private readonly EqualiserViewModel? _equaliser;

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
        NameBox.Text = equaliser.OwnPreset ?? "";
        Opened += (_, _) => FocusName();
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e) => _ = SaveAsync();

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private async Task SaveAsync()
    {
        if (_equaliser is null) return;
        var name = EqualiserPresetName.Tidy(NameBox.Text ?? "");
        if (ProblemWith(name) is { } problem)
        {
            Show(problem);
            return;
        }

        SaveButton.IsEnabled = false; // once is enough
        try
        {
            var (isSaved, existing) = await _equaliser.SavePresetAsync(name, replace: false);
            if (!isSaved)
            {
                if (await MessageDialog.AskYesNoAsync(this, Message.Format(Strings.EqualiserReplaceQuestion, ("name", existing))) != MessageAnswer.Yes)
                {
                    FocusName();
                    return;
                }

                await _equaliser.SavePresetAsync(name, replace: true);
            }

            Close();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Show(Message.Format(Strings.EqualiserPresetNotSaved, ("reason", ex.Message)));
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
        // Also the entry's name in the user's language, or the list would have it twice.
        PresetNameProblem.None => name.Equals(Strings.EqualiserManual, StringComparison.CurrentCultureIgnoreCase) ? Strings.EqualiserNameReserved : null,
        PresetNameProblem.Empty => Strings.EqualiserNameEmpty,
        PresetNameProblem.Character => Strings.EqualiserNameCharacter,
        PresetNameProblem.Dot => Strings.EqualiserNameDot,
        PresetNameProblem.TooLong => Strings.EqualiserNameTooLong,
        _ => Strings.EqualiserNameReserved,
    };
}

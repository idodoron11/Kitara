using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Kitara.App.Localisation;

namespace Kitara.App.Features.Messages;

/// <summary>The answers a <see cref="MessageDialog"/> can give.</summary>
public enum MessageAnswer
{
    Yes,
    No,
    Cancel,
    Ok,
}

/// <summary>
/// A modal question over a Kitara window, with its buttons, as the OS message box asks. Shown with
/// <see cref="AskYesNoCancelAsync"/> or <see cref="AskYesNoAsync"/>, or a notice with
/// <see cref="ShowAsync"/>; the buttons are named <c>YesButton</c>, <c>NoButton</c>,
/// <c>CancelButton</c> and <c>OkButton</c>.
/// </summary>
public sealed partial class MessageDialog : Window
{
    private MessageAnswer _answer = MessageAnswer.Cancel;

    public MessageDialog()
    {
        InitializeComponent();
    }

    /// <summary>The question shown.</summary>
    public string? Text => MessageText.Text;

    /// <summary>
    /// Asks <paramref name="text"/> over <paramref name="owner"/> with Yes (the default, Enter), No
    /// and Cancel (Escape), and completes with the answer; closing the box answers Cancel.
    /// </summary>
    public static async Task<MessageAnswer> AskYesNoCancelAsync(Window owner, string text)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var dialog = new MessageDialog();
        dialog.MessageText.Text = text;
        dialog.Add(MessageAnswer.Yes, Strings.Yes, isDefault: true);
        dialog.Add(MessageAnswer.No, Strings.No);
        dialog.Add(MessageAnswer.Cancel, Strings.Cancel, isCancel: true);
        await dialog.ShowDialog(owner);
        return dialog._answer;
    }

    /// <summary>
    /// Asks <paramref name="text"/> over <paramref name="owner"/> with Yes (the default, Enter) and No
    /// (Escape), and completes with the answer; closing the box answers No.
    /// </summary>
    public static async Task<MessageAnswer> AskYesNoAsync(Window owner, string text)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var dialog = new MessageDialog { _answer = MessageAnswer.No };
        dialog.MessageText.Text = text;
        dialog.Add(MessageAnswer.Yes, Strings.Yes, isDefault: true);
        dialog.Add(MessageAnswer.No, Strings.No, isCancel: true);
        await dialog.ShowDialog(owner);
        return dialog._answer;
    }

    /// <summary>
    /// Asks <paramref name="text"/>, with <paramref name="details"/> under it, over <paramref name="owner"/>
    /// with Yes (the default, Enter), No, and a check box named <c>OptionBox</c>. Completes with the
    /// answer and whether the box is ticked; closing the message (Escape) answers Cancel.
    /// </summary>
    public static async Task<(MessageAnswer Answer, bool IsOptionTicked)> AskYesNoAsync(Window owner, string text, string details, string option)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var dialog = new MessageDialog();
        dialog.MessageText.Text = text;
        dialog.DetailsText.Text = details;
        dialog.DetailsText.IsVisible = details.Length > 0;
        var box = new CheckBox { Name = "OptionBox", Content = option };
        dialog.Page.Children.Insert(dialog.Page.Children.IndexOf(dialog.Buttons), box);
        dialog.Add(MessageAnswer.Yes, Strings.Yes, isDefault: true);
        dialog.Add(MessageAnswer.No, Strings.No);
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) dialog.Close();
        };
        await dialog.ShowDialog(owner);
        return (dialog._answer, box.IsChecked == true);
    }

    /// <summary>Tells <paramref name="text"/> over <paramref name="owner"/> with OK (Enter or Escape), and completes when it closes.</summary>
    public static async Task ShowAsync(Window owner, string text)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var dialog = new MessageDialog();
        dialog.MessageText.Text = text;
        dialog.Add(MessageAnswer.Ok, Strings.Ok, isDefault: true, isCancel: true);
        await dialog.ShowDialog(owner);
    }

    private void Add(MessageAnswer answer, string label, bool isDefault = false, bool isCancel = false)
    {
        var button = new Button
        {
            Name = $"{answer}Button",
            Content = label,
            MinWidth = 80,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsDefault = isDefault,
            IsCancel = isCancel,
        };
        button.Click += (_, _) =>
        {
            _answer = answer;
            Close();
        };
        Buttons.Children.Add(button);
    }
}

using Avalonia.Controls;
using Avalonia.Layout;
using Kitara.App.Localisation;

namespace Kitara.App.Features.Messages;

/// <summary>The answers a <see cref="MessageDialog"/> can give.</summary>
public enum MessageAnswer
{
    Yes,
    No,
    Cancel,
}

/// <summary>
/// A modal question over a Kitara window, with its buttons, as the OS message box asks. Shown with
/// <see cref="AskYesNoCancelAsync"/>; the buttons are named <c>YesButton</c>, <c>NoButton</c> and <c>CancelButton</c>.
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

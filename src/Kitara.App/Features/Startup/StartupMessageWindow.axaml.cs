using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Kitara.App.Features.Startup;

/// <summary>A message Kitara cannot start past; OK (or closing the window) closes it. Built by <see cref="StartupFailure"/>.</summary>
public sealed partial class StartupMessageWindow : Window
{
    public StartupMessageWindow()
    {
        InitializeComponent();
    }

    /// <summary>The message shown.</summary>
    public string? Message
    {
        get => StartupMessageText.Text;
        set => StartupMessageText.Text = value;
    }

    private void OnOkClick(object? sender, RoutedEventArgs e) => Close();
}

using Avalonia.Controls;
using Avalonia.Input;
using Kitara.App.Localisation;
using Kitara.Audio;

namespace Kitara.App.Features.Equaliser;

/// <summary>
/// The equaliser window, over an <see cref="EqualiserViewModel"/>. It is shown beside the main window and doesn't block it;
/// every change is heard at once. Escape closes it.
/// </summary>
public sealed partial class EqualiserWindow : Window
{
    public EqualiserWindow()
    {
        InitializeComponent();
        HighestGain.Text = Decibels(EqualiserCurve.HighestGain);
        NoGain.Text = Decibels(0);
        LowestGain.Text = Decibels(-EqualiserCurve.HighestGain);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return; // the open preset list takes it first
        e.Handled = true;
        Close();
    }

    private static string Decibels(double gain) => Message.Format(Strings.EqualiserDecibels, ("gain", gain.ToString("+0;\u22120;0")));
}

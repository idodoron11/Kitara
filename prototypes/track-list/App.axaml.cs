using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace KitaraProto;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d)
        {
            RequestedThemeVariant = Program.Opts.Dark ? ThemeVariant.Dark : ThemeVariant.Light;
            d.MainWindow = new MainWindow();
        }
        base.OnFrameworkInitializationCompleted();
    }
}

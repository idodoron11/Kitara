using Avalonia.Controls;
namespace KitaraProto;
public partial class VariantC : UserControl
{
    public VariantC()
    {
        InitializeComponent();
        Caption.PointerPressed += (s, e) => (TopLevel.GetTopLevel(this) as MainWindow)?.CaptionPressed(s, e);
    }
}

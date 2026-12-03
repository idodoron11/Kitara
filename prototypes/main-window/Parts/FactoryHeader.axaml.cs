using Avalonia.Controls;
using Avalonia.Input;
namespace KitaraProto;
public partial class FactoryHeader : UserControl
{
    public FactoryHeader()
    {
        InitializeComponent();
        Caption.PointerPressed += (s, e) => (TopLevel.GetTopLevel(this) as MainWindow)?.CaptionPressed(s, e);
    }
}

using System.Windows;
using System.Windows.Threading;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace CryptoBook.MyControls;

public partial class AiAssistantPanel : System.Windows.Controls.UserControl
{
    public AiAssistantPanel()
    {
        InitializeComponent();
    }

    private void OpenQuestionActions(object sender, RoutedEventArgs e)
    {
        if(sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.IsOpen = true;
    }

    private void FocusQuestionEditor(object sender, RoutedEventArgs e)
    {
        if(sender is not TextBox editor) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if(!editor.IsVisible || !editor.Focus()) return;
            editor.CaretIndex = editor.Text.Length;
        }, DispatcherPriority.Input);
    }
}

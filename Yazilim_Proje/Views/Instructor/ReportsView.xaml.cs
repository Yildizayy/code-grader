using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ProgLab.Views.Instructor;

public partial class ReportsView : UserControl
{
    public ReportsView() => InitializeComponent();

    /// <summary>
    /// Sayfa kaydırılabilir bir alanın içinde olduğundan tablo fare tekerleğini yutmasın;
    /// tekerlek hareketini dıştaki kaydırma alanına iletir.
    /// </summary>
    private void ForwardMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not UIElement element) return;
        e.Handled = true;
        var forwarded = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = sender
        };
        (VisualTreeHelperParent(element) as UIElement)?.RaiseEvent(forwarded);
    }

    private static DependencyObject? VisualTreeHelperParent(DependencyObject d)
        => System.Windows.Media.VisualTreeHelper.GetParent(d);
}

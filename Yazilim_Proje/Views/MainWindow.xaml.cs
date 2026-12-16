using System.ComponentModel;
using System.Windows;
using ProgLab.ViewModels;

namespace ProgLab.Views;

public partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (DataContext is MainViewModel vm && !vm.ConfirmClose())
            e.Cancel = true;
        base.OnClosing(e);
    }
}

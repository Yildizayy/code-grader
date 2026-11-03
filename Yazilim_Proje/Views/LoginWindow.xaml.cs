using System.Windows;
using ProgLab.ViewModels;

namespace ProgLab.Views;

public partial class LoginWindow : Window
{
    public LoginWindow() => InitializeComponent();

    // PasswordBox binding desteklemediği için şifreyi VM'e elle aktarıyoruz.
    private void PwdBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is LoginViewModel vm) vm.Password = PwdBox.Password;
    }
}

using System.Windows;
using ProgLab.ViewModels;

namespace ProgLab.Views;

public partial class LoginWindow : Window
{
    public LoginWindow() => InitializeComponent();

    // PasswordBox WPF veri bağlamayı (binding) güvenlik gerekçesiyle doğrudan desteklemez.
    // Şifre değişimlerinde ViewModel alanlarını güncelliyoruz.
    private void PwdBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is LoginViewModel vm)
            vm.Password = PwdBox.Password;
    }

    private void RegPwdBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is LoginViewModel vm)
            vm.RegPassword = RegPwdBox.Password;
    }
}

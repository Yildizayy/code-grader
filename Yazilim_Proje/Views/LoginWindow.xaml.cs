using System.Windows;
using ProgLab.ViewModels;

namespace ProgLab.Views;

public partial class LoginWindow : Window
{
    public LoginWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is LoginViewModel vm)
        {
            vm.ClearPasswordBoxesRequested += () =>
            {
                PwdBox.Password = "";
                RegPwdBox.Password = "";
                RegConfirmPwdBox.Password = "";
                RegInstructorCodeBox.Password = "";
                ResetPwdBox.Password = "";
                ResetConfirmPwdBox.Password = "";
            };
        }
    }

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

    private void RegConfirmPwdBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is LoginViewModel vm)
            vm.RegConfirmPassword = RegConfirmPwdBox.Password;
    }

    private void RegInstructorCodeBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is LoginViewModel vm)
            vm.RegInstructorCode = RegInstructorCodeBox.Password;
    }

    private void ResetPwdBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is LoginViewModel vm)
            vm.ResetNewPassword = ResetPwdBox.Password;
    }

    private void ResetConfirmPwdBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is LoginViewModel vm)
            vm.ResetConfirmPassword = ResetConfirmPwdBox.Password;
    }
}

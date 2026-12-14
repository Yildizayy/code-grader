using System.Windows;
using ProgLab.Services;
using ProgLab.ViewModels;
using ProgLab.Views;

namespace ProgLab;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        new LoginWindow().Show();
        ShowLogin();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { AppServices.TcpClient.Disconnect(); } catch { }
        try { AppServices.TcpServer.Stop(); } catch { }
        base.OnExit(e);
    }

    private void ShowLogin()
    {
        AppServices.CurrentUser = null;
        var vm = new LoginViewModel();
        var login = new LoginWindow { DataContext = vm };
        vm.LoginSucceeded += user =>
        {
            var main = new MainWindow();
            main.DataContext = new MainViewModel(user, () => { main.Close(); ShowLogin(); });
            main.Show();
            login.Close();
        };
        login.Show();
    }
}

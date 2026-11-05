using System.Collections.Generic;
using System.Linq;
using System.Windows;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;
using ProgLab.ViewModels.Student;
using ProgLab.Views.Student;

namespace ProgLab;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShowLogin();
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

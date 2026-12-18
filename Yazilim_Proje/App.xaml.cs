using System.Windows;
using ProgLab.Core;
using ProgLab.Services;
using ProgLab.ViewModels;
using ProgLab.Views;

namespace ProgLab;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppServices.Logs.Log($"Ayarlar yüklendi: Sınav kilidi {(AppSettings.ExamLockEnabled ? "açık" : "kapalı")} (kaynak: {AppSettings.ExamLockSource}, klasör: {AppContext.BaseDirectory})" +
                             (AppSettings.LoadWarning == "" ? "" : $" - Uyarı: {AppSettings.LoadWarning}"));
        ShowLogin();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { ExamKioskGuard.DisableAll(); } catch { }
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
            // Önce giriş penceresi açılır: son pencere kapanırsa WPF uygulamayı tamamen kapatır
            main.DataContext = new MainViewModel(user, () => { ShowLogin(); main.Close(); });
            main.Show();
            login.Close();
        };
        login.Show();
    }
}

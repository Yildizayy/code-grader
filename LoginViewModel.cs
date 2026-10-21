using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels;

// KİŞİ 1: Giriş ekranı. TODO(Kişi 1): yanlış deneme sınırı, kayıt ol (opsiyonel), log kaydı.
public class LoginViewModel : ObservableObject
{
    private string _username = "";
    private string _error = "";

    public string Username { get => _username; set => Set(ref _username, value); }
    public string Password { get; set; } = "";
    public string Error { get => _error; set => Set(ref _error, value); }

    public ICommand LoginCommand { get; }
    public event Action<User>? LoginSucceeded;

    public LoginViewModel()
    {
        LoginCommand = new RelayCommand(DoLogin);
    }

    private void DoLogin()
    {
        var user = AppServices.Auth.Login(Username.Trim(), Password);
        if (user == null)
        {
            Error = "Kullanıcı adı veya şifre hatalı.";
            return;
        }
        AppServices.CurrentUser = user;
        AppServices.Logs.Log($"Giriş: {user.Username} ({user.Role})");
        LoginSucceeded?.Invoke(user);
    }
}

using System.Windows.Input;
using System.Windows.Threading;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels;

/// <summary>
/// Giriş ve Kayıt ekranı ViewModel'i (Kişi 1).
/// - Boş alan doğrulamaları
/// - PBKDF2 ile güvenli kimlik doğrulama
/// - Yanlış şifre denemelerinde geçici kilit (30 sn)
/// - Öğrenci kayıt modu
/// - Rol tabanlı oturum yönlendirmesi
/// </summary>
public class LoginViewModel : ObservableObject
{
    private string _username = "";
    private string _error = "";
    private string _info = "";
    private bool _isRegisterMode;

    // Kayıt alanları
    private string _regUsername = "";
    private string _regFullName = "";
    private string _regClassName = "";

    // Hatalı deneme kısıtlaması
    private int _failedAttempts;
    private DateTime? _lockoutEndTime;
    private readonly DispatcherTimer _lockoutTimer;
    private int _remainingLockoutSeconds;

    public string Username { get => _username; set => Set(ref _username, value); }
    public string Password { get; set; } = "";
    public string Error { get => _error; set => Set(ref _error, value); }
    public string Info { get => _info; set => Set(ref _info, value); }

    public bool IsRegisterMode
    {
        get => _isRegisterMode;
        set
        {
            if (Set(ref _isRegisterMode, value))
            {
                Error = "";
                Info = "";
                OnPropertyChanged(nameof(IsLoginMode));
            }
        }
    }

    public bool IsLoginMode => !IsRegisterMode;

    public string RegUsername { get => _regUsername; set => Set(ref _regUsername, value); }
    public string RegPassword { get; set; } = "";
    public string RegFullName { get => _regFullName; set => Set(ref _regFullName, value); }
    public string RegClassName { get => _regClassName; set => Set(ref _regClassName, value); }

    public ICommand LoginCommand { get; }
    public ICommand RegisterCommand { get; }
    public ICommand SwitchToRegisterCommand { get; }
    public ICommand SwitchToLoginCommand { get; }

    public event Action<User>? LoginSucceeded;

    public LoginViewModel()
    {
        LoginCommand = new RelayCommand(DoLogin);
        RegisterCommand = new RelayCommand(DoRegister);
        SwitchToRegisterCommand = new RelayCommand(() => IsRegisterMode = true);
        SwitchToLoginCommand = new RelayCommand(() => IsRegisterMode = false);

        _lockoutTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _lockoutTimer.Tick += LockoutTimer_Tick;
    }

    private void DoLogin()
    {
        Error = "";
        Info = "";

        // Kilit kontrolü
        if (_lockoutEndTime.HasValue && DateTime.Now < _lockoutEndTime.Value)
        {
            var remaining = (int)Math.Ceiling((_lockoutEndTime.Value - DateTime.Now).TotalSeconds);
            Error = $"Çok fazla hatalı deneme! Lütfen {remaining} saniye bekleyin.";
            return;
        }

        // Boş alan kontrolü
        if (string.IsNullOrWhiteSpace(Username))
        {
            Error = "Lütfen kullanıcı adınızı girin.";
            return;
        }

        if (string.IsNullOrEmpty(Password))
        {
            Error = "Lütfen şifrenizi girin.";
            return;
        }

        var user = AppServices.Auth.Login(Username.Trim(), Password);
        if (user == null)
        {
            _failedAttempts++;
            if (_failedAttempts >= 5)
            {
                _remainingLockoutSeconds = 30;
                _lockoutEndTime = DateTime.Now.AddSeconds(_remainingLockoutSeconds);
                _lockoutTimer.Start();
                Error = "5 kez hatalı giriş yapıldı. Güvenlik nedeniyle hesap 30 saniye kilitlendi.";
                AppServices.Logs.Log($"Hatalı giriş limiti aşıldı: '{Username}' (30 sn kilit)");
            }
            else
            {
                int remainingTries = 5 - _failedAttempts;
                Error = $"Kullanıcı adı veya şifre hatalı. (Kalan hak: {remainingTries})";
                AppServices.Logs.Log($"Başarısız giriş denemesi: '{Username}'");
            }
            return;
        }

        // Başarılı giriş
        _failedAttempts = 0;
        _lockoutEndTime = null;
        _lockoutTimer.Stop();

        AppServices.CurrentUser = user;
        AppServices.Logs.Log($"Başarılı giriş: {user.Username} - {user.FullName} ({user.Role})");
        LoginSucceeded?.Invoke(user);
    }

    private void DoRegister()
    {
        Error = "";
        Info = "";

        if (string.IsNullOrWhiteSpace(RegFullName))
        {
            Error = "Lütfen Adınızı ve Soyadınızı girin.";
            return;
        }

        if (string.IsNullOrWhiteSpace(RegUsername))
        {
            Error = "Lütfen bir kullanıcı adı belirleyin.";
            return;
        }

        if (string.IsNullOrWhiteSpace(RegPassword) || RegPassword.Length < 3)
        {
            Error = "Şifre en az 3 karakter olmalıdır.";
            return;
        }

        var (success, message) = AppServices.Auth.Register(
            RegUsername,
            RegPassword,
            RegFullName,
            UserRole.Student,
            RegClassName);

        if (!success)
        {
            Error = message;
            return;
        }

        // Kayıt başarılı -> Giriş ekranına yönlendir ve alanları doldur
        Username = RegUsername.Trim();
        IsRegisterMode = false;
        Info = message;
        AppServices.Logs.Log($"Yeni öğrenci kaydoldu: {RegUsername} ({RegFullName})");

        RegUsername = "";
        RegPassword = "";
        RegFullName = "";
        RegClassName = "";
    }

    private void LockoutTimer_Tick(object? sender, EventArgs e)
    {
        if (_lockoutEndTime.HasValue)
        {
            var remaining = (int)Math.Ceiling((_lockoutEndTime.Value - DateTime.Now).TotalSeconds);
            if (remaining <= 0)
            {
                _lockoutTimer.Stop();
                _lockoutEndTime = null;
                _failedAttempts = 0;
                Error = "Kilit süresi doldu. Tekrar giriş yapabilirsiniz.";
            }
            else
            {
                _remainingLockoutSeconds = remaining;
                Error = $"Çok fazla hatalı deneme! Lütfen {_remainingLockoutSeconds} saniye bekleyin.";
            }
        }
    }
}

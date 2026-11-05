using System.Windows.Input;
using System.Windows.Threading;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels;

/// <summary>
/// Giriş, Kayıt ve Şifremi Unuttum (Yeni Şifre Oluştur) ekranı ViewModel'i (Kişi 1).
/// </summary>
public class LoginViewModel : ObservableObject
{
    private string _username = "";
    private string _error = "";
    private string _info = "";
    private bool _isRegisterMode;
    private bool _isResetPasswordMode;

    // Kayıt alanları
    private string _regUsername = "";
    private string _regFirstName = "";
    private string _regLastName = "";
    private string _regEmail = "";
    private string _regClassName = "";

    // Şifre sıfırlama alanları
    private string _resetUsername = "";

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
                if (value) _isResetPasswordMode = false;
                Error = "";
                Info = "";
                OnPropertyChanged(nameof(IsResetPasswordMode));
                OnPropertyChanged(nameof(IsLoginMode));
            }
        }
    }

    public bool IsResetPasswordMode
    {
        get => _isResetPasswordMode;
        set
        {
            if (Set(ref _isResetPasswordMode, value))
            {
                if (value) _isRegisterMode = false;
                Error = "";
                Info = "";
                OnPropertyChanged(nameof(IsRegisterMode));
                OnPropertyChanged(nameof(IsLoginMode));
            }
        }
    }

    public bool IsLoginMode => !IsRegisterMode && !IsResetPasswordMode;

    // Kayıt Özellikleri
    public string RegUsername { get => _regUsername; set => Set(ref _regUsername, value); }
    public string RegFirstName { get => _regFirstName; set => Set(ref _regFirstName, value); }
    public string RegLastName { get => _regLastName; set => Set(ref _regLastName, value); }
    public string RegEmail { get => _regEmail; set => Set(ref _regEmail, value); }
    public string RegClassName { get => _regClassName; set => Set(ref _regClassName, value); }
    public string RegPassword { get; set; } = "";
    public string RegConfirmPassword { get; set; } = "";

    // Yeni Şifre Oluşturma Özellikleri
    public string ResetUsername { get => _resetUsername; set => Set(ref _resetUsername, value); }
    public string ResetNewPassword { get; set; } = "";
    public string ResetConfirmPassword { get; set; } = "";

    public ICommand LoginCommand { get; }
    public ICommand RegisterCommand { get; }
    public ICommand ResetPasswordCommand { get; }
    public ICommand SwitchToRegisterCommand { get; }
    public ICommand SwitchToLoginCommand { get; }
    public ICommand SwitchToResetPasswordCommand { get; }

    public event Action<User>? LoginSucceeded;
    public event Action? ClearPasswordBoxesRequested;

    public LoginViewModel()
    {
        LoginCommand = new RelayCommand(DoLogin);
        RegisterCommand = new RelayCommand(DoRegister);
        ResetPasswordCommand = new RelayCommand(DoResetPassword);
        SwitchToRegisterCommand = new RelayCommand(() =>
        {
            IsRegisterMode = true;
            ClearPasswordBoxesRequested?.Invoke();
        });
        SwitchToLoginCommand = new RelayCommand(() =>
        {
            IsRegisterMode = false;
            IsResetPasswordMode = false;
            ClearPasswordBoxesRequested?.Invoke();
        });
        SwitchToResetPasswordCommand = new RelayCommand(() =>
        {
            ResetUsername = Username.Trim();
            IsResetPasswordMode = true;
            ClearPasswordBoxesRequested?.Invoke();
        });

        _lockoutTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _lockoutTimer.Tick += LockoutTimer_Tick;
    }

    private void DoLogin()
    {
        Error = "";
        Info = "";

        if (_lockoutEndTime.HasValue && DateTime.Now < _lockoutEndTime.Value)
        {
            var remaining = (int)Math.Ceiling((_lockoutEndTime.Value - DateTime.Now).TotalSeconds);
            Error = $"Çok fazla hatalı deneme! Lütfen {remaining} saniye bekleyin.";
            return;
        }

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

        if (string.IsNullOrWhiteSpace(RegFirstName))
        {
            Error = "Lütfen Adınızı girin.";
            return;
        }

        if (string.IsNullOrWhiteSpace(RegLastName))
        {
            Error = "Lütfen Soyadınızı girin.";
            return;
        }

        if (string.IsNullOrWhiteSpace(RegEmail) || !RegEmail.Contains('@'))
        {
            Error = "Lütfen geçerli bir e-posta adresi girin.";
            return;
        }

        if (string.IsNullOrWhiteSpace(RegClassName))
        {
            Error = "Lütfen öğrenci numaranızı girin.";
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

        if (RegPassword != RegConfirmPassword)
        {
            Error = "Şifre ve şifre tekrarı eşleşmiyor.";
            return;
        }

        string fullName = $"{RegFirstName.Trim()} {RegLastName.Trim()}";

        var (success, message) = AppServices.Auth.Register(
            RegUsername,
            RegPassword,
            fullName,
            UserRole.Student,
            RegClassName,
            RegEmail);

        if (!success)
        {
            Error = message;
            return;
        }

        Username = RegUsername.Trim();
        IsRegisterMode = false;
        Info = message;
        AppServices.Logs.Log($"Yeni öğrenci kaydoldu: {RegUsername} ({fullName}, Öğrenci No: {RegClassName}, {RegEmail})");

        RegUsername = "";
        RegFirstName = "";
        RegLastName = "";
        RegEmail = "";
        RegClassName = "";
        RegPassword = "";
        RegConfirmPassword = "";
        ClearPasswordBoxesRequested?.Invoke();
    }

    private void DoResetPassword()
    {
        Error = "";
        Info = "";

        if (string.IsNullOrWhiteSpace(ResetUsername))
        {
            Error = "Lütfen kullanıcı adınızı girin.";
            return;
        }

        if (string.IsNullOrWhiteSpace(ResetNewPassword) || ResetNewPassword.Length < 3)
        {
            Error = "Yeni şifre en az 3 karakter olmalıdır.";
            return;
        }

        if (!string.IsNullOrEmpty(ResetConfirmPassword) && ResetNewPassword != ResetConfirmPassword)
        {
            Error = "Yeni şifre ve şifre tekrarı eşleşmiyor.";
            return;
        }

        var (success, message) = AppServices.Auth.ResetPassword(ResetUsername, ResetNewPassword);
        if (!success)
        {
            Error = message;
            return;
        }

        Username = ResetUsername.Trim();
        IsResetPasswordMode = false;
        Info = message;
        AppServices.Logs.Log($"Şifre yenilendi: '{ResetUsername.Trim()}'");

        ResetUsername = "";
        ResetNewPassword = "";
        ResetConfirmPassword = "";
        ClearPasswordBoxesRequested?.Invoke();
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

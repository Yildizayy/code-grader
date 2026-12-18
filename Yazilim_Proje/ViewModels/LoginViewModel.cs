using System;
using System.Windows.Input;
using System.Windows.Threading;
using ProgLab.Core;
using ProgLab.Data;
using ProgLab.Models;
using ProgLab.Network;
using ProgLab.Services;

namespace ProgLab.ViewModels;

/// <summary>
/// Giriş, yeni kullanıcı kaydı ve şifre sıfırlama ekranının ViewModel'i.
/// Öğrenci ve eğitmen sekmelerini, yetki kodu doğrulamasını ve hatalı deneme kilidini yönetir.
/// </summary>
public class LoginViewModel : ObservableObject
{
    /// <summary>
    /// Eğitmen hesabı oluşturabilmek için gereken kurum/bölüm doğrulama anahtarı.
    /// Öğrencilerin yetkisiz şekilde eğitmen hesabı açmasını engeller.
    /// </summary>
    public const string InstructorAccessKey = AppServices.InstructorAccessKey;

    private UserRole _selectedRole = UserRole.Student;
    private string _username = "";
    private string _error = "";
    private string _info = "";
    private bool _isRegisterMode;
    private bool _isResetPasswordMode;

    private string _regUsername = "";
    private string _regFirstName = "";
    private string _regLastName = "";
    private string _regEmail = "";
    private string _regClassName = "";

    private string _resetUsername = "";
    private string _resetVerification = "";

    // Art arda 5 başarısız girişten sonra geçici bekleme süresi uygulamak için kullanılır
    private int _failedAttempts;
    private DateTime? _lockoutEndTime;
    private readonly DispatcherTimer _lockoutTimer;
    private int _remainingLockoutSeconds;

    public UserRole SelectedRole
    {
        get => _selectedRole;
        set
        {
            if (Set(ref _selectedRole, value))
            {
                Error = "";
                Info = "";
                NotifyRolePropertiesChanged();
            }
        }
    }

    public bool IsStudentSelected => SelectedRole == UserRole.Student;
    public bool IsInstructorSelected => SelectedRole == UserRole.Instructor;

    public string LoginTitle => IsInstructorSelected ? "Eğitmen Girişi" : "Öğrenci Girişi";
    public string LoginSubtitle => IsInstructorSelected
        ? "Soru bankası, sınav yönetimi ve sonuç paneli için giriş yapın"
        : "Programlama Laboratuvarı sınav sistemine öğrenci olarak giriş yapın";
    public string LoginButtonText => IsInstructorSelected ? "Eğitmen Olarak Giriş Yap" : "Öğrenci Olarak Giriş Yap";
    public string PrimaryButtonColor => IsInstructorSelected ? "#1E3A8A" : "#2563EB";
    public string SwitchRegisterText => IsInstructorSelected
        ? "Hesabınız yok mu? Yetki Kodu ile Eğitmen Kaydı Yapın"
        : "Hesabınız yok mu? Öğrenci Kaydı Yapın";

    public string RegisterTitle => IsInstructorSelected ? "Yeni Eğitmen Kaydı" : "Yeni Öğrenci Kaydı";
    public string RegisterSubtitle => IsInstructorSelected
        ? "Kurum yetki anahtarınız ile eğitmen hesabı oluşturun"
        : "Laboratuvar sınav sistemine öğrenci olarak kayıt olun";
    public string RegisterButtonText => IsInstructorSelected ? "Eğitmen Kaydını Tamamla" : "Öğrenci Kaydını Tamamla";

    public string StudentTabBackground => IsStudentSelected ? "#2563EB" : "Transparent";
    public string StudentTabForeground => IsStudentSelected ? "White" : "#475569";
    public string InstructorTabBackground => IsInstructorSelected ? "#1E3A8A" : "Transparent";
    public string InstructorTabForeground => IsInstructorSelected ? "White" : "#475569";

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

    public string RegUsername { get => _regUsername; set => Set(ref _regUsername, value); }
    public string RegFirstName { get => _regFirstName; set => Set(ref _regFirstName, value); }
    public string RegLastName { get => _regLastName; set => Set(ref _regLastName, value); }
    public string RegEmail { get => _regEmail; set => Set(ref _regEmail, value); }
    public string RegClassName { get => _regClassName; set => Set(ref _regClassName, value); }
    public string RegPassword { get; set; } = "";
    public string RegConfirmPassword { get; set; } = "";
    public string RegInstructorCode { get; set; } = "";

    public string ResetUsername { get => _resetUsername; set => Set(ref _resetUsername, value); }
    public string ResetVerification { get => _resetVerification; set => Set(ref _resetVerification, value); }
    public string ResetNewPassword { get; set; } = "";
    public string ResetConfirmPassword { get; set; } = "";

    public ICommand SelectStudentRoleCommand { get; }
    public ICommand SelectInstructorRoleCommand { get; }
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
        SelectStudentRoleCommand = new RelayCommand(() => SelectedRole = UserRole.Student);
        SelectInstructorRoleCommand = new RelayCommand(() => SelectedRole = UserRole.Instructor);

        LoginCommand = new RelayCommand(async () => await DoLoginAsync());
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
            ResetVerification = "";
            IsResetPasswordMode = true;
            ClearPasswordBoxesRequested?.Invoke();
        });

        _lockoutTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _lockoutTimer.Tick += LockoutTimer_Tick;
    }

    private void NotifyRolePropertiesChanged()
    {
        OnPropertyChanged(nameof(IsStudentSelected));
        OnPropertyChanged(nameof(IsInstructorSelected));
        OnPropertyChanged(nameof(LoginTitle));
        OnPropertyChanged(nameof(LoginSubtitle));
        OnPropertyChanged(nameof(LoginButtonText));
        OnPropertyChanged(nameof(PrimaryButtonColor));
        OnPropertyChanged(nameof(SwitchRegisterText));
        OnPropertyChanged(nameof(RegisterTitle));
        OnPropertyChanged(nameof(RegisterSubtitle));
        OnPropertyChanged(nameof(RegisterButtonText));
        OnPropertyChanged(nameof(StudentTabBackground));
        OnPropertyChanged(nameof(StudentTabForeground));
        OnPropertyChanged(nameof(InstructorTabBackground));
        OnPropertyChanged(nameof(InstructorTabForeground));
    }

    private bool _isLoggingIn;

    private async Task DoLoginAsync()
    {
        if (_isLoggingIn) return;
        _isLoggingIn = true;
        try { await LoginCoreAsync(); }
        finally { _isLoggingIn = false; }
    }

    private async Task LoginCoreAsync()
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

        string username = Username.Trim(), password = Password;
        var user = AppServices.Auth.Login(username, password);

        // Hesap bu bilgisayarda yoksa öğrenci onu başka bir bilgisayarda açmış olabilir: eğitmen sunucusuna sor
        if (user == null && SelectedRole == UserRole.Student &&
            string.IsNullOrEmpty(SqliteAuthService.GetUserSyncDtoByUsername(username)?.PasswordSalt))
        {
            Info = "Hesap bu bilgisayarda yok, eğitmen sunucusunda aranıyor...";
            bool imported = await AppServices.TcpClient.TryImportAccountAsync(username, password);
            Info = "";
            if (imported)
                user = AppServices.Auth.Login(username, password);
        }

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

        // Kullanıcı bilgisi doğru olsa bile seçilen giriş sekmesiyle hesap rolü uyuşmuyorsa oturum açtırılmaz
        if (user.Role != SelectedRole)
        {
            if (SelectedRole == UserRole.Instructor && user.Role == UserRole.Student)
            {
                Error = "Yetkisiz Giriş: Öğrenci hesabıyla Eğitmen Girişi yapılamaz! Lütfen 'Öğrenci Girişi' sekmesini seçin.";
                AppServices.Logs.Log($"Rol uyuşmazlığı engellendi: '{user.Username}' öğrenci hesabıyla Eğitmen Girişi denedi.");
            }
            else
            {
                Error = "Rol Uyuşmazlığı: Bu hesap bir eğitmen hesabıdır. Lütfen üstten 'Eğitmen Girişi' sekmesini seçin.";
                AppServices.Logs.Log($"Rol uyuşmazlığı engellendi: '{user.Username}' eğitmen hesabıyla Öğrenci Girişi denedi.");
            }
            return;
        }

        _failedAttempts = 0;
        _lockoutEndTime = null;
        _lockoutTimer.Stop();

        AppServices.CurrentUser = user;
        if (user.Role == UserRole.Student)
            AppServices.TcpClient.SetSessionCredentials(user.Username, password);
        Password = "";
        ClearPasswordBoxesRequested?.Invoke();
        string roleLabel = user.Role == UserRole.Instructor ? "Eğitmen" : "Öğrenci";
        AppServices.Logs.Log($"Başarılı giriş ({roleLabel}): {user.Username} - {user.FullName}");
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

        if (IsStudentSelected && string.IsNullOrWhiteSpace(RegClassName))
        {
            Error = "Lütfen öğrenci numaranızı girin.";
            return;
        }

        if (IsInstructorSelected)
        {
            if (string.IsNullOrWhiteSpace(RegInstructorCode))
            {
                Error = "Eğitmen kaydı için lütfen Eğitmen Yetki Kodunu girin.";
                return;
            }

            if (!string.Equals(RegInstructorCode.Trim(), InstructorAccessKey, StringComparison.Ordinal) &&
                !string.Equals(RegInstructorCode.Trim(), AppServices.AdminAccessKey, StringComparison.Ordinal))
            {
                Error = "Eğitmen Yetki Kodu hatalı! Yetkisiz eğitmen kaydı engellendi.";
                AppServices.Logs.Log($"Yetkisiz eğitmen kayıt denemesi engellendi: '{RegUsername.Trim()}' (Hatalı yetki kodu)");
                return;
            }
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
        UserRole targetRole = SelectedRole;
        bool isAdmin = IsInstructorSelected &&
                       string.Equals(RegInstructorCode.Trim(), AppServices.AdminAccessKey, StringComparison.Ordinal);
        string? classOrDept = IsStudentSelected ? RegClassName : null;

        var (success, message) = AppServices.Auth.Register(
            RegUsername,
            RegPassword,
            fullName,
            targetRole,
            classOrDept,
            RegEmail,
            isAdmin);

        if (!success)
        {
            Error = message;
            return;
        }

        string savedUsername = RegUsername.Trim();
        var syncDto = SqliteAuthService.GetUserSyncDtoByUsername(savedUsername) ?? new UserSyncDto
        {
            FullName = fullName,
            Username = savedUsername,
            Email = RegEmail.Trim(),
            StudentNumber = IsStudentSelected ? RegClassName.Trim() : "",
            Role = targetRole
        };
        _ = AppServices.TcpClient.TrySyncUserInBackgroundAsync(syncDto);

        Username = savedUsername;
        IsRegisterMode = false;
        Info = targetRole != UserRole.Instructor ? message
            : isAdmin ? "Yönetici kaydı oluşturuldu. 'Eğitmen Girişi' sekmesinden giriş yapabilirsiniz."
            : "Eğitmen kaydı başarıyla oluşturuldu. Eğitmen olarak giriş yapabilirsiniz.";

        if (targetRole == UserRole.Instructor)
        {
            AppServices.Logs.Log($"Yeni {(isAdmin ? "yönetici" : "eğitmen")} kaydoldu: {savedUsername} ({fullName}, {RegEmail})");
        }
        else
        {
            AppServices.Logs.Log($"Yeni öğrenci kaydoldu: {savedUsername} ({fullName}, Öğrenci No: {RegClassName}, {RegEmail})");
        }

        RegUsername = "";
        RegFirstName = "";
        RegLastName = "";
        RegEmail = "";
        RegClassName = "";
        RegPassword = "";
        RegConfirmPassword = "";
        RegInstructorCode = "";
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

        if (string.IsNullOrWhiteSpace(ResetVerification))
        {
            Error = "Lütfen doğrulama için kayıtlı e-posta adresinizi (eğitmenler için yetki kodunu) girin.";
            return;
        }

        if (string.IsNullOrWhiteSpace(ResetNewPassword) || ResetNewPassword.Length < 3)
        {
            Error = "Yeni şifre en az 3 karakter olmalıdır.";
            return;
        }

        if (string.IsNullOrEmpty(ResetConfirmPassword))
        {
            Error = "Lütfen yeni şifrenizi tekrar girin.";
            return;
        }

        if (ResetNewPassword != ResetConfirmPassword)
        {
            Error = "Yeni şifre ve şifre tekrarı eşleşmiyor.";
            return;
        }

        var (success, message) = AppServices.Auth.ResetPassword(ResetUsername, ResetVerification, ResetNewPassword);
        if (!success)
        {
            AppServices.Logs.Log($"Başarısız şifre sıfırlama denemesi: '{ResetUsername.Trim()}' ({message})");
            Error = message;
            return;
        }

        Username = ResetUsername.Trim();
        IsResetPasswordMode = false;
        Info = message;
        AppServices.Logs.Log($"Şifre yenilendi: '{ResetUsername.Trim()}'");

        ResetUsername = "";
        ResetVerification = "";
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

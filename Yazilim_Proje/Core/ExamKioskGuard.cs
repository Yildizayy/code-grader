using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using ProgLab.Services;

namespace ProgLab.Core;

/// <summary>
/// Yalnızca öğrenci aktif bir sınav çözerken pencereyi tam ekran kilidine alır:
/// görev çubuğunu örter, pencerenin alta alınmasını (minimize/restore) engeller,
/// Alt+Tab / Win / Ctrl+Esc / Alt+Esc / Alt+F4 gibi uygulama değiştirme kısayollarını
/// devre dışı bırakır ve odağın başka bir programa kaçmasını önler.
/// Sınav bittiğinde, pencere kapandığında veya uygulama çıktığında tüm ayarları eski haline döndürür.
/// </summary>
public sealed class ExamKioskGuard : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSCOMMAND = 0x0112;

    private const int SC_SIZE = 0xF000;
    private const int SC_MOVE = 0xF010;
    private const int SC_MINIMIZE = 0xF020;
    private const int SC_RESTORE = 0xF120;

    private const int VK_TAB = 0x09;
    private const int VK_CONTROL = 0x11;
    private const int VK_ESCAPE = 0x1B;
    private const int VK_SPACE = 0x20;
    private const int VK_LWIN = 0x5B;
    private const int VK_RWIN = 0x5C;
    private const int VK_F4 = 0x73;

    private const uint LLKHF_ALTDOWN = 0x20;
    private const int SW_SHOWMAXIMIZED = 3;

    private static readonly object ActiveGuardsLock = new();
    private static readonly HashSet<ExamKioskGuard> ActiveGuards = new();

    private readonly Window _window;
    private readonly LowLevelKeyboardProc _keyboardProc;

    private bool _isEnabled;
    private bool _isRestoringFocus;
    private long _lastViolationLogTick;
    private IntPtr _keyboardHookHandle = IntPtr.Zero;
    private HwndSource? _hwndSource;

    // Sınav bitiminde geri yüklenecek önceki pencere durumu
    private WindowStyle _savedWindowStyle;
    private ResizeMode _savedResizeMode;
    private WindowState _savedWindowState;
    private bool _savedTopmost;
    private double _savedLeft;
    private double _savedTop;
    private double _savedWidth;
    private double _savedHeight;

    public bool IsEnabled => _isEnabled;

    public ExamKioskGuard(Window window)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _keyboardProc = KeyboardHookCallback;
    }

    /// <summary>Öğrenci sınav kilidini etkinleştirir (tam ekran + görev çubuğu örtme + kısayol ve odak koruması).</summary>
    public void Enable()
    {
        if (_isEnabled)
            return;

        _savedWindowStyle = _window.WindowStyle;
        _savedResizeMode = _window.ResizeMode;
        _savedWindowState = _window.WindowState;
        _savedTopmost = _window.Topmost;
        _savedLeft = _window.Left;
        _savedTop = _window.Top;
        _savedWidth = _window.Width;
        _savedHeight = _window.Height;

        _isEnabled = true;
        lock (ActiveGuardsLock)
        {
            ActiveGuards.Add(this);
        }

        // WPF'te pencere zaten Maximized iken WindowStyle=None yapıldığında görev çubuğu görünür kalabilir;
        // Normal -> Maximized geçişiyle pencerenin görev çubuğunu da tamamen örtmesi garanti edilir.
        _window.Topmost = true;
        _window.ResizeMode = ResizeMode.NoResize;
        _window.WindowStyle = WindowStyle.None;
        if (_window.WindowState == WindowState.Maximized)
            _window.WindowState = WindowState.Normal;
        _window.WindowState = WindowState.Maximized;

        AttachWindowMessageHook();
        InstallKeyboardHook();

        _window.StateChanged += OnWindowStateChanged;
        _window.Deactivated += OnWindowDeactivated;

        BringWindowToFront();
    }

    /// <summary>Sınav kilidini kaldırır ve pencereyi/kısayolları tamamen normal haline döndürür.</summary>
    public void Disable()
    {
        if (!_isEnabled)
            return;

        _isEnabled = false;
        lock (ActiveGuardsLock)
        {
            ActiveGuards.Remove(this);
        }

        _window.StateChanged -= OnWindowStateChanged;
        _window.Deactivated -= OnWindowDeactivated;

        UninstallKeyboardHook();
        DetachWindowMessageHook();

        try
        {
            _window.Topmost = _savedTopmost;
            _window.WindowStyle = _savedWindowStyle;
            _window.ResizeMode = _savedResizeMode;

            if (_savedWindowState == WindowState.Maximized)
            {
                _window.WindowState = WindowState.Normal;
                _window.WindowState = WindowState.Maximized;
            }
            else
            {
                _window.WindowState = _savedWindowState;
                if (!double.IsNaN(_savedLeft) && !double.IsNaN(_savedTop))
                {
                    _window.Left = _savedLeft;
                    _window.Top = _savedTop;
                }
                if (_savedWidth > 0 && _savedHeight > 0)
                {
                    _window.Width = _savedWidth;
                    _window.Height = _savedHeight;
                }
            }
        }
        catch
        {
            // Pencere kapanıyorsa görsel durum geri yüklemesi atlanabilir
        }
    }

    public void Dispose() => Disable();

    /// <summary>Uygulama kapanırken açık kalmış herhangi bir kilit/klavye kancası varsa güvenli şekilde serbest bırakır.</summary>
    public static void DisableAll()
    {
        ExamKioskGuard[] snapshot;
        lock (ActiveGuardsLock)
        {
            snapshot = new ExamKioskGuard[ActiveGuards.Count];
            ActiveGuards.CopyTo(snapshot);
        }

        foreach (var guard in snapshot)
        {
            try { guard.Disable(); } catch { }
        }
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (!_isEnabled)
            return;

        if (_window.WindowState != WindowState.Maximized)
        {
            _window.WindowState = WindowState.Maximized;
            BringWindowToFront();
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (!_isEnabled || _isRestoringFocus)
            return;

        // Kendi uygulamamıza ait bir pencere (ör. MessageBox uyarı/onay kutusu) açıldıysa odağı geri çalma
        if (IsForegroundWindowInCurrentProcess())
            return;

        long nowTick = Environment.TickCount64;
        if (nowTick - _lastViolationLogTick > 5000)
        {
            _lastViolationLogTick = nowTick;
            try
            {
                string userLabel = AppServices.CurrentUser?.Username ?? "Öğrenci";
                AppServices.Logs.Log($"Sınav ekran kilidi uyarısı: '{userLabel}' sınav sırasında başka pencereye geçmeye çalıştı; sınav penceresi tekrar öne alındı.");
            }
            catch { }
        }

        _isRestoringFocus = true;
        _window.Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                if (_isEnabled && !IsForegroundWindowInCurrentProcess())
                {
                    BringWindowToFront();
                }
            }
            finally
            {
                _isRestoringFocus = false;
            }
        }));
    }

    private void BringWindowToFront()
    {
        try
        {
            if (_window.WindowState != WindowState.Maximized)
                _window.WindowState = WindowState.Maximized;

            _window.Topmost = true;
            _window.Activate();
            _window.Focus();

            IntPtr hwnd = new WindowInteropHelper(_window).Handle;
            if (hwnd != IntPtr.Zero)
            {
                ShowWindow(hwnd, SW_SHOWMAXIMIZED);
                SetForegroundWindow(hwnd);
            }
        }
        catch { }
    }

    private void AttachWindowMessageHook()
    {
        IntPtr hwnd = new WindowInteropHelper(_window).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);
    }

    private void DetachWindowMessageHook()
    {
        if (_hwndSource != null)
        {
            try { _hwndSource.RemoveHook(WndProc); } catch { }
            _hwndSource = null;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_isEnabled && msg == WM_SYSCOMMAND)
        {
            int command = wParam.ToInt32() & 0xFFF0;
            if (command is SC_MINIMIZE or SC_RESTORE or SC_MOVE or SC_SIZE)
            {
                handled = true;
                return IntPtr.Zero;
            }
        }

        return IntPtr.Zero;
    }

    private void InstallKeyboardHook()
    {
        if (_keyboardHookHandle != IntPtr.Zero)
            return;

        try
        {
            using var curProcess = Process.GetCurrentProcess();
            using var curModule = curProcess.MainModule;
            IntPtr moduleHandle = curModule != null ? GetModuleHandle(curModule.ModuleName) : IntPtr.Zero;
            _keyboardHookHandle = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, moduleHandle, 0);
        }
        catch
        {
            _keyboardHookHandle = IntPtr.Zero;
        }
    }

    private void UninstallKeyboardHook()
    {
        if (_keyboardHookHandle != IntPtr.Zero)
        {
            try { UnhookWindowsHookEx(_keyboardHookHandle); } catch { }
            _keyboardHookHandle = IntPtr.Zero;
        }
    }

    /// <summary>
    /// Uygulama değiştirme ve pencereyi alta alma kısayollarını engeller;
    /// kod yazma için gereken tüm normal tuşlara, Tab'a ve Türkçe klavye AltGr ({ } [ ] \ # |) kombinasyonlarına dokunmaz.
    /// </summary>
    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _isEnabled)
        {
            int msg = wParam.ToInt32();
            if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
            {
                var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                int vkCode = (int)info.vkCode;
                bool altDown = (info.flags & LLKHF_ALTDOWN) != 0;
                bool ctrlDown = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;

                bool block =
                    vkCode == VK_LWIN ||
                    vkCode == VK_RWIN ||
                    (altDown && vkCode == VK_TAB) ||
                    (altDown && vkCode == VK_ESCAPE) ||
                    (altDown && vkCode == VK_F4) ||
                    (altDown && vkCode == VK_SPACE) ||
                    (ctrlDown && vkCode == VK_ESCAPE);

                if (block)
                    return (IntPtr)1;
            }
        }

        return CallNextHookEx(_keyboardHookHandle, nCode, wParam, lParam);
    }

    private static bool IsForegroundWindowInCurrentProcess()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero)
            return false;

        _ = GetWindowThreadProcessId(fg, out uint fgPid);
        return fgPid == (uint)Environment.ProcessId;
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
}

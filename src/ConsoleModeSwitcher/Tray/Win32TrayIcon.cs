using System.Runtime.InteropServices;

namespace ConsoleModeSwitcher.Tray;

internal readonly record struct Win32TrayMenuEntry(
    string Text,
    int CommandId,
    bool IsChecked = false,
    bool IsSeparator = false,
    bool IsEnabled = true);

internal sealed class Win32TrayIcon : IDisposable
{
    private const uint NIM_ADD = 0;
    private const uint NIM_MODIFY = 1;
    private const uint NIM_DELETE = 2;

    private const uint NIF_MESSAGE = 0x1;
    private const uint NIF_ICON = 0x2;
    private const uint NIF_TIP = 0x4;
    private const uint NIF_SHOWTIP = 0x80;

    private const uint WM_APP = 0x8000;
    private const uint WM_TRAYICON = WM_APP + 1;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_NULL = 0x0000;

    private const uint MF_STRING = 0x0;
    private const uint MF_SEPARATOR = 0x800;
    private const uint MF_CHECKED = 0x8;
    private const uint MF_GRAYED = 0x1;

    private const uint TPM_RIGHTBUTTON = 0x2;
    private const uint TPM_RIGHTALIGN = 0x8;
    private const uint TPM_BOTTOMALIGN = 0x20;
    private const uint TPM_NONOTIFY = 0x80;
    private const uint TPM_RETURNCMD = 0x100;

    private const uint NID_ID = 1;
    private const int IDI_APPLICATION = 32512;

    private readonly WndProcDelegate _wndProcDelegate;

    private IntPtr _hWnd;
    private IntPtr _hInstance;
    private IntPtr _hIcon;
    private bool _ownsIcon;
    private string _className = string.Empty;
    private string _tooltip = string.Empty;
    private uint _taskbarCreatedMessage;
    private bool _added;
    private bool _disposed;

    public Win32TrayIcon()
    {
        _wndProcDelegate = WndProc;
    }

    public event Action? LeftClicked;

    public event Action<int>? CommandInvoked;

    public Func<IReadOnlyList<Win32TrayMenuEntry>>? MenuFactory { get; set; }

    public void Show(string tooltip)
    {
        _tooltip = TruncateTooltip(tooltip);

        if (!EnsureWindow())
        {
            return;
        }

        LoadIcon();
        AddOrUpdateIcon(add: true);
    }

    public void UpdateTooltip(string tooltip)
    {
        _tooltip = TruncateTooltip(tooltip);

        if (_hWnd == IntPtr.Zero || !_added)
        {
            return;
        }

        UpdateIcon(add: false);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_hWnd != IntPtr.Zero && _added)
        {
            var data = CreateIconData();
            _ = Shell_NotifyIconW(NIM_DELETE, ref data);
            _added = false;
        }

        if (_hWnd != IntPtr.Zero)
        {
            _ = DestroyWindow(_hWnd);
            _hWnd = IntPtr.Zero;
        }

        if (!string.IsNullOrEmpty(_className) && _hInstance != IntPtr.Zero)
        {
            _ = UnregisterClassW(_className, _hInstance);
        }

        if (_ownsIcon && _hIcon != IntPtr.Zero)
        {
            _ = DestroyIcon(_hIcon);
        }

        _hIcon = IntPtr.Zero;
        _ownsIcon = false;
    }

    private bool EnsureWindow()
    {
        if (_hWnd != IntPtr.Zero)
        {
            return true;
        }

        _hInstance = GetModuleHandleW(null);
        _className = $"ConsoleModeSwitcherTray_{Environment.ProcessId}";

        var wndClass = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
            hInstance = _hInstance,
            lpszClassName = _className,
        };

        if (RegisterClassExW(ref wndClass) == 0)
        {
            AppLogger.Error($"Failed to register tray window class (error {Marshal.GetLastWin32Error()}).");
            return false;
        }

        _hWnd = CreateWindowExW(
            0,
            _className,
            string.Empty,
            0,
            0,
            0,
            0,
            0,
            IntPtr.Zero,
            IntPtr.Zero,
            _hInstance,
            IntPtr.Zero);

        if (_hWnd == IntPtr.Zero)
        {
            AppLogger.Error($"Failed to create tray window (error {Marshal.GetLastWin32Error()}).");
            _ = UnregisterClassW(_className, _hInstance);
            return false;
        }

        _taskbarCreatedMessage = RegisterWindowMessageW("TaskbarCreated");
        return true;
    }

    private void LoadIcon()
    {
        if (_hIcon != IntPtr.Zero)
        {
            return;
        }

        var processPath = Environment.ProcessPath;

        if (!string.IsNullOrWhiteSpace(processPath))
        {
            var smallIcons = new IntPtr[1];
            var extracted = ExtractIconExW(processPath, 0, null, smallIcons, 1);

            if (extracted > 0 && smallIcons[0] != IntPtr.Zero)
            {
                _hIcon = smallIcons[0];
                _ownsIcon = true;
                return;
            }
        }

        _hIcon = LoadIconW(IntPtr.Zero, (IntPtr)IDI_APPLICATION);
        _ownsIcon = false;
    }

    private void AddOrUpdateIcon(bool add)
    {
        var data = CreateIconData();
        var success = Shell_NotifyIconW(add ? NIM_ADD : NIM_MODIFY, ref data);

        if (!success && add)
        {
            success = Shell_NotifyIconW(NIM_MODIFY, ref data);
        }

        if (success)
        {
            _added = true;
        }
        else
        {
            AppLogger.Error($"Failed to add the tray icon (error {Marshal.GetLastWin32Error()}).");
        }
    }

    private void UpdateIcon(bool add)
    {
        var data = CreateIconData();
        var success = Shell_NotifyIconW(add ? NIM_ADD : NIM_MODIFY, ref data);

        if (!success && add)
        {
            success = Shell_NotifyIconW(NIM_MODIFY, ref data);
        }

        if (!success)
        {
            AppLogger.Error($"Failed to update the tray icon (error {Marshal.GetLastWin32Error()}).");
        }
    }

    private NOTIFYICONDATAW CreateIconData()
    {
        return new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hWnd,
            uID = NID_ID,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP,
            uCallbackMessage = WM_TRAYICON,
            hIcon = _hIcon,
            szTip = _tooltip,
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
        };
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (_taskbarCreatedMessage != 0 && msg == _taskbarCreatedMessage)
            {
                _added = false;
                AddOrUpdateIcon(add: true);
                return IntPtr.Zero;
            }

            if (msg == WM_TRAYICON)
            {
                var mouseMessage = (uint)lParam.ToInt64() & 0xFFFF;

                switch (mouseMessage)
                {
                    case WM_LBUTTONUP:
                        LeftClicked?.Invoke();
                        break;
                    case WM_RBUTTONUP:
                        ShowMenu();
                        break;
                }

                return IntPtr.Zero;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Tray window procedure failed", ex);
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        if (_hWnd == IntPtr.Zero || MenuFactory is null)
        {
            return;
        }

        var entries = MenuFactory();
        if (entries.Count == 0)
        {
            return;
        }

        var hMenu = CreatePopupMenu();
        if (hMenu == IntPtr.Zero)
        {
            return;
        }

        try
        {
            foreach (var entry in entries)
            {
                if (entry.IsSeparator)
                {
                    _ = AppendMenuW(hMenu, MF_SEPARATOR, UIntPtr.Zero, null);
                    continue;
                }

                var flags = MF_STRING;

                if (entry.IsChecked)
                {
                    flags |= MF_CHECKED;
                }

                if (!entry.IsEnabled)
                {
                    flags |= MF_GRAYED;
                }

                _ = AppendMenuW(
                    hMenu,
                    flags,
                    new UIntPtr((uint)entry.CommandId),
                    entry.Text);
            }

            var (x, y) = GetMenuAnchor();

            _ = SetForegroundWindow(_hWnd);

            var command = TrackPopupMenuEx(
                hMenu,
                TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY | TPM_RIGHTALIGN | TPM_BOTTOMALIGN,
                x,
                y,
                _hWnd,
                IntPtr.Zero);

            _ = PostMessageW(_hWnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);

            if (command != 0)
            {
                CommandInvoked?.Invoke(command);
            }
        }
        finally
        {
            _ = DestroyMenu(hMenu);
        }
    }

    private (int X, int Y) GetMenuAnchor()
    {
        var identifier = new NOTIFYICONIDENTIFIER
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONIDENTIFIER>(),
            hWnd = _hWnd,
            uID = NID_ID,
        };

        if (Shell_NotifyIconGetRect(ref identifier, out var rect) == 0 &&
            rect.Right > rect.Left &&
            rect.Bottom > rect.Top)
        {
            return (rect.Right, rect.Top);
        }

        return GetCursorPos(out var point)
            ? (point.X, point.Y)
            : (0, 0);
    }

    private static string TruncateTooltip(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return text.Length <= 127 ? text : text[..127];
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WndProcDelegate(
        IntPtr hWnd,
        uint msg,
        IntPtr wParam,
        IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string? lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;

        public uint dwState;
        public uint dwStateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;

        public uint uTimeoutOrVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;

        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NOTIFYICONIDENTIFIER
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public Guid guidItem;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW", SetLastError = true)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("shell32.dll")]
    private static extern int Shell_NotifyIconGetRect(
        ref NOTIFYICONIDENTIFIER identifier,
        out RECT iconLocation);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "ExtractIconExW")]
    private static extern uint ExtractIconExW(
        string lpszFile,
        int nIconIndex,
        IntPtr[]? phiconLarge,
        IntPtr[]? phiconSmall,
        uint nIcons);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClassExW", SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "UnregisterClassW", SetLastError = true)]
    private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW", SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterWindowMessageW")]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", EntryPoint = "CreatePopupMenu")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "AppendMenuW", SetLastError = true)]
    private static extern bool AppendMenuW(
        IntPtr hMenu,
        uint uFlags,
        UIntPtr uIDNewItem,
        string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "TrackPopupMenuEx")]
    private static extern int TrackPopupMenuEx(
        IntPtr hMenu,
        uint uFlags,
        int x,
        int y,
        IntPtr hWnd,
        IntPtr lptpm);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetModuleHandleW")]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}

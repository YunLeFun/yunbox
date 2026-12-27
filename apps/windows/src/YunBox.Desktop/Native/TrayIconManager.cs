using System.Runtime.InteropServices;

namespace YunBox.Desktop.Native;

/// <summary>
/// Pure Win32 system tray icon (<c>Shell_NotifyIconW</c>) with a hidden message window,
/// <c>TaskbarCreated</c> recovery, dynamic frozen indicator badge, and native context menu.
/// </summary>
public sealed class TrayIconManager : IDisposable
{
    private const uint WM_USER = 0x0400;
    private const uint WM_TRAY = WM_USER + 0x42;
    private const uint WM_COMMAND = 0x0111;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_CONTEXTMENU = 0x007B;
    private const uint NIM_ADD = 0x00;
    private const uint NIM_MODIFY = 0x01;
    private const uint NIM_DELETE = 0x02;
    private const uint NIF_MESSAGE = 0x01;
    private const uint NIF_ICON = 0x02;
    private const uint NIF_TIP = 0x04;
    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x0010;
    private const uint LR_DEFAULTSIZE = 0x0040;
    private const uint MF_STRING = 0x0000;
    private const uint MF_SEPARATOR = 0x0800;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_NONOTIFY = 0x0080;

    private const uint CmdOpenMain = 1;
    private const uint CmdToggleFlyout = 2;
    private const uint CmdRefresh = 3;
    private const uint CmdEditFreeze = 4;
    private const uint CmdSettings = 5;
    private const uint CmdExit = 6;

    private readonly WndProcDelegate _wndProc;
    private readonly uint _taskbarCreatedMsg;
    private IntPtr _hwnd;
    private IntPtr _normalIcon;
    private IntPtr _frozenIcon;
    private bool _added;
    private bool _frozen;
    private string _tooltip = "云匣 YunBox";
    private bool _disposed;

    public event Action? LeftClicked;
    public event Action<int, int>? RightClicked;
    public event Action? OpenMainRequested;
    public event Action? RefreshRequested;
    public event Action? EditFreezeRequested;
    public event Action? SettingsRequested;
    public event Action? ExitRequested;

    public TrayIconManager()
    {
        _wndProc = WindowProc;
        _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");

        var className = $"YunBoxTrayMsgWnd_{Guid.NewGuid():N}";
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandleW(null),
            lpszClassName = className,
        };
        RegisterClassExW(ref wc);
        _hwnd = CreateWindowExW(0, className, "YunBoxTray", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);

        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "YunBox.ico");
        if (File.Exists(icoPath))
            _normalIcon = LoadImageW(IntPtr.Zero, icoPath, IMAGE_ICON, 32, 32, LR_LOADFROMFILE);
        if (_normalIcon == IntPtr.Zero)
            _normalIcon = LoadIconW(IntPtr.Zero, new IntPtr(32512));

        _frozenIcon = CreateFrozenBadgeIcon(_normalIcon);
    }

    public void Show()
    {
        if (_disposed || _hwnd == IntPtr.Zero || _added) return;
        var nid = BuildData();
        _added = Shell_NotifyIconW(NIM_ADD, ref nid);
    }

    public void Hide()
    {
        if (!_added || _hwnd == IntPtr.Zero) return;
        var nid = new NOTIFYICONDATAW { cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(), hWnd = _hwnd, uID = 1 };
        Shell_NotifyIconW(NIM_DELETE, ref nid);
        _added = false;
    }

    public void UpdateState(bool frozen, string tooltip)
    {
        _frozen = frozen;
        _tooltip = tooltip.Length > 120 ? tooltip[..120] : tooltip;
        if (_added)
        {
            var nid = BuildData();
            Shell_NotifyIconW(NIM_MODIFY, ref nid);
        }
    }

    public (int X, int Y) GetCursorPos()
    {
        GetCursorPos(out var pt);
        return (pt.X, pt.Y);
    }

    private NOTIFYICONDATAW BuildData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
        uCallbackMessage = WM_TRAY,
        hIcon = _frozen && _frozenIcon != IntPtr.Zero ? _frozenIcon : _normalIcon,
        szTip = _tooltip,
    };

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == _taskbarCreatedMsg && _added)
        {
            var nid = BuildData();
            Shell_NotifyIconW(NIM_ADD, ref nid);
            return IntPtr.Zero;
        }

        if (msg == WM_TRAY)
        {
            var eventId = (uint)(lParam.ToInt64() & 0xFFFF);
            if (eventId == WM_LBUTTONUP)
            {
                LeftClicked?.Invoke();
                return IntPtr.Zero;
            }
            if (eventId is WM_RBUTTONUP or WM_CONTEXTMENU)
            {
                if (RightClicked is { } handler)
                {
                    GetCursorPos(out var pt);
                    handler.Invoke(pt.X, pt.Y);
                }
                else
                {
                    ShowContextMenu();
                }
                return IntPtr.Zero;
            }
        }
        else if (msg == WM_COMMAND)
        {
            HandleCommand((uint)(wParam.ToInt64() & 0xFFFF));
            return IntPtr.Zero;
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            AppendMenuW(menu, MF_STRING, CmdOpenMain, Core.Strings.Get("打开云匣", "Open YunBox"));
            AppendMenuW(menu, MF_STRING, CmdToggleFlyout, Core.Strings.Get("推送时段状态…", "Freeze status…"));
            AppendMenuW(menu, MF_STRING, CmdEditFreeze, Core.Strings.Get("编辑禁推时段…", "Edit freeze windows…"));
            AppendMenuW(menu, MF_STRING, CmdRefresh, Core.Strings.Get("刷新状态", "Refresh status"));
            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, MF_STRING, CmdSettings, Core.Strings.Get("设置…", "Settings…"));
            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, MF_STRING, CmdExit, Core.Strings.Get("退出云匣", "Exit YunBox"));

            GetCursorPos(out var pt);
            SetForegroundWindow(_hwnd);
            var selected = TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY, pt.X, pt.Y, _hwnd, IntPtr.Zero);
            if (selected != 0) HandleCommand(selected);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private void HandleCommand(uint cmd)
    {
        switch (cmd)
        {
            case CmdOpenMain: OpenMainRequested?.Invoke(); break;
            case CmdToggleFlyout: LeftClicked?.Invoke(); break;
            case CmdRefresh: RefreshRequested?.Invoke(); break;
            case CmdEditFreeze: EditFreezeRequested?.Invoke(); break;
            case CmdSettings: SettingsRequested?.Invoke(); break;
            case CmdExit: ExitRequested?.Invoke(); break;
        }
    }

    private static IntPtr CreateFrozenBadgeIcon(IntPtr baseIcon)
    {
        try
        {
            if (baseIcon == IntPtr.Zero) return IntPtr.Zero;
            var info = new ICONINFO();
            if (!GetIconInfo(baseIcon, ref info)) return IntPtr.Zero;

            var size = 32;
            var screenDc = GetDC(IntPtr.Zero);
            var memDc = CreateCompatibleDC(screenDc);
            var oldBmp = SelectObject(memDc, info.hbmColor);
            var brush = CreateSolidBrush(0x004D48E5); // #E5484D in BGR
            var pen = CreatePen(0, 2, 0x00FFFFFF);
            var oldBrush = SelectObject(memDc, brush);
            var oldPen = SelectObject(memDc, pen);
            Ellipse(memDc, size - 13, 0, size, 13);
            SelectObject(memDc, oldPen);
            SelectObject(memDc, oldBrush);
            DeleteObject(pen);
            DeleteObject(brush);
            SelectObject(memDc, oldBmp);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);

            // Also punch the badge into the mask bitmap so it stays opaque.
            if (info.hbmMask != IntPtr.Zero)
            {
                var sdc = GetDC(IntPtr.Zero);
                var mdc = CreateCompatibleDC(sdc);
                var ob = SelectObject(mdc, info.hbmMask);
                var black = CreateSolidBrush(0x00000000);
                var ob2 = SelectObject(mdc, black);
                Ellipse(mdc, size - 13, 0, size, 13);
                SelectObject(mdc, ob2);
                DeleteObject(black);
                SelectObject(mdc, ob);
                DeleteDC(mdc);
                ReleaseDC(IntPtr.Zero, sdc);
            }

            var created = CreateIconIndirect(ref info);
            if (info.hbmColor != IntPtr.Zero) DeleteObject(info.hbmColor);
            if (info.hbmMask != IntPtr.Zero) DeleteObject(info.hbmMask);
            return created;
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Hide();
        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
        if (_frozenIcon != IntPtr.Zero) { DestroyIcon(_frozenIcon); _frozenIcon = IntPtr.Zero; }
        if (_normalIcon != IntPtr.Zero) { DestroyIcon(_normalIcon); _normalIcon = IntPtr.Zero; }
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName, lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public uint xHotspot, yHotspot;
        public IntPtr hbmMask, hbmColor;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string lpString);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);
    [DllImport("user32.dll")] private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, uint uIDNewItem, string? lpNewItem);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr hMenu);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr hIcon, ref ICONINFO piconinfo);
    [DllImport("user32.dll")] private static extern IntPtr CreateIconIndirect(ref ICONINFO piconinfo);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr ho);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] private static extern IntPtr CreatePen(int iStyle, int cWidth, uint color);
    [DllImport("gdi32.dll")] private static extern bool Ellipse(IntPtr hdc, int left, int top, int right, int bottom);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}

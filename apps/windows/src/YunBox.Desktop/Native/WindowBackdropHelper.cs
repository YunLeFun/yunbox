using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using WinRT.Interop;

namespace YunBox.Desktop.Native;

public static class WindowBackdropHelper
{
    public static AppWindow? GetAppWindow(Window window)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == IntPtr.Zero) return null;
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        return AppWindow.GetFromWindowId(windowId);
    }

    public static IntPtr GetHwnd(Window window) => WindowNative.GetWindowHandle(window);

    public static void ApplyMicaOrAcrylic(Window window, bool preferAcrylic = false)
    {
        if (preferAcrylic && DesktopAcrylicController.IsSupported())
        {
            window.SystemBackdrop = new DesktopAcrylicBackdrop();
            return;
        }

        if (MicaController.IsSupported())
        {
            window.SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
        }
        else if (DesktopAcrylicController.IsSupported())
        {
            window.SystemBackdrop = new DesktopAcrylicBackdrop();
        }
    }

    public static void SetAppIcon(Window window)
    {
        var appWindow = GetAppWindow(window);
        if (appWindow is null) return;
        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "YunBox.ico");
        if (File.Exists(icoPath))
            appWindow.SetIcon(icoPath);
    }

    public static void ConfigureTitleBar(Window window, UIElement? dragRegion = null, bool dark = false)
    {
        var appWindow = GetAppWindow(window);
        if (appWindow is null) return;
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            var titleBar = appWindow.TitleBar;
            titleBar.ExtendsContentIntoTitleBar = true;
            UpdateTitleBarColors(window, dark);
            if (dragRegion is not null)
                window.SetTitleBar(dragRegion);
        }
    }

    public static void UpdateTitleBarColors(Window window, bool dark)
    {
        var appWindow = GetAppWindow(window);
        if (appWindow is null || !AppWindowTitleBar.IsCustomizationSupported()) return;
        var titleBar = appWindow.TitleBar;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = dark ? Colors.White : Windows.UI.Color.FromArgb(255, 24, 24, 27);
        titleBar.ButtonHoverBackgroundColor = dark
            ? Windows.UI.Color.FromArgb(28, 255, 255, 255)
            : Windows.UI.Color.FromArgb(18, 0, 0, 0);
        titleBar.ButtonHoverForegroundColor = titleBar.ButtonForegroundColor;
        titleBar.ButtonPressedBackgroundColor = dark
            ? Windows.UI.Color.FromArgb(44, 255, 255, 255)
            : Windows.UI.Color.FromArgb(30, 0, 0, 0);
        titleBar.ButtonInactiveForegroundColor = dark
            ? Windows.UI.Color.FromArgb(160, 255, 255, 255)
            : Windows.UI.Color.FromArgb(140, 24, 24, 27);
    }

    public static void ResizeAndCenter(Window window, int logicalWidth, int logicalHeight)
    {
        var hwnd = GetHwnd(window);
        var appWindow = GetAppWindow(window);
        if (hwnd == IntPtr.Zero || appWindow is null) return;

        var scale = GetDpiScale(hwnd);
        var width = (int)Math.Round(logicalWidth * scale);
        var height = (int)Math.Round(logicalHeight * scale);
        appWindow.Resize(new SizeInt32(width, height));

        var display = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
        if (display is not null)
        {
            var work = display.WorkArea;
            var x = work.X + Math.Max(0, (work.Width - width) / 2);
            var y = work.Y + Math.Max(0, (work.Height - height) / 2);
            appWindow.Move(new PointInt32(x, y));
        }
    }

    public static void BringToForeground(Window window)
    {
        var hwnd = GetHwnd(window);
        if (hwnd == IntPtr.Zero) return;
        ShowWindow(hwnd, SW_RESTORE);
        SetForegroundWindow(hwnd);
    }

    public static void SetTopMost(Window window, bool topMost)
    {
        var appWindow = GetAppWindow(window);
        if (appWindow?.Presenter is OverlappedPresenter presenter)
            presenter.IsAlwaysOnTop = topMost;
    }

    public static double GetDpiScale(IntPtr hwnd)
    {
        try
        {
            var dpi = GetDpiForWindow(hwnd);
            return dpi > 0 ? dpi / 96.0 : 1.0;
        }
        catch
        {
            return 1.0;
        }
    }

    public static bool IsSystemDarkTheme()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            return val is int i && i == 0;
        }
        catch
        {
            return false;
        }
    }

    public static ElementTheme ResolveElementTheme(string themeSetting) => themeSetting switch
    {
        "light" => ElementTheme.Light,
        "dark" => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    public static bool IsEffectiveDark(string themeSetting) => themeSetting switch
    {
        "light" => false,
        "dark" => true,
        _ => IsSystemDarkTheme(),
    };

    public static void InstallMinSize(Window window, int minLogicalWidth, int minLogicalHeight)
    {
        var hwnd = GetHwnd(window);
        if (hwnd == IntPtr.Zero) return;
        var proc = new SubclassProc((h, msg, wParam, lParam, id, data) =>
        {
            if (msg == WM_GETMINMAXINFO && lParam != IntPtr.Zero)
            {
                var scale = GetDpiScale(h);
                var info = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                info.ptMinTrackSize.x = (int)Math.Round(minLogicalWidth * scale);
                info.ptMinTrackSize.y = (int)Math.Round(minLogicalHeight * scale);
                Marshal.StructureToPtr(info, lParam, false);
            }
            return DefSubclassProc(h, msg, wParam, lParam);
        });
        SubclassDelegates[hwnd] = proc;
        SetWindowSubclass(hwnd, proc, 1, IntPtr.Zero);
        window.Closed += (_, _) =>
        {
            RemoveWindowSubclass(hwnd, proc, 1);
            SubclassDelegates.Remove(hwnd);
        };
    }

    private static readonly Dictionary<IntPtr, SubclassProc> SubclassDelegates = [];

    private const uint WM_GETMINMAXINFO = 0x0024;
    private const int SW_RESTORE = 9;

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, IntPtr dwRefData);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass, IntPtr dwRefData);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);
}

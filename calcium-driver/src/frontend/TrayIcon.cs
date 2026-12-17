using System.Runtime.InteropServices;
using Win32.SimpleGui;
using static Win32.SimpleGui.NativeBindings;

public sealed unsafe partial class Frontend
{
    const uint IconId = 1, TrayMessage = 0x8001, CalibrationDone = 0x8002;
    const uint WM_ACTIVATE = 6, WM_TIMER = 0x113, WM_CONTEXTMENU = 0x7B, WM_LBUTTONUP = 0x202;
    const uint NIN_SELECT = 0x400, NIN_KEYSELECT = 0x401;
    const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETFOCUS = 3, NIM_SETVERSION = 4;
    const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_SHOWTIP = 0x80;
    const uint MF_CHECKED = 8, MF_SEPARATOR = 0x800, MF_GRAYED = 1;
    const uint TPM_RIGHTBUTTON = 2, TPM_RIGHTALIGN = 8, TPM_NONOTIFY = 0x80, TPM_RETURNCMD = 0x100;
    const nint RetryIcon = 1, RefreshStatus = 2, SaveSpeed = 3;
    static readonly uint TaskbarCreated = RegisterWindowMessageW("TaskbarCreated");

    bool _registered, _submenuOpen;
    nint Hwnd => _window.Hwnd;
    NotifyIconData IconData() => new() { Size = (uint)sizeof(NotifyIconData), Window = Hwnd, Id = IconId };

    void RegisterIcon()
    {
        var data = IconData();
        data.Flags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP;
        data.Callback = TrayMessage;
        data.Icon = _window.Icon.SmallHandle;
        "Calcium".AsSpan().CopyTo(new Span<char>(data.Tooltip, 128));
        if (_registered && Shell_NotifyIconW(NIM_MODIFY, &data)) return;

        _registered = false;
        if (Shell_NotifyIconW(NIM_ADD, &data))
        {
            data.Version = 4;
            if (Shell_NotifyIconW(NIM_SETVERSION, &data))
            {
                _registered = true;
                KillTimer(Hwnd, RetryIcon);
                return;
            }
            Shell_NotifyIconW(NIM_DELETE, &data);
        }
        // Explorer may still be starting. Only retry while registration is missing.
        SetTimer(Hwnd, RetryIcon, 2000, 0);
    }

    void ShowPopup(bool keyboard)
    {
        if (_submenuOpen || _confirming) return;
        var id = new NotifyIconIdentifier { Size = (uint)sizeof(NotifyIconIdentifier), Window = Hwnd, Id = IconId };
        if (Shell_NotifyIconGetRect(&id, out var rect) < 0)
        {
            if (!GetCursorPos(out var cursor)) return;
            rect = new RECT { Left = cursor.X, Right = cursor.X, Top = cursor.Y, Bottom = cursor.Y };
        }
        var work = WorkArea(rect);
        int width = Application.ScaleDip(Width), height = Application.ScaleDip(Height);
        int gap = Application.ScaleDip(7);
        int x = Math.Clamp(rect.Right - width, work.Left, Math.Max(work.Left, work.Right - width));
        int y = rect.Top - height - gap;
        if (y < work.Top) y = rect.Bottom + gap;
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - height));

        UpdateStatus();
        Highlight(keyboard ? 0 : -1);
        // SetWindowPos avoids the host's STARTUPINFO overriding the first ShowWindow.
        SetWindowPos(Hwnd, -1, x, y, width, height, 0x40 /* SWP_SHOWWINDOW */);
        SetForegroundWindow(Hwnd);
        SetFocus(Hwnd);
        SetTimer(Hwnd, RefreshStatus, 250, 0);
    }

    void HidePopup()
    {
        KillTimer(Hwnd, RefreshStatus);
        FlushSpeed();
        ShowWindow(Hwnd, 0);
    }

    static RECT WorkArea(RECT anchor)
    {
        var monitor = new MonitorInfo { Size = (uint)sizeof(MonitorInfo) };
        if (!GetMonitorInfoW(MonitorFromRect(in anchor, 2), ref monitor))
            throw new InvalidOperationException("Could not locate notification area.");
        return monitor.Work;
    }

    void ChooseTracker()
    {
        if (_submenuOpen) return;
        var state = State.Current;
        var serials = state.Devices.Values.Where(d => d.IsTracker).Select(d => d.SerialNumber)
            .Distinct().Order(StringComparer.Ordinal).ToArray();
        var menu = CreatePopupMenu();
        if (menu == 0) return;
        _submenuOpen = true;
        try
        {
            var selected = state.Target?.Serial;
            for (int i = 0; i < serials.Length; i++)
            {
                string text = serials[i].Replace("&", "&&") + " (Tracker)";
                AppendMenuW(menu, selected == serials[i] ? MF_CHECKED : 0, (nuint)(i + 1), text);
            }
            if (serials.Length == 0) AppendMenuW(menu, MF_GRAYED, 0, "No trackers connected");
            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, selected == null ? MF_CHECKED : 0, (nuint)serials.Length + 1, "Disable Space Correction");

            GetWindowRect(Hwnd, out var popup);
            GetWindowRect(_tracker.Hwnd, out var row);
            bool left = WorkArea(popup).Right - popup.Right < Application.ScaleDip(260);
            uint flags = TPM_RIGHTBUTTON | TPM_NONOTIFY | TPM_RETURNCMD | (left ? TPM_RIGHTALIGN : 0);
            uint command = TrackPopupMenu(menu, flags, left ? popup.Left : popup.Right, row.Top, 0, Hwnd, 0);
            if (!_registered || command == 0) return;
            state.Select(command > serials.Length ? null : serials[command - 1]);
            UpdateStatus();
        }
        finally
        {
            _submenuOpen = false;
            DestroyMenu(menu);
            if (_registered) PostMessageW(Hwnd, 0, 0, 0);
        }
    }

    bool HandleWindowMessage(uint message, nint wParam, nint lParam)
    {
        try
        {
            if (message == TrayMessage && _registered && ((nuint)lParam >> 16 & 0xFFFF) == IconId)
            {
                uint action = (uint)lParam & 0xFFFF;
                if (action is WM_LBUTTONUP or NIN_SELECT or NIN_KEYSELECT or WM_CONTEXTMENU)
                    ShowPopup(action == NIN_KEYSELECT);
                return true;
            }
            if (message == TaskbarCreated && message != 0) RegisterIcon();
            switch (message)
            {
                case WM_TIMER when wParam == RetryIcon: RegisterIcon(); break;
                case WM_TIMER when wParam == RefreshStatus: UpdateStatus(); break;
                case WM_TIMER when wParam == SaveSpeed: FlushSpeed(); break;
                case CalibrationDone:
                    Application.PlaySound(MessageBoxIcon.Information);
                    UpdateStatus();
                    break;
                case WM_ACTIVATE when (wParam & 0xffff) == 0 && !_confirming:
                    HidePopup();
                    break;
                case WM_CLOSE:
                    if (_submenuOpen) EndMenu();
                    break;
                case WM_DESTROY:
                    FlushSpeed();
                    if (_registered)
                    {
                        var data = IconData();
                        Shell_NotifyIconW(NIM_DELETE, &data);
                        _registered = false;
                    }
                    break;
            }
        }
        catch (Exception ex) { Utilities.Log($"Tray error: {ex.Message}"); }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo
    {
        public uint Size;
        public RECT Bounds, Work;
        public uint Flags;
    }

    [LibraryImport("user32.dll")] private static partial nint MonitorFromRect(in RECT rect, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [LibraryImport("user32.dll")] private static partial nint SetFocus(nint hwnd);
    [LibraryImport("user32.dll")] private static partial short GetKeyState(int key);
    [LibraryImport("user32.dll")] private static partial nint SetThreadDpiAwarenessContext(nint context);

    [StructLayout(LayoutKind.Sequential)]
    struct NotifyIconData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Callback;
        public nint Icon;
        public fixed char Tooltip[128];
        public uint State, StateMask;
        public fixed char Info[256];
        public uint Version;
        public fixed char InfoTitle[64];
        public uint InfoFlags;
        public Guid ItemGuid;
        public nint BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NotifyIconIdentifier
    {
        public uint Size;
        public nint Window;
        public uint Id;
        public Guid ItemGuid;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Point
    {
        public int X, Y;
    }

    [LibraryImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Shell_NotifyIconW(uint message, NotifyIconData* data);

    [LibraryImport("shell32.dll")]
    private static partial int Shell_NotifyIconGetRect(NotifyIconIdentifier* id, out RECT rect);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessageW(string message);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);

    [LibraryImport("user32.dll")]
    private static partial nint CreatePopupMenu();

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AppendMenuW(nint menu, uint flags, nuint id, string text);

    [LibraryImport("user32.dll")]
    private static partial uint TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint window, nint rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyMenu(nint menu);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EndMenu();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out Point point);
}

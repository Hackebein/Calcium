using System.Drawing;
using Windows.Win32.Foundation;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;
using static Windows.Win32.PInvoke;
using static Windows.Win32.UI.Shell.NOTIFY_ICON_DATA_FLAGS;
using static Windows.Win32.UI.Shell.NOTIFY_ICON_MESSAGE;
using static Windows.Win32.UI.WindowsAndMessaging.MENU_ITEM_FLAGS;
using static Windows.Win32.UI.WindowsAndMessaging.MESSAGEBOX_STYLE;
using static Windows.Win32.UI.WindowsAndMessaging.TRACK_POPUP_MENU_FLAGS;

public sealed unsafe class Frontend : IDisposable
{
    const string ProductName = "CalciumTray";
    const string QuitTitle = "Quit " + ProductName;
    const uint TrayMessage = WM_APP + 1, CalibrationDone = WM_APP + 2;
    const uint KeyboardSelect = NIN_SELECT | NINF_KEY;
    const int RetryIcon = 1, RefreshStatus = 2;
    // Speed commands use their percentage directly. Zero means the menu was dismissed.
    const int Calibrate = 201, Quit = 202, Disable = 203, FirstTracker = 204;
    static readonly int[] Presets = [1, 25, 50, 75, 100, 125, 150, 175, 200];
    static readonly uint TaskbarCreated = RegisterWindowMessage("TaskbarCreated");

    readonly Thread _thread;
    readonly ManualResetEventSlim _ready = new(false);
    NOTIFYICONDATAW _icon;
    HWND Window => _icon.hWnd;
    HMENU _menu, _trackers;
    string[] _serials;
    string _status;

    public Frontend()
    {
        _thread = new Thread(Run) { Name = ProductName, IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    void Run()
    {
        SUBCLASSPROC callback = WindowProc;
        try
        {
            // A hidden top-level window receives Explorer's TaskbarCreated broadcast.
            SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT.DPI_AWARENESS_CONTEXT_SYSTEM_AWARE);
            _icon = new()
            {
                cbSize = (uint)sizeof(NOTIFYICONDATAW),
                hWnd = CreateWindowEx(WINDOW_EX_STYLE.WS_EX_TOOLWINDOW, "STATIC", ProductName, WINDOW_STYLE.WS_POPUP, 0, 0, 0, 0),
                uID = 1,
                uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP,
                uCallbackMessage = TrayMessage,
                // The SDK embeds ApplicationIcon as resource 32512 (IDI_APPLICATION).
                hIcon = LoadIcon(GetModuleHandle("driver_01calcium.dll"), IDI_APPLICATION),
                szTip = ProductName,
                Anonymous = { uVersion = NOTIFYICON_VERSION_4 }
            };
            if (Window.IsNull || !SetWindowSubclass(Window, callback, 1, 0))
                throw new InvalidOperationException("Could not create the tray message window.");

            State.Current.OnCalibrationComplete += NotifyCompletion;
            RegisterIcon();
            _ready.Set();
            while (IsWindow(Window) && GetMessage(out var msg, default, 0, 0) > 0) DispatchMessage(msg);
        }
        catch (Exception ex) { Utilities.Log($"Tray error: {ex}"); }
        finally
        {
            State.Current.OnCalibrationComplete -= NotifyCompletion;
            Shell_NotifyIcon(NIM_DELETE, _icon);
            if (IsWindow(Window))
            {
                RemoveWindowSubclass(Window, callback, 1);
                DestroyWindow(Window);
            }
            State.Current.Stop();
            _ready.Set();
        }
    }

    void RegisterIcon()
    {
        if (Shell_NotifyIcon(NIM_MODIFY, _icon) ||
            (Shell_NotifyIcon(NIM_ADD, _icon) && Shell_NotifyIcon(NIM_SETVERSION, _icon)))
            KillTimer(Window, RetryIcon);
        else
        {
            Shell_NotifyIcon(NIM_DELETE, _icon);
            SetTimer(Window, RetryIcon, 2000);
        }
    }

    void NotifyCompletion() => PostMessage(Window, CalibrationDone, 0, 0);

    LRESULT WindowProc(HWND hwnd, uint message, WPARAM wParam, LPARAM lParam, nuint id, nuint data)
    {
        try
        {
            if (message == TaskbarCreated && message != 0) RegisterIcon();
            switch (message)
            {
                case TrayMessage when _menu.IsNull && (uint)lParam.Value >> 16 == _icon.uID:
                    uint action = (ushort)lParam.Value;
                    if (action is WM_LBUTTONUP or WM_CONTEXTMENU or NIN_SELECT or KeyboardSelect)
                        ShowMenu();
                    break;
                case WM_INITMENUPOPUP when wParam.Value == (nuint)_trackers.Value:
                    UpdateTrackers();
                    break;
                case WM_TIMER when wParam.Value == RetryIcon: RegisterIcon(); break;
                case WM_TIMER when wParam.Value == RefreshStatus: UpdateStatus(); break;
                case CalibrationDone:
                    MessageBeep(MB_ICONINFORMATION);
                    UpdateStatus();
                    break;
                case WM_CLOSE:
                    if (!_menu.IsNull) EndMenu();
                    break;
            }
        }
        catch (Exception ex) { Utilities.Log($"Tray error: {ex.Message}"); }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    void UpdateStatus()
    {
        if (_menu.IsNull) return;
        var state = State.Current;
        var target = state.Target;
        bool available = target != null && state.Available(target.Serial);
        string status = target switch
        {
            null => "Correction disabled",
            _ when !available => "Waiting for tracker",
            { Calibration: { } samples } => $"Calibrating {samples.CollectedSampleCount * 100 / Calibration.MaxSamples}% — Slowly turn and tilt your head",
            { Mount: null } => "Calibration needed",
            _ => "Calibrated"
        };
        if (status == _status) return;
        _status = status;
        ModifyMenu(_menu, 0, MF_BYPOSITION | MF_GRAYED, 0, status);
        EnableMenuItem(_menu, Calibrate, available && target.Calibration == null ? MF_ENABLED : MF_GRAYED);
    }

    void UpdateTrackers()
    {
        // Take a fresh snapshot when the submenu opens, then keep the IDs stable until selection.
        var state = State.Current;
        var selected = state.Target?.Serial;
        _serials = state.Devices.Values.Where(d => d.IsTracker).Select(d => d.SerialNumber)
            .Distinct().Order(StringComparer.Ordinal).ToArray();
        while (DeleteMenu(_trackers, 0, MF_BYPOSITION)) { }
        for (int i = 0; i < _serials.Length; i++)
            AppendMenu(_trackers, _serials[i] == selected ? MF_CHECKED : 0, (nuint)(FirstTracker + i),
                _serials[i].Replace("&", "&&") + " (Tracker)");
        if (_serials.Length == 0) AppendMenu(_trackers, MF_GRAYED, 0, "No trackers connected");
        AppendMenu(_trackers, MF_SEPARATOR, 0);
        AppendMenu(_trackers, selected == null ? MF_CHECKED : 0, Disable, "Disable Space Correction");
    }

    void ShowMenu()
    {
        var state = State.Current;
        var id = new NOTIFYICONIDENTIFIER { cbSize = (uint)sizeof(NOTIFYICONIDENTIFIER), hWnd = Window, uID = _icon.uID };
        Point anchor;
        if (Shell_NotifyIconGetRect(id, out var rect).Succeeded) anchor = new(rect.right - 1, rect.top);
        else if (!GetCursorPos(out anchor)) return;

        _menu = CreatePopupMenu();
        if (_menu.IsNull) return;
        try
        {
            AppendMenu(_menu, MF_GRAYED, 0, "");
            AppendMenu(_menu, MF_SEPARATOR, 0);
            _trackers = Submenu("Tracker");
            AppendMenu(_menu, 0, Calibrate, "Calibrate");
            var speeds = Submenu($"Correction Speed\t{state.Speed}%");
            foreach (int speed in Presets.Append(state.Speed).Distinct().Order())
                AppendMenu(speeds, speed == state.Speed ? MF_CHECKED : 0, (nuint)speed, $"{speed}%");
            AppendMenu(_menu, MF_SEPARATOR, 0);
            AppendMenu(_menu, 0, Quit, "Quit");

            SetForegroundWindow(Window);
            SetTimer(Window, RefreshStatus, 250);
            int command;
            do
            {
                UpdateStatus();
                command = TrackPopupMenu(_menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_RIGHTALIGN | TPM_BOTTOMALIGN | TPM_WORKAREA,
                    anchor.X, anchor.Y, Window);
                if (command == Calibrate) state.StartCalibration();
            } while (command == Calibrate && IsWindow(Window));

            if (command >= FirstTracker) state.Select(_serials[command - FirstTracker]);
            else if (command == Disable) state.Select(null);
            else if (command is >= 1 and <= 200)
            {
                state.Speed = command;
                state.WriteToDisk();
            }
            else if (command == Quit && MessageBox(Window,
                QuitTitle + "? Tracking correction will stop until you restart SteamVR.",
                QuitTitle, MB_OKCANCEL | MB_ICONQUESTION) == MESSAGEBOX_RESULT.IDOK)
                PostMessage(Window, WM_CLOSE, 0, 0);
        }
        finally
        {
            KillTimer(Window, RefreshStatus);
            DestroyMenu(_menu); // Also destroys the two submenus.
            _menu = _trackers = default;
            _status = null;
            PostMessage(Window, WM_NULL, 0, 0);
            Shell_NotifyIcon(NIM_SETFOCUS, _icon);
        }
    }

    HMENU Submenu(string label)
    {
        var menu = CreatePopupMenu();
        if (!menu.IsNull && AppendMenu(_menu, MF_POPUP, (nuint)menu.Value, label)) return menu;
        if (!menu.IsNull) DestroyMenu(menu);
        throw new InvalidOperationException($"Could not create the {label} submenu.");
    }

    public void Dispose()
    {
        _ready.Wait();
        if (_thread.IsAlive && !Window.IsNull) PostMessage(Window, WM_CLOSE, 0, 0);
        _thread.Join();
    }
}

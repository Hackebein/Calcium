using System.Drawing;
using Win32.SimpleGui;
using static Win32.SimpleGui.NativeBindings;

public sealed partial class Frontend : IDisposable
{
    const int Width = 272, Height = 248;
    static readonly Color Surface = Color.FromArgb(249, 249, 250);
    static readonly Color Ink = Color.FromArgb(30, 34, 41);
    static readonly Color Muted = Color.FromArgb(94, 99, 108);
    static readonly Color Accent = Color.FromArgb(0, 100, 177);
    static readonly Color Hover = Color.FromArgb(226, 236, 247);

    readonly Thread _thread;
    readonly ManualResetEventSlim _ready = new(false, 0);
    volatile Window _window;
    volatile bool _stopping;
    bool _confirming, _speedChanged;
    Label _dot, _status, _hint, _tracker, _arrow, _calibrate, _speedText, _quit;
    Slider _speed;
    int _highlight = -1;
    (string Title, string Hint, Color Color, bool Ready) _lastStatus;

    public Frontend()
    {
        _thread = new Thread(Run) { Name = "Calcium tray", IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    void Run()
    {
        try
        {
            // Do not change DPI awareness for the SteamVR process.
            SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_SYSTEM_AWARE);
            Application.Scale = GetDpiForSystem() / 96f;
            Application.EnableVisualStylesForCurrentThread();
            using var icon = new Win32.SimpleGui.Icon(Icon.Data);
            using var font = new Font("Segoe UI", 10);
            using var heading = new Font("Segoe UI Semibold", 11);
            using var small = new Font("Segoe UI", 9);
            _window = new Window("Calcium", Width, Height, font, icon, initiallyVisible: false) { Background = Surface };
            SetWindowLongPtrW(Hwnd, GWL_STYLE, unchecked((int)0x82000000)); // WS_POPUP | WS_CLIPCHILDREN
            SetWindowLongPtrW(Hwnd, -20, (nint)WS_EX_COMPOSITED | 0x80); // WS_EX_TOOLWINDOW
            SetWindowPos(Hwnd, 0, 0, 0, Application.ScaleDip(Width), Application.ScaleDip(Height),
                SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOMOVE | SWP_FRAMECHANGED);
            int roundCorners = 2;
            DwmSetWindowAttribute(Hwnd, 33, ref roundCorners, sizeof(int));
            BuildMenu(heading, small);
            _window.OnNativeMessage = HandleWindowMessage;
            _window.OnCloseRequest = () =>
            {
                if (_stopping) return true;
                HidePopup();
                return false;
            };
            State.Current.OnCalibrationComplete += NotifyCompletion;
            RegisterIcon();
            _ready.Set();
            Utilities.Log("Calcium tray ready.");

            while (GetMessageW(out var msg, 0, 0, 0) > 0)
            {
                if (msg.Message == 0x100 && HandleKey((int)msg.WParam)) continue; // WM_KEYDOWN
                if (msg.Message == 0x200) // WM_MOUSEMOVE
                    Highlight(msg.Hwnd == _tracker.Hwnd || msg.Hwnd == _arrow.Hwnd ? 0
                        : msg.Hwnd == _calibrate.Hwnd && !_calibrate.Disabled ? 1
                        : msg.Hwnd == _speed.Hwnd ? 2 : msg.Hwnd == _quit.Hwnd ? 3 : -1);
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
                if (!Window.AnyElements) break;
            }
        }
        catch (Exception ex) { Utilities.Log($"Tray error: {ex}"); }
        finally
        {
            State.Current.OnCalibrationComplete -= NotifyCompletion;
            if (_window != null && Window.AnyElements) DestroyWindow(Hwnd);
            State.Current.Stop();
            _window = null;
            _ready.Set();
        }
    }

    void BuildMenu(Font heading, Font small)
    {
        var items = _window.Children;
        Label Text(string text, int x, int y, int width, int height, Font font = null, Alignment align = Alignment.Left)
            => items.Add(new Label(text, align, centerVertically: true)
            {
                X = x, Y = y, Width = width, Height = height, Font = font, Foreground = Ink, Background = Surface
            });
        void Rule(int y) => items.Add(new Panel(12, y, Width - 24, 1, Color.FromArgb(221, 224, 229)));

        _dot = Text("●", 17, 9, 18, 24);
        _status = Text("", 35, 9, 220, 24, heading);
        _hint = Text("", 17, 31, 240, 20, small);
        _hint.Foreground = Muted;
        Rule(59);
        _tracker = Text("  Tracker", 8, 64, 224, 32);
        _arrow = Text("›", 232, 64, 32, 32, heading, Alignment.Center);
        _tracker.OnClick = _arrow.OnClick = _ => ChooseTracker();
        _calibrate = Text("  Calibrate", 8, 96, 256, 32);
        _calibrate.OnClick = _ => Calibrate();
        Rule(132);
        Text("Correction Speed", 17, 141, 160, 23);
        _speedText = Text("", 181, 141, 74, 23, align: Alignment.Right);
        _speedText.Foreground = Accent;
        _speed = items.Add(new Slider { X = 13, Y = 168, Width = 246, Height = 27 });
        _speed.Min = 1;
        _speed.Max = 200;
        _speed.Value = State.Current.Speed;
        _speedText.SetText($"{State.Current.Speed}%");
        _speed.OnValueChanged += (_, value) =>
        {
            State.Current.Speed = (int)value;
            _speedText.SetText($"{value}%");
            _speedChanged = true;
            SetTimer(Hwnd, SaveSpeed, 500, 0);
        };
        Rule(199);
        _quit = Text("  Quit", 8, 206, 256, 34);
        _quit.OnClick = _ => Quit();
        _window.Arrange();
    }

    void FlushSpeed()
    {
        if (!_speedChanged) return;
        _speedChanged = false;
        KillTimer(Hwnd, SaveSpeed);
        State.Current.WriteToDisk();
    }

    void UpdateStatus()
    {
        var state = State.Current;
        var target = state.Target;
        var warning = Color.FromArgb(179, 105, 0);
        (string Title, string Hint, Color Color, bool Ready) status = target == null ? ("Correction disabled", "Select the tracker on your headset.", Muted, false)
            : !state.Available(target.Serial) ? ("Waiting for tracker", target.Serial, warning, false)
            : target.Calibration is { } samples ? ($"Calibrating {samples.CollectedSampleCount * 100 / Calibration.MaxSamples}%",
                "Slowly turn, tilt and move your head.", Accent, false)
            : target.Mount == null ? ("Calibration needed", target.Serial, warning, true)
            : ("Calibrated", target.Serial, Color.FromArgb(19, 133, 79), true);
        if (_lastStatus == status) return;
        _lastStatus = status;
        _dot.Foreground = status.Color;
        InvalidateRect(_dot.Hwnd, 0, true);
        _status.SetText($"{status.Title}");
        _hint.SetText($"{status.Hint}");
        _calibrate.Disabled = !status.Ready;
        if (_calibrate.Disabled && _highlight == 1) Highlight(-1);
    }

    void Calibrate()
    {
        State.Current.StartCalibration(); // rechecks the tracker even if the menu is stale
        UpdateStatus();
    }

    void NotifyCompletion() => PostMessageW(Hwnd, CalibrationDone, 0, 0);

    void Quit()
    {
        _confirming = true;
        bool quit = _window.MessageBox("Quit Calcium",
            "Quit Calcium? Tracking correction will stop until you restart SteamVR.",
            _window.Icon, MessageBoxIcon.Question);
        _confirming = false;
        if (quit)
        {
            _stopping = true;
            _window.Dispose();
        }
        else if (!_stopping) HidePopup();
    }

    void Highlight(int index)
    {
        if (_highlight == index) return;
        _highlight = index;
        _tracker.Background = _arrow.Background = index == 0 ? Hover : Surface;
        _calibrate.Background = index == 1 ? Hover : Surface;
        _quit.Background = index == 3 ? Hover : Surface;
    }

    bool HandleKey(int key)
    {
        if (key == 27) // Escape
        {
            HidePopup();
            var data = IconData();
            unsafe { Shell_NotifyIconW(NIM_SETFOCUS, &data); }
        }
        else if (key is 9 or 38 or 40) // Tab, Up, Down
        {
            int delta = key == 38 || (key == 9 && GetKeyState(16) < 0) ? -1 : 1;
            int next = _highlight < 0 ? (delta == 1 ? 0 : 3) : (_highlight + delta + 4) % 4;
            if (next == 1 && _calibrate.Disabled) next += delta;
            Highlight(next);
            SetFocus(next == 2 ? _speed.Hwnd : Hwnd);
        }
        else if (key == 39 && _highlight == 0) ChooseTracker();
        else if (key is 13 or 32)
        {
            if (_highlight == 0) ChooseTracker();
            else if (_highlight == 1) Calibrate();
            else if (_highlight == 3) Quit();
        }
        else return false;
        return true;
    }

    public void Dispose()
    {
        _ready.Wait();
        _stopping = true;
        _window?.Dispose();
        _thread.Join();
    }
}

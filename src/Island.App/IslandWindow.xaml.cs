// SPDX-License-Identifier: GPL-3.0-or-later
// The island: a black pill at the top of the screen that springs between its
// faces (at rest, a live activity, a toast, open) and catches the mouse only
// where it is drawn.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Island.Core;
using Screen = System.Windows.Forms.Screen;

namespace Island.App;

public partial class IslandWindow : Window, IIslandHost
{
    const double MaxRadius = 34;
    const double HoverGrowW = 10;
    const double HoverGrowH = 2;
    const double BubbleSize = 30;
    const double BubbleGap = 6;
    const int HotkeyOpen = 1;

    readonly SettingsStore _store;
    readonly IReadOnlyList<IslandTab> _tabs;
    readonly IReadOnlyList<IIslandService> _services;
    readonly Action _openSettings;
    readonly ActivityBoard<LiveActivity> _board = new();
    readonly ToastQueue _toasts = new();
    readonly SpringSet _springs;
    readonly ExpandedView _expandedView;
    readonly FrameworkElement _idle;
    readonly Action _refreshIdle;
    readonly MinuteTicker _minute;
    readonly DispatcherTimer _toastTimer = new();

    IntPtr _hwnd;
    uint _appBarMessage;
    bool _appBar;
    bool _expanded;
    bool _fullscreen;
    bool _animating;
    TimeSpan _lastFrame;
    object? _faceKey;
    Size _faceSize;
    Color _accent = Colors.White;

    public IslandWindow(SettingsStore store, IReadOnlyList<IslandTab> tabs, IReadOnlyList<IIslandService> services, Action openSettings)
    {
        InitializeComponent();
        _store = store;
        _tabs = tabs;
        _services = services;
        _openSettings = openSettings;
        _springs = new SpringSet(SpringParams.For(store.Current.Motion), ("w", 90), ("h", Views.IdleHeight), ("glow", 0), ("bo", 0));
        _expandedView = new ExpandedView(tabs, () => { Collapse(); _openSettings(); });
        _idle = Views.Idle(store.Current, out _refreshIdle);
        _minute = new MinuteTicker(() =>
        {
            _refreshIdle();
            if (_faceKey as string == "idle")
                Relayout();
        });

        _board.Changed += () => Update();
        _toastTimer.Tick += (_, _) => NextToast();
        _store.Changed += _ => Dispatcher.BeginInvoke(ApplySettings);

        Pill.MouseEnter += (_, _) => Relayout();
        Pill.MouseLeave += (_, _) => Relayout();
        Pill.MouseLeftButtonUp += (_, e) => { OnPillClick(); e.Handled = true; };
        Pill.MouseRightButtonUp += (_, e) => { if (!_expanded) Expand("notifications"); e.Handled = true; };
        Bubble.MouseLeftButtonUp += (_, e) => { OnBubbleClick(); e.Handled = true; };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && _expanded) { Collapse(); e.Handled = true; } };
        Deactivated += (_, _) => { if (_expanded) Collapse(); };
        SourceInitialized += (_, _) => OnSourceInitialized();
        Loaded += (_, _) => OnLoaded();
        DpiChanged += (_, _) => Place();
        Closed += (_, _) => Shutdown();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
    }

    // ------------------------------------------------------------ host API ---

    public SettingsStore Store => _store;
    public IslandSettings Settings => _store.Current;
    public bool Expanded => _expanded;

    public void SetActivity(LiveActivity activity) => OnUi(() => _board.Set(activity));
    public void RemoveActivity(string id) => OnUi(() => _board.Remove(id));
    public bool HasActivity(string id) => _board.Contains(id);
    public LiveActivity? GetActivity(string id) => _board.Get(id);

    public void Toast(Toast toast) => OnUi(() =>
    {
        // Do not disturb: banners stay quiet; a sticky request (an agent waiting for you) still shows
        if (Settings.DoNotDisturb && toast.Kind == ToastKind.Banner && !toast.Sticky)
            return;
        switch (_toasts.Push(toast, _expanded))
        {
            case ToastOutcome.Shown:
                ArmToastTimer();
                Update(force: true);
                break;
            case ToastOutcome.Updated:
                ArmToastTimer();
                Update(force: true);
                break;
        }
    });

    public void WithdrawToast(string id) => OnUi(() =>
    {
        if (_toasts.Remove(id))
            NextToast();
    });

    public void Expand(string? tab = null) => OnUi(() =>
    {
        if (!_expanded)
        {
            _expanded = true;
            _toastTimer.Stop();
            Native.AddExStyle(_hwnd, 0, Native.WS_EX_NOACTIVATE);
            Activate();
            Native.SetForegroundWindow(_hwnd);
            _expandedView.ShowAgain();
        }
        _expandedView.Select(tab, Settings);
        Update(force: true);
    });

    public void Collapse() => OnUi(() =>
    {
        if (!_expanded)
            return;
        _expanded = false;
        _expandedView.Hide();
        Native.AddExStyle(_hwnd, Native.WS_EX_NOACTIVATE);
        // banners that arrived while the island was open come now
        if (_toasts.Current is null && _toasts.Next() is not null)
            ArmToastTimer();
        Update(force: true);
    });

    public void Relayout() => OnUi(() => Update(force: false, remeasure: true));

    public T? Service<T>() where T : class, IIslandService => _services.OfType<T>().FirstOrDefault();

    void OnUi(Action a)
    {
        if (Dispatcher.CheckAccess())
            a();
        else
            Dispatcher.BeginInvoke(a);
    }

    // ----------------------------------------------------------- lifecycle ---

    void OnSourceInitialized()
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        Native.AddExStyle(_hwnd, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
        var source = HwndSource.FromHwnd(_hwnd);
        source.AddHook(WndProc);
        RegisterAppBar();
        Native.RegisterHotKey(_hwnd, HotkeyOpen, Native.MOD_WIN | Native.MOD_ALT | Native.MOD_NOREPEAT, 0x49 /* I */);
        Place();
    }

    void OnLoaded()
    {
        ApplyTheme();
        Update(force: true, immediate: true);
        foreach (var service in _services)
        {
            try
            {
                service.Start(this);
            }
            catch (Exception e)
            {
                Log.Error($"service {service.GetType().Name} failed to start", e);
            }
        }
    }

    void Shutdown()
    {
        _minute.Stop();
        _toastTimer.Stop();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        if (_animating)
            CompositionTarget.Rendering -= OnFrame;
        foreach (var service in _services)
        {
            try
            {
                service.Dispose();
            }
            catch (Exception e)
            {
                Log.Error($"service {service.GetType().Name} failed to stop", e);
            }
        }
        if (_hwnd != IntPtr.Zero)
            Native.UnregisterHotKey(_hwnd, HotkeyOpen);
        UnregisterAppBar();
    }

    void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(Place);

    void ApplySettings()
    {
        _springs.Configure(SpringParams.For(Settings.Motion));
        _refreshIdle();
        _expandedView.Rebuild(Settings);
        ApplyTheme();
        Place();
        Update(force: true);
    }

    // ----------------------------------------------------- window messages ---

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_appBar && msg == _appBarMessage && wParam.ToInt32() == Native.ABN_FULLSCREENAPP)
        {
            _fullscreen = lParam != IntPtr.Zero;
            ApplyVisibility();
        }
        else if (msg == Native.WM_HOTKEY && wParam.ToInt32() == HotkeyOpen)
        {
            if (_expanded)
                Collapse();
            else
                Expand();
            handled = true;
        }
        return IntPtr.Zero;
    }

    /// <summary>Registered as an app bar that reserves no space: Windows then tells us when an app goes full screen.</summary>
    void RegisterAppBar()
    {
        _appBarMessage = Native.RegisterWindowMessage("IlhaDinamica.AppBar");
        var data = new Native.APPBARDATA
        {
            cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.APPBARDATA>(),
            hWnd = _hwnd,
            uCallbackMessage = _appBarMessage,
        };
        _appBar = Native.SHAppBarMessage(Native.ABM_NEW, ref data) != UIntPtr.Zero;
    }

    void UnregisterAppBar()
    {
        if (!_appBar)
            return;
        var data = new Native.APPBARDATA { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.APPBARDATA>(), hWnd = _hwnd };
        Native.SHAppBarMessage(Native.ABM_REMOVE, ref data);
        _appBar = false;
    }

    void ApplyVisibility()
    {
        // in full screen the island hides, but a toast still shows for a moment
        var hide = _fullscreen && Settings.HideInFullscreen && !_expanded && _toasts.Current is null;
        Stage.Opacity = hide ? 0 : 1;
        Stage.IsHitTestVisible = !hide;
    }

    // ------------------------------------------------------------ placement ---

    /// <summary>Top centre of the chosen screen, in that screen's own scale.</summary>
    void Place()
    {
        if (_hwnd == IntPtr.Zero)
            return;
        var screen = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == Settings.Monitor) ?? Screen.PrimaryScreen;
        if (screen is null)
            return;
        var b = screen.Bounds;
        var scale = Native.ScaleAt(b.Left + b.Width / 2, b.Top + 1);
        var w = (int)Math.Round(Width * scale);
        var h = (int)Math.Round(Height * scale);
        var x = b.Left + (b.Width - w) / 2;
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, b.Top, w, h, Native.SWP_NOACTIVATE);
    }

    // ----------------------------------------------------------------- faces ---

    /// <param name="force">Rebuild the face even if the same thing is on screen (its content changed).</param>
    /// <param name="remeasure">Keep the face, measure it again.</param>
    void Update(bool force = false, bool immediate = false, bool remeasure = false)
    {
        object key;
        Func<FrameworkElement> build;
        var top = _board.Top;
        if (_expanded)
        {
            key = "expanded";
            build = () => _expandedView.Element;
        }
        else if (_toasts.Current is { } toast)
        {
            key = toast;
            build = () => Views.Toast(toast, NextToast);
        }
        else if (top is not null)
        {
            key = top;
            build = () => Views.Live(top);
        }
        else
        {
            key = "idle";
            build = () => _idle;
        }

        if (force || !ReferenceEquals(key, _faceKey) && !Equals(key, _faceKey))
        {
            var element = build();
            if (!ReferenceEquals(Face.Content, element))
            {
                Face.Content = element;
                FadeIn(element, immediate);
            }
            _faceKey = key;
            remeasure = true;
        }
        if (remeasure && Face.Content is FrameworkElement fe)
        {
            fe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _faceSize = fe.DesiredSize;
        }

        var w = _faceSize.Width;
        var h = _faceSize.Height;
        if (Settings.Theme == IslandTheme.Minimal && _faceKey as string == "idle")
        {
            w = 70; // a slim bar instead of the clock
            h = 10;
        }
        if (!_expanded && Settings.HoverGrow && Pill.IsMouseOver)
        {
            w += HoverGrowW;
            h += HoverGrowH;
        }
        var live = !_expanded && _toasts.Current is null && top is not null;
        var glow = live && top!.Glow && Settings.MediaGlow ? 1 : 0;
        var second = live ? _board.Second : null;
        BubbleFace.Content = second?.Bubble?.Invoke();
        Bubble.IsHitTestVisible = second is not null;

        _accent = Ui.ParseColor((live ? top!.Accent : null) ?? _toasts.Current?.Accent, Colors.White);
        HaloShadow.Color = _accent;
        ApplyTint(top);
        ApplyVisibility();

        var reduce = Settings.MotionFollowSystem && !SystemParameters.ClientAreaAnimation;
        _springs.SetTargets(new Dictionary<string, double>
        {
            ["w"] = Math.Max(w, 40),
            ["h"] = Math.Max(h, 8),
            ["glow"] = glow,
            ["bo"] = second is null ? 0 : 1,
        }, immediate || reduce);
        ApplyFrame();
        if (!_springs.Settled)
            StartAnimating();
    }

    void FadeIn(FrameworkElement element, bool immediate)
    {
        if (immediate || Settings.MotionFollowSystem && !SystemParameters.ClientAreaAnimation)
        {
            element.BeginAnimation(OpacityProperty, null);
            element.Opacity = 1;
            return;
        }
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
    }

    /// <summary>The cover's colour while music leads, like the player's buttons on the iPhone.</summary>
    void ApplyTint(LiveActivity? top)
    {
        Color? tint = null;
        if (Settings.MediaTint)
        {
            var media = _board.All.FirstOrDefault(a => a.Tab == "media");
            if (media?.Accent is not null)
            {
                var shown = _expanded ? _expandedView.CurrentTab == "media" : _toasts.Current is null && top == media;
                if (shown)
                    tint = Ui.ParseColor(media.Accent, Colors.Black);
            }
        }
        var baseColor = Settings.Theme == IslandTheme.Glass ? Color.FromArgb(0xD9, 0x1C, 0x1C, 0x1E) : Colors.Black;
        if (tint is { } c)
        {
            // a dark wash of the colour: text stays readable
            baseColor = Color.FromArgb(baseColor.A, (byte)(c.R * 0.22), (byte)(c.G * 0.22), (byte)(c.B * 0.22));
        }
        Pill.Background = new SolidColorBrush(baseColor);
    }

    void ApplyTheme()
    {
        switch (Settings.Theme)
        {
            case IslandTheme.Glass:
                Pill.BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
                Pill.BorderThickness = new Thickness(1);
                break;
            case IslandTheme.Outline:
                Pill.BorderBrush = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
                Pill.BorderThickness = new Thickness(1.5);
                break;
            default:
                Pill.BorderBrush = null;
                Pill.BorderThickness = new Thickness(0);
                break;
        }
        Bubble.Background = Settings.Theme == IslandTheme.Glass ? new SolidColorBrush(Color.FromArgb(0xD9, 0x1C, 0x1C, 0x1E)) : Brushes.Black;
    }

    // ------------------------------------------------------------- animation ---

    void StartAnimating()
    {
        if (_animating)
            return;
        _animating = true;
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnFrame;
    }

    void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _lastFrame)
            return; // WPF may call twice per frame
        var dt = _lastFrame == TimeSpan.Zero ? 1 / 60.0 : (now - _lastFrame).TotalSeconds;
        _lastFrame = now;
        _springs.Step(dt);
        ApplyFrame();
        if (_springs.Settled)
        {
            // idle again: no per-frame work at all
            CompositionTarget.Rendering -= OnFrame;
            _animating = false;
        }
    }

    void ApplyFrame()
    {
        var w = Math.Round(_springs["w"]);
        var h = Math.Round(_springs["h"]);
        var x = Math.Round((Width - w) / 2);
        var y = Settings.VerticalOffset;
        var r = Math.Min(h / 2, MaxRadius);

        Pill.Width = w;
        Pill.Height = h;
        Pill.CornerRadius = new CornerRadius(r);
        Canvas.SetLeft(Pill, x);
        Canvas.SetTop(Pill, y);
        PillStage.Width = w;
        PillStage.Height = h;
        PillStage.Clip = new RectangleGeometry(new Rect(0, 0, w, h), r, r);
        // the face keeps its natural size and stays centred while the pill grows around it
        Canvas.SetLeft(Face, Math.Round((w - _faceSize.Width) / 2));
        Canvas.SetTop(Face, Math.Round((h - _faceSize.Height) / 2));

        var glow = _springs["glow"];
        Halo.Opacity = Math.Clamp(glow, 0, 1) * 0.6;
        Halo.Width = w;
        Halo.Height = h;
        Halo.CornerRadius = new CornerRadius(r);
        Halo.Background = Brushes.Black;
        Canvas.SetLeft(Halo, x);
        Canvas.SetTop(Halo, y);

        var bo = Math.Clamp(_springs["bo"], 0, 1);
        Bubble.Opacity = bo;
        Canvas.SetLeft(Bubble, x + w + BubbleGap * bo);
        Canvas.SetTop(Bubble, y + Math.Round((h - BubbleSize) / 2));
    }

    // ---------------------------------------------------------------- toasts ---

    void ArmToastTimer()
    {
        _toastTimer.Stop();
        if (_toasts.Current is not { Sticky: false } t)
            return;
        _toastTimer.Interval = t.Duration;
        _toastTimer.Start();
    }

    void NextToast()
    {
        _toastTimer.Stop();
        if (_toasts.Next() is not null)
            ArmToastTimer();
        Update(force: true);
    }

    // ---------------------------------------------------------------- clicks ---

    void OnPillClick()
    {
        if (_expanded)
            return;
        if (_toasts.Current is { } t)
        {
            NextToast();
            if (t.OnActivate is not null)
                t.OnActivate();
            else
                Expand(t.Tab);
            return;
        }
        if (_board.Top is { } a)
        {
            if (a.OnClick is not null)
                a.OnClick();
            else
                Expand(a.Tab);
            return;
        }
        Expand();
    }

    void OnBubbleClick()
    {
        if (_board.Second is not { } a)
            return;
        if (a.OnClick is not null)
            a.OnClick();
        else
            Expand(a.Tab);
    }
}

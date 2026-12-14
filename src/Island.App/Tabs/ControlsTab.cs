// SPDX-License-Identifier: GPL-3.0-or-later
// Controles: tiles (Wi-Fi, Bluetooth, sound output, microphone, Do not
// disturb, dark mode, power mode), volume and brightness, your quick actions
// and the power row. Wi-Fi, Bluetooth, output and microphone open a list.
// Power buttons need a second click within 4 s.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Island.App.Services;
using Island.Core;

namespace Island.App.Tabs;

sealed class ControlsTab : IslandTab, IHostedTab
{
    enum Sub { None, Wifi, Bluetooth, Output, Input }

    const string On = "#0a84ff";
    static readonly TimeSpan ConfirmWindow = TimeSpan.FromSeconds(4);

    readonly ConfirmGate _gate = new(ConfirmWindow);
    readonly DispatcherTimer _confirmTimer = new() { Interval = ConfirmWindow };
    readonly DispatcherTimer _scanTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    IIslandHost? _host;
    AudioService? _audio;
    WirelessService? _wireless;
    SystemService? _system;
    bool _shown;
    Sub _sub;
    bool _syncing;

    // Wi-Fi password asked in the list
    string? _askSsid;
    string? _askError;
    bool _askBusy;
    string? _pairing;

    Grid? _root;
    FrameworkElement? _main;
    FrameworkElement? _subPage;
    TextBlock? _subTitle;
    StackPanel? _list;
    UniformGrid? _tiles;
    Slider? _volume;
    Button? _muteButton;
    FrameworkElement? _brightnessRow;
    Slider? _brightness;
    WrapPanel? _quick;
    StackPanel? _powerRow;
    TextBlock? _confirmHint;
    readonly Dictionary<string, Button> _powerButtons = new();

    public override string Id => "controls";
    public override string Glyph => "";
    public override string Title => L.T("Controles");

    public void Attach(IIslandHost host)
    {
        _host = host;
        _audio = host.Service<AudioService>();
        _wireless = host.Service<WirelessService>();
        _system = host.Service<SystemService>();
        void OnChange()
        {
            // while a Wi-Fi password is being typed, background updates must not rebuild the list (it would erase it)
            if (_shown && !(_sub == Sub.Wifi && _askSsid is not null))
                Sync();
        }
        if (_audio is not null)
            _audio.Changed += OnChange;
        if (_wireless is not null)
            _wireless.Changed += OnChange;
        if (_system is not null)
            _system.Changed += OnChange;
        host.Store.Changed += _ => host.Dispatcher.BeginInvoke(OnChange);
    }

    protected override FrameworkElement Build()
    {
        _tiles = new UniformGrid { Columns = 4 };

        _muteButton = Ui.IconButton("", L.T("Mudo"), () => _audio?.ToggleMute(), 16);
        _volume = Slider(L.T("Volume"), v => _audio?.SetVolume(v));
        var volumeRow = SliderRow(_muteButton, _volume, Ui.IconButton("", L.T("Saída de áudio"), () => Open(Sub.Output), 15));

        _brightness = Slider(L.T("Brilho"), v => _system?.SetBrightness(v));
        _brightnessRow = SliderRow(Ui.Icon("", 16, Ui.FgDim), _brightness, null);

        _quick = new WrapPanel();

        _confirmHint = Ui.Text("", 12, fg: Ui.Brush("#ff9f0a"));
        _confirmHint.Visibility = Visibility.Collapsed;
        _confirmHint.HorizontalAlignment = HorizontalAlignment.Center;
        _powerRow = Ui.Row(4);
        _powerRow.HorizontalAlignment = HorizontalAlignment.Center;
        _powerRow.Children.Add(Ui.IconButton("", L.T("Captura"), () => { _host?.Collapse(); SystemService.Screenshot(); }));
        _powerRow.Children.Add(Ui.IconButton("", L.T("Configurações do Windows"), () => { _host?.Collapse(); SystemService.OpenSettings(); }));
        _powerRow.Children.Add(Ui.IconButton("", L.T("Bloquear"), () => { _host?.Collapse(); SystemService.Lock(); }));
        AddPower("suspend", "", L.T("Suspender"), L.T("Clique de novo para suspender"), SystemService.Suspend);
        AddPower("logout", "", L.T("Sair da sessão"), L.T("Clique de novo para sair da sessão"), SystemService.LogOut);
        AddPower("restart", "", L.T("Reiniciar"), L.T("Clique de novo para reiniciar"), SystemService.Restart);
        AddPower("shutdown", "", L.T("Desligar"), L.T("Clique de novo para desligar"), SystemService.ShutDown);
        _confirmTimer.Tick += (_, _) => Disarm();

        var main = Ui.Column(10, _tiles, volumeRow, _brightnessRow, _quick, Ui.Column(4, _powerRow, _confirmHint));
        _main = new ScrollViewer { Content = main, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        // the list page (networks, devices, outputs)
        _subTitle = Ui.Text("", 14, FontWeights.SemiBold);
        _list = Ui.Column(4);
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var back = Ui.IconButton("", L.T("Voltar"), () => Open(Sub.None), 14);
        head.Children.Add(back);
        _subTitle.Margin = new Thickness(8, 0, 0, 0);
        head.Children.Add(_subTitle);
        var gear = Ui.IconButton("", L.T("Abrir nas Configurações"), OpenSubSettings, 14);
        DockPanel.SetDock(gear, Dock.Right);
        head.Children.Insert(0, gear);
        var sub = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        sub.Children.Add(head);
        sub.Children.Add(new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        sub.Visibility = Visibility.Collapsed;
        _subPage = sub;

        _scanTimer.Tick += (_, _) => _wireless?.Scan();
        _root = new Grid();
        _root.Children.Add(_main);
        _root.Children.Add(_subPage);
        return _root;
    }

    Slider Slider(string name, Action<double> changed)
    {
        var s = new Slider { Style = Ui.Res<Style>("IslandSlider"), Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(s, name);
        s.ValueChanged += (_, e) =>
        {
            if (!_syncing)
                changed(e.NewValue);
        };
        return s;
    }

    static FrameworkElement SliderRow(FrameworkElement left, Slider slider, FrameworkElement? right)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        g.Children.Add(left);
        Grid.SetColumn(slider, 1);
        slider.Margin = new Thickness(6, 0, 6, 0);
        g.Children.Add(slider);
        if (right is not null)
        {
            Grid.SetColumn(right, 2);
            g.Children.Add(right);
        }
        return g;
    }

    void AddPower(string id, string glyph, string label, string confirm, Action run)
    {
        var b = Ui.IconButton(glyph, label, () =>
        {
            if (_gate.Press(id, DateTimeOffset.Now))
            {
                Disarm();
                _host?.Collapse();
                run();
                return;
            }
            Arm(id, confirm);
        });
        _powerButtons[id] = b;
        _powerRow!.Children.Add(b);
    }

    void Arm(string id, string hint)
    {
        foreach (var (key, button) in _powerButtons)
            button.Background = key == id ? Ui.Brush("#ff453a") : Brushes.Transparent;
        _confirmHint!.Text = hint;
        _confirmHint.Visibility = Visibility.Visible;
        _confirmTimer.Stop();
        _confirmTimer.Start();
    }

    void Disarm()
    {
        _confirmTimer.Stop();
        _gate.Reset();
        foreach (var button in _powerButtons.Values)
            button.Background = Brushes.Transparent;
        if (_confirmHint is not null)
            _confirmHint.Visibility = Visibility.Collapsed;
    }

    // ------------------------------------------------------------- tiles ---

    Button Tile(string glyph, string title, string? subtitle, bool on, Action toggle, Action? more, bool enabled = true)
    {
        var text = Ui.Column(0, Ui.Text(title, 12.5, FontWeights.SemiBold), Ui.Text(subtitle ?? "", 11, fg: on ? Ui.Fg : Ui.FgDim));
        var row = new DockPanel { LastChildFill = true };
        var icon = Ui.Icon(glyph, 16);
        icon.Margin = new Thickness(0, 0, 8, 0);
        row.Children.Add(icon);
        if (more is not null)
        {
            var arrow = Ui.IconButton("", L.F("{name}: mais", ("name", title)), more, 11);
            arrow.Width = 26;
            arrow.Height = 26;
            DockPanel.SetDock(arrow, Dock.Right);
            row.Children.Add(arrow);
        }
        row.Children.Add(text);
        var b = new Button
        {
            Style = Ui.Res<Style>("IslandButton"),
            Content = row,
            Background = on ? Ui.Brush(On) : Ui.Surface,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 8, 6, 8),
            Margin = new Thickness(3),
            IsEnabled = enabled,
        };
        System.Windows.Automation.AutomationProperties.SetName(b, title);
        b.Click += (_, e) =>
        {
            // the arrow is a button inside the tile: its click must not toggle
            if (e.OriginalSource is Button inner && inner != b)
                return;
            toggle();
        };
        return b;
    }

    void SyncTiles()
    {
        var t = _tiles!;
        t.Children.Clear();
        var w = _wireless;
        if (w is not null && w.HasWifi)
        {
            var sub = !w.WifiOn ? L.T("Desligado") : w.ConnectedSsid ?? L.T("Desconectado");
            t.Children.Add(Tile(WifiRules.Glyph(w.WifiOn ? w.ConnectedBars : 0), "Wi-Fi", sub, w.WifiOn, () => w.SetWifi(!w.WifiOn), () => Open(Sub.Wifi)));
        }
        if (w is not null && w.HasBluetooth)
        {
            var n = w.PairedDevices.Count(d => d.Connected);
            var sub = !w.BluetoothOn ? L.T("Desligado") : n > 0 ? L.N("{n} conectado", "{n} conectados", n) : L.T("Ligado");
            t.Children.Add(Tile("", L.T("Bluetooth"), sub, w.BluetoothOn, () => w.SetBluetooth(!w.BluetoothOn), () => Open(Sub.Bluetooth)));
        }
        if (_audio is { Available: true } a)
        {
            var outSub = a.OutputName is null ? L.T("Nenhuma saída") : (a.Muted ? L.T("Mudo") + " · " : "") + a.OutputName;
            t.Children.Add(Tile(a.Muted ? "" : "", L.T("Saída de áudio"), outSub, a.OutputName is not null && !a.Muted, a.ToggleMute, () => Open(Sub.Output)));
            var micSub = a.InputName is null ? L.T("Nenhum microfone") : (a.MicMuted ? L.T("Mudo") + " · " : "") + a.InputName;
            t.Children.Add(Tile(a.MicMuted ? "" : "", L.T("Microfone"), micSub, a.InputName is not null && !a.MicMuted, a.ToggleMicMute, () => Open(Sub.Input), a.InputName is not null));
        }
        if (_system is { } s)
        {
            t.Children.Add(Tile("", L.T("Não perturbe"), s.DoNotDisturb ? L.T("Ativado") : "", s.DoNotDisturb, s.ToggleDoNotDisturb, null));
            t.Children.Add(Tile("", L.T("Modo escuro"), s.DarkMode ? L.T("Ativado") : "", s.DarkMode, () => s.SetDarkMode(!s.DarkMode), null));
            var mode = s.Power switch
            {
                PowerMode.Efficiency => L.T("Economia"),
                PowerMode.Balanced => L.T("Equilibrado"),
                PowerMode.Performance => L.T("Desempenho"),
                _ => L.T("Indisponível"),
            };
            t.Children.Add(Tile("", L.T("Energia"), mode, s.Power == PowerMode.Performance, s.CyclePowerMode, null, s.Power is not null));
        }
    }

    // -------------------------------------------------------------- sync ---

    void Sync()
    {
        if (_root is null)
            return;
        if (_sub != Sub.None)
        {
            SyncList();
            return;
        }
        SyncTiles();
        _syncing = true;
        try
        {
            if (_audio is { Available: true } a)
            {
                _volume!.Value = a.Volume;
                _volume.IsEnabled = a.OutputName is not null;
                _muteButton!.Content = a.Muted || a.Volume <= 0 ? "" : a.Volume < 0.34 ? "" : a.Volume < 0.67 ? "" : "";
            }
            var b = _system?.Brightness;
            _brightnessRow!.Visibility = b is null ? Visibility.Collapsed : Visibility.Visible;
            if (b is not null && !_brightness!.IsMouseCaptureWithin)
                _brightness.Value = b.Value;
        }
        finally
        {
            _syncing = false;
        }

        _quick!.Children.Clear();
        foreach (var action in _host?.Settings.QuickActions ?? [])
        {
            if (string.IsNullOrWhiteSpace(action.Label) || string.IsNullOrWhiteSpace(action.Command))
                continue;
            var qa = action;
            var pill = Ui.Pill(qa.Label, () => _system?.RunQuickAction(qa), glyph: "");
            pill.Margin = new Thickness(0, 0, 6, 6);
            _quick.Children.Add(pill);
        }
        _quick.Visibility = _quick.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _powerButtons["logout"].Visibility = _host?.Settings.ShowLogout == false ? Visibility.Collapsed : Visibility.Visible;
    }

    // -------------------------------------------------------------- lists ---

    void Open(Sub sub)
    {
        if (_sub == Sub.Bluetooth && sub != Sub.Bluetooth)
            _wireless?.Discover(false);
        _sub = sub;
        _askSsid = null;
        _askError = null;
        _main!.Visibility = sub == Sub.None ? Visibility.Visible : Visibility.Collapsed;
        _subPage!.Visibility = sub == Sub.None ? Visibility.Collapsed : Visibility.Visible;
        _scanTimer.Stop();
        if (sub == Sub.Wifi)
        {
            _wireless?.Scan();
            _scanTimer.Start();
        }
        else if (sub == Sub.Bluetooth)
        {
            _wireless?.Discover(true);
        }
        Sync();
    }

    void OpenSubSettings()
    {
        _host?.Collapse();
        SystemService.OpenSettings(_sub switch
        {
            Sub.Wifi => "network-wifi",
            Sub.Bluetooth => "bluetooth",
            _ => "sound",
        });
    }

    void SyncList()
    {
        var list = _list!;
        list.Children.Clear();
        switch (_sub)
        {
            case Sub.Wifi:
                _subTitle!.Text = L.T("Redes Wi-Fi");
                WifiList(list);
                break;
            case Sub.Bluetooth:
                _subTitle!.Text = L.T("Dispositivos Bluetooth");
                BluetoothList(list);
                break;
            case Sub.Output:
                _subTitle!.Text = L.T("Saída de áudio");
                DeviceList(list, _audio?.Outputs ?? [], "", L.T("Nenhuma saída de áudio"));
                break;
            case Sub.Input:
                _subTitle!.Text = L.T("Microfone");
                DeviceList(list, _audio?.Inputs ?? [], "", L.T("Nenhum microfone"));
                break;
        }
    }

    static Button Row(string glyph, string title, string? subtitle, bool active, Action? click)
    {
        var text = Ui.Column(0, Ui.Text(title, 13, active ? FontWeights.SemiBold : FontWeights.Normal));
        if (!string.IsNullOrEmpty(subtitle))
            text.Children.Add(Ui.Text(subtitle, 11.5, fg: Ui.FgDim));
        var icon = Ui.Icon(glyph, 15, active ? Ui.Brush(On) : Ui.Fg);
        icon.Margin = new Thickness(0, 0, 10, 0);
        var row = new DockPanel();
        row.Children.Add(icon);
        row.Children.Add(text);
        var b = new Button
        {
            Style = Ui.Res<Style>("IslandButton"),
            Content = row,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 7, 12, 7),
        };
        System.Windows.Automation.AutomationProperties.SetName(b, title);
        if (click is not null)
            b.Click += (_, _) => click();
        return b;
    }

    static FrameworkElement Empty(string glyph, string text)
    {
        var c = Ui.Column(6, Ui.Icon(glyph, 28, Ui.FgFaint), Ui.Text(text, 13, fg: Ui.FgDim, trim: false));
        foreach (var child in c.Children.OfType<FrameworkElement>())
            child.HorizontalAlignment = HorizontalAlignment.Center;
        ((TextBlock)c.Children[1]).TextWrapping = TextWrapping.Wrap;
        ((TextBlock)c.Children[1]).TextAlignment = TextAlignment.Center;
        c.Margin = new Thickness(0, 30, 0, 0);
        return c;
    }

    void WifiList(StackPanel list)
    {
        var w = _wireless;
        if (w is null || !w.HasWifi)
        {
            list.Children.Add(w?.WifiAccessDenied == true
                ? Empty("", L.T("O Windows não deixou a ilha usar o Wi-Fi. Libere em Configurações → Privacidade → Localização."))
                : Empty("", L.T("Sem adaptador Wi-Fi")));
            return;
        }
        if (!w.WifiOn)
        {
            list.Children.Add(Empty("", L.T("Wi-Fi desligado")));
            return;
        }
        if (w.Networks.Count == 0)
        {
            list.Children.Add(Empty("", w.WifiAccessDenied
                ? L.T("Para listar redes, o Windows pede a Localização ligada para apps da área de trabalho.")
                : L.T("Procurando redes…")));
            return;
        }
        foreach (var n in w.Networks)
        {
            var net = n;
            string? sub = net.Connected ? L.T("Conectado · toque para desconectar") : net.Saved ? L.T("Salva") : null;
            if (_askSsid == net.Ssid)
                sub = _askBusy ? L.T("Conectando…") : L.T("Digite a senha · toque aqui para cancelar");
            var glyph = WifiRules.Glyph(net.Bars);
            list.Children.Add(Row(glyph, net.Ssid + (net.Secure ? " 🔒" : ""), sub, net.Connected, () => OnNetwork(net)));
            if (_askSsid == net.Ssid)
                list.Children.Add(PasswordRow(net));
        }
    }

    void OnNetwork(WifiNetwork net)
    {
        if (_wireless is not { } w || _askBusy)
            return;
        if (net.Connected)
        {
            w.Disconnect();
            return;
        }
        if (_askSsid == net.Ssid)
        {
            _askSsid = null; // tapped again: cancel
            _scanTimer.Start();
            Sync();
            return;
        }
        if (net.Secure && !net.Saved)
        {
            _scanTimer.Stop(); // the list holds still while you type
            _askSsid = net.Ssid;
            _askError = null;
            Sync();
            return;
        }
        _ = ConnectAsync(net, null);
    }

    FrameworkElement PasswordRow(WifiNetwork net)
    {
        var box = new PasswordBox
        {
            FontSize = 13,
            Padding = new Thickness(8, 5, 8, 5),
            Background = Ui.Surface,
            Foreground = Ui.Fg,
            CaretBrush = Ui.Fg,
            BorderThickness = new Thickness(0),
            IsEnabled = !_askBusy,
        };
        System.Windows.Automation.AutomationProperties.SetName(box, L.T("Senha"));
        var connect = Ui.Pill(_askBusy ? L.T("Conectando…") : L.T("Conectar"), Go, primary: true);
        connect.IsEnabled = !_askBusy;
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
                Go();
        };
        void Go()
        {
            if (!WifiRules.ValidPassword(box.Password))
            {
                _askError = L.T("A senha precisa ter de 8 a 63 caracteres");
                Sync();
                return;
            }
            _ = ConnectAsync(net, box.Password);
        }
        var g = new Grid { Margin = new Thickness(28, 2, 0, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(box);
        connect.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(connect, 1);
        g.Children.Add(connect);
        var col = Ui.Column(4, g);
        if (_askError is not null)
            col.Children.Add(Ui.Text(_askError, 11.5, fg: Ui.Brush("#ff453a")));
        // focus once the row is on screen
        box.Loaded += (_, _) => box.Focus();
        return col;
    }

    async Task ConnectAsync(WifiNetwork net, string? password)
    {
        if (_wireless is not { } w)
            return;
        _askSsid = net.Ssid;
        _askBusy = true;
        _askError = null;
        Sync();
        var result = await w.ConnectAsync(net.Ssid, password);
        _askBusy = false;
        switch (result)
        {
            case WifiConnectResult.Connected:
                _askSsid = null;
                if (_sub == Sub.Wifi)
                    _scanTimer.Start();
                break;
            case WifiConnectResult.NeedsPassword:
                _askError = null; // a saved network whose key changed: ask
                _scanTimer.Stop();
                break;
            case WifiConnectResult.WrongPassword:
                _askError = L.T("Senha incorreta");
                break;
            default:
                _askError = L.T("Não conectou");
                break;
        }
        Sync();
    }

    void BluetoothList(StackPanel list)
    {
        var w = _wireless;
        if (w is null || !w.HasBluetooth)
        {
            list.Children.Add(Empty("", L.T("Sem Bluetooth")));
            return;
        }
        if (!w.BluetoothOn)
        {
            list.Children.Add(Empty("", L.T("Bluetooth desligado")));
            return;
        }
        if (w.PairedDevices.Count > 0)
        {
            list.Children.Add(Section(L.T("Pareados")));
            foreach (var d in w.PairedDevices)
            {
                // Windows offers no public call to connect an audio device: its own page does it
                list.Children.Add(Row("", d.Name, (d.Connected ? L.T("Conectado") : L.T("Desconectado")) + " · " + L.T("toque para gerenciar"),
                    d.Connected, () => { _host?.Collapse(); SystemService.OpenSettings("bluetooth"); }));
            }
        }
        list.Children.Add(Section(w.Discovering ? L.T("Disponíveis · procurando…") : L.T("Disponíveis")));
        if (w.NearbyDevices.Count == 0)
        {
            var hint = Ui.Text(L.T("Nenhum aparelho por perto. Deixe-o em modo de pareamento."), 12, fg: Ui.FgFaint, trim: false);
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new Thickness(4, 2, 0, 0);
            list.Children.Add(hint);
        }
        foreach (var d in w.NearbyDevices)
        {
            var dev = d;
            var busy = _pairing == dev.Id;
            list.Children.Add(Row("", dev.Name, busy ? L.T("Pareando…") : L.T("Toque para parear"), false, busy ? null : () => _ = PairAsync(dev)));
        }
    }

    static TextBlock Section(string text)
    {
        var t = Ui.Text(text, 11.5, FontWeights.SemiBold, Ui.FgDim);
        t.Margin = new Thickness(4, 8, 0, 2);
        return t;
    }

    async Task PairAsync(BtDevice dev)
    {
        if (_wireless is not { } w || _pairing is not null)
            return;
        _pairing = dev.Id;
        Sync();
        var ok = await w.PairAsync(dev.Id);
        _pairing = null;
        if (!ok)
        {
            _host?.Toast(new Toast
            {
                Glyph = "",
                Title = L.T("Não pareou"),
                Subtitle = dev.Name,
                Accent = "#ff453a",
            });
        }
        Sync();
    }

    void DeviceList(StackPanel list, IReadOnlyList<AudioDevice> devices, string glyph, string empty)
    {
        if (devices.Count == 0)
        {
            list.Children.Add(Empty(glyph, empty));
            return;
        }
        foreach (var d in devices)
        {
            var dev = d;
            list.Children.Add(Row(glyph, dev.Name, dev.IsDefault ? L.T("Em uso") : null, dev.IsDefault, dev.IsDefault ? null : () => _audio?.SetDefault(dev.Id)));
        }
    }

    // ---------------------------------------------------------- lifecycle ---

    public override void Shown()
    {
        _shown = true;
        _system?.Refresh();
        Sync();
        if (_sub == Sub.Wifi)
        {
            _wireless?.Scan();
            _scanTimer.Start();
        }
        else if (_sub == Sub.Bluetooth)
        {
            _wireless?.Discover(true);
        }
    }

    public override void Hidden()
    {
        _shown = false;
        _scanTimer.Stop();
        _wireless?.Discover(false);
        Disarm();
    }
}

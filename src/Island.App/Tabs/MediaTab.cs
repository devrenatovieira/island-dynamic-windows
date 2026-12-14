// SPDX-License-Identifier: GPL-3.0-or-later
// Música: big cover, title and artist, a progress bar you can drag, shuffle,
// previous, play/pause, next, repeat, switching between players and a button
// that brings the player up.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Island.App.Services;
using Island.Core;
using Windows.Media;

namespace Island.App.Tabs;

sealed class MediaTab : IslandTab, IHostedTab
{
    readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    IIslandHost? _host;
    MediaService? _media;
    bool _shown;
    bool _dragging;

    Border? _coverBox;
    TextBlock? _title;
    TextBlock? _artist;
    TextBlock? _app;
    Slider? _progress;
    TextBlock? _elapsed;
    TextBlock? _remaining;
    Button? _shuffle;
    Button? _previous;
    Button? _play;
    Button? _next;
    Button? _repeat;
    StackPanel? _players;
    FrameworkElement? _player;
    FrameworkElement? _empty;

    public override string Id => "media";
    public override string Glyph => "";
    public override string Title => L.T("Música");
    public override bool Available(IslandSettings s) => s.EnableMedia;

    public void Attach(IIslandHost host)
    {
        _host = host;
        _media = host.Service<MediaService>();
        if (_media is not null)
            _media.Changed += () => { if (_shown) Sync(); };
    }

    protected override FrameworkElement Build()
    {
        _coverBox = new Border { Width = 132, Height = 132, CornerRadius = new CornerRadius(18), Background = Ui.Surface };
        _title = Ui.Text("", 19, FontWeights.SemiBold);
        _artist = Ui.Text("", 14, fg: Ui.FgDim);
        _app = Ui.Text("", 12, fg: Ui.FgFaint);

        _progress = new Slider { Style = Ui.Res<Style>("IslandSlider"), Minimum = 0, Maximum = 1, IsMoveToPointEnabled = true };
        System.Windows.Automation.AutomationProperties.SetName(_progress, L.T("Posição da música"));
        _progress.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _dragging = true));
        _progress.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
        {
            _dragging = false;
            SeekToSlider();
        }));
        // a click on the bar (not a drag) jumps there too
        _progress.PreviewMouseLeftButtonUp += (_, _) => { if (!_dragging) SeekToSlider(); };
        _elapsed = Ui.Text("0:00", 11.5, fg: Ui.FgFaint);
        _remaining = Ui.Text("0:00", 11.5, fg: Ui.FgFaint);
        var times = new DockPanel { LastChildFill = false };
        times.Children.Add(_elapsed);
        DockPanel.SetDock(_remaining, Dock.Right);
        times.Children.Add(_remaining);

        _shuffle = Ui.IconButton("", L.T("Aleatório"), () =>
        {
            if (_media?.State?.Shuffle is { } on)
                _media.SetShuffle(!on);
        }, 15);
        _previous = Ui.IconButton("", L.T("Anterior"), () => _media?.Previous(), 18);
        _play = Ui.IconButton("", L.T("Tocar ou pausar"), () => _media?.PlayPause(), 26);
        _next = Ui.IconButton("", L.T("Próxima"), () => _media?.Next(), 18);
        _repeat = Ui.IconButton("", L.T("Repetir"), CycleRepeat, 15);
        var raise = Ui.IconButton("", L.T("Abrir player"), () =>
        {
            _host?.Collapse();
            _media?.Raise();
        }, 15);
        var buttons = Ui.Row(10, _shuffle, _previous, _play, _next, _repeat, raise);
        buttons.HorizontalAlignment = HorizontalAlignment.Center;

        _players = Ui.Row(6);
        _players.HorizontalAlignment = HorizontalAlignment.Center;

        var text = Ui.Column(3, _app, _title, _artist);
        text.VerticalAlignment = VerticalAlignment.Center;
        var info = new Grid();
        info.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        info.ColumnDefinitions.Add(new ColumnDefinition());
        info.Children.Add(_coverBox);
        text.Margin = new Thickness(18, 0, 0, 0);
        Grid.SetColumn(text, 1);
        info.Children.Add(text);

        _player = Ui.Column(10, info, Ui.Column(2, _progress, times), buttons, _players);

        var empty = Ui.Column(6,
            Ui.Icon("", 34, Ui.FgFaint),
            Ui.Text(L.T("Nada tocando"), 15, FontWeights.SemiBold),
            Ui.Text(L.T("Toque algo no Spotify, no navegador ou em outro player"), 12.5, fg: Ui.FgDim));
        foreach (var c in empty.Children.OfType<FrameworkElement>())
            c.HorizontalAlignment = HorizontalAlignment.Center;
        empty.VerticalAlignment = VerticalAlignment.Center;
        _empty = empty;

        _progressTimer.Tick += (_, _) => SyncProgress();
        var root = new Grid();
        root.Children.Add(_player);
        root.Children.Add(_empty);
        return root;
    }

    void SeekToSlider()
    {
        if (_progress is null || _media?.State is not { CanSeek: true, End.Ticks: > 0 } st)
            return;
        _media.Seek(TimeSpan.FromTicks((long)(_progress.Value * st.End.Ticks)));
    }

    void CycleRepeat()
    {
        if (_media?.State?.Repeat is not { } mode)
            return;
        _media.SetRepeat(mode switch
        {
            MediaPlaybackAutoRepeatMode.None => MediaPlaybackAutoRepeatMode.List,
            MediaPlaybackAutoRepeatMode.List => MediaPlaybackAutoRepeatMode.Track,
            _ => MediaPlaybackAutoRepeatMode.None,
        });
    }

    void Sync()
    {
        if (_player is null || _empty is null)
            return;
        var st = _media?.State;
        _player.Visibility = st is null ? Visibility.Collapsed : Visibility.Visible;
        _empty.Visibility = st is null ? Visibility.Visible : Visibility.Collapsed;
        if (st is null)
            return;

        _coverBox!.Background = st.Cover is null ? Ui.Surface : new ImageBrush(st.Cover) { Stretch = Stretch.UniformToFill };
        _coverBox.Child = st.Cover is null ? Ui.Icon("", 40, Ui.FgFaint) : null;
        _title!.Text = st.Title;
        _artist!.Text = st.Artist;
        _artist.Visibility = st.Artist.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _app!.Text = st.AppName;

        var accent = Ui.Brush(st.Accent, Colors.White);
        _play!.Content = st.Playing ? "" : "";
        _play.IsEnabled = st.CanPlayPause;
        _previous!.IsEnabled = st.CanPrevious;
        _next!.IsEnabled = st.CanNext;
        _shuffle!.Visibility = st.Shuffle is null ? Visibility.Collapsed : Visibility.Visible;
        _shuffle.Foreground = st.Shuffle == true ? accent : Ui.FgDim;
        _repeat!.Visibility = st.Repeat is null ? Visibility.Collapsed : Visibility.Visible;
        _repeat.Content = st.Repeat == MediaPlaybackAutoRepeatMode.Track ? "" : "";
        _repeat.Foreground = st.Repeat is MediaPlaybackAutoRepeatMode.List or MediaPlaybackAutoRepeatMode.Track ? accent : Ui.FgDim;
        _progress!.Foreground = accent;
        _progress.IsEnabled = st.CanSeek && st.End > TimeSpan.Zero;

        _players!.Children.Clear();
        var players = _media?.Players ?? [];
        _players.Visibility = players.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (players.Count > 1)
        {
            foreach (var (id, name) in players)
            {
                var b = Ui.Pill(name, () => _media?.Choose(id), primary: id == st.AppId);
                _players.Children.Add(b);
            }
        }
        SyncProgress();
    }

    void SyncProgress()
    {
        if (_progress is null || _media?.State is not { } st)
            return;
        var end = st.End;
        var now = st.PositionNow;
        if (!_dragging)
            _progress.Value = end > TimeSpan.Zero ? now.Ticks / (double)end.Ticks : 0;
        _elapsed!.Text = Timeline.Clock(now);
        _remaining!.Text = end > TimeSpan.Zero ? "-" + Timeline.Clock(end - now) : "";
    }

    public override void Shown()
    {
        _shown = true;
        Sync();
        _progressTimer.Start();
    }

    public override void Hidden()
    {
        _shown = false;
        _progressTimer.Stop();
    }
}

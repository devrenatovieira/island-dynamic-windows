// SPDX-License-Identifier: GPL-3.0-or-later
// Music: any player Windows shows in its media flyout (Spotify, a browser tab,
// VLC, Media Player…) through the system media sessions. Publishes the "media"
// activity (cover, title, accent from the cover) and drives the Música tab.
//
// WinRT raises its events on worker threads and any call can fail when a
// player quits halfway: every entry point catches, logs and carries on.

using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Island.Core;
using Windows.Media;
using Windows.Media.Control;
using GsmtcManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using GsmtcSession = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Island.App.Services;

/// <summary>What is playing, as the tab and the pill show it. Immutable: a new one per change.</summary>
public sealed record MediaState(
    string AppId,
    string AppName,
    string Title,
    string Artist,
    string Album,
    ImageSource? Cover,
    string? Accent,
    bool Playing,
    TimeSpan Position,
    DateTimeOffset PositionAt,
    TimeSpan End,
    double Rate,
    bool CanPrevious,
    bool CanNext,
    bool CanPlayPause,
    bool CanSeek,
    bool? Shuffle,
    MediaPlaybackAutoRepeatMode? Repeat)
{
    public TimeSpan PositionNow => Timeline.Position(Position, PositionAt, DateTimeOffset.Now, Playing, Rate, End);
}

public sealed class MediaService : IIslandService
{
    const string ActivityId = "media";
    static readonly TimeSpan PausedLinger = TimeSpan.FromSeconds(30);

    readonly DispatcherTimer _pausedTimer = new() { Interval = PausedLinger };
    IIslandHost? _host;
    GsmtcManager? _manager;
    GsmtcSession? _session;
    string? _coverKey;
    ImageSource? _cover;
    string? _accent;
    string? _lastTrack;
    int _seq;
    bool _disposed;

    /// <summary>Raised on the UI thread after <see cref="State"/> or <see cref="Players"/> change.</summary>
    public event Action? Changed;

    public MediaState? State { get; private set; }

    /// <summary>Every player with a session: (app id, readable name).</summary>
    public IReadOnlyList<(string Id, string Name)> Players { get; private set; } = [];

    public void Start(IIslandHost host)
    {
        _host = host;
        _pausedTimer.Tick += (_, _) =>
        {
            _pausedTimer.Stop();
            if (State is { Playing: false })
                _host?.RemoveActivity(ActivityId);
        };
        host.Store.Changed += _ => host.Dispatcher.BeginInvoke(Publish);
        _ = InitAsync();
    }

    async Task InitAsync()
    {
        try
        {
            _manager = await GsmtcManager.RequestAsync();
            if (_disposed)
                return;
            _manager.CurrentSessionChanged += (_, _) => Safe(() => Follow(_manager.GetCurrentSession()));
            _manager.SessionsChanged += (_, _) => Safe(RefreshPlayers);
            Follow(_manager.GetCurrentSession());
            RefreshPlayers();
        }
        catch (Exception e)
        {
            // older Windows or the media service is off: the island works without music
            Log.Error("media sessions unavailable", e);
        }
    }

    static void Safe(Action a)
    {
        try
        {
            a();
        }
        catch (Exception e)
        {
            Log.Error("media", e);
        }
    }

    void RefreshPlayers()
    {
        var sessions = _manager?.GetSessions() ?? [];
        var list = sessions.Select(s => (s.SourceAppUserModelId, MediaApp.DisplayName(s.SourceAppUserModelId))).ToList();
        _host?.Dispatcher.BeginInvoke(() =>
        {
            Players = list;
            Changed?.Invoke();
        });
        // the followed player went away: take whichever Windows considers current
        if (_session is not null && !sessions.Any(s => s.SourceAppUserModelId == _session.SourceAppUserModelId))
            Follow(_manager?.GetCurrentSession());
    }

    /// <summary>Show this player in the tab and on the pill.</summary>
    public void Choose(string appId) => Safe(() =>
    {
        var s = _manager?.GetSessions().FirstOrDefault(x => x.SourceAppUserModelId == appId);
        if (s is not null)
            Follow(s);
    });

    void Follow(GsmtcSession? session)
    {
        if (_session is not null)
        {
            _session.MediaPropertiesChanged -= OnMediaProperties;
            _session.PlaybackInfoChanged -= OnPlayback;
            _session.TimelinePropertiesChanged -= OnTimeline;
        }
        _session = session;
        _coverKey = null;
        if (session is not null)
        {
            session.MediaPropertiesChanged += OnMediaProperties;
            session.PlaybackInfoChanged += OnPlayback;
            session.TimelinePropertiesChanged += OnTimeline;
        }
        _ = RefreshAsync();
    }

    void OnMediaProperties(GsmtcSession s, MediaPropertiesChangedEventArgs e) => _ = RefreshAsync();
    void OnPlayback(GsmtcSession s, PlaybackInfoChangedEventArgs e) => _ = RefreshAsync();
    void OnTimeline(GsmtcSession s, TimelinePropertiesChangedEventArgs e) => _ = RefreshAsync();

    async Task RefreshAsync()
    {
        var seq = Interlocked.Increment(ref _seq); // a newer refresh wins over a slow one
        var session = _session;
        if (session is null)
        {
            _host?.Dispatcher.BeginInvoke(() => Apply(null, null, seq));
            return;
        }
        try
        {
            var props = await session.TryGetMediaPropertiesAsync();
            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();
            byte[]? coverBytes = null;
            var key = $"{session.SourceAppUserModelId}\n{props?.Title}\n{props?.Artist}\n{props?.AlbumTitle}";
            var needCover = key != _coverKey;
            if (needCover && props?.Thumbnail is { } thumb)
                coverBytes = await ReadAsync(thumb);
            var c = playback?.Controls;
            var state = new MediaState(
                session.SourceAppUserModelId ?? "",
                MediaApp.DisplayName(session.SourceAppUserModelId),
                props?.Title ?? "",
                props?.Artist ?? props?.AlbumArtist ?? "",
                props?.AlbumTitle ?? "",
                null,
                null,
                playback?.PlaybackStatus == PlaybackStatus.Playing,
                timeline?.Position ?? TimeSpan.Zero,
                timeline?.LastUpdatedTime ?? DateTimeOffset.MinValue,
                timeline is null ? TimeSpan.Zero : timeline.EndTime - timeline.StartTime,
                playback?.PlaybackRate ?? 1,
                c?.IsPreviousEnabled ?? false,
                c?.IsNextEnabled ?? false,
                c?.IsPlayPauseToggleEnabled ?? false,
                c?.IsPlaybackPositionEnabled ?? false,
                c?.IsShuffleEnabled == true ? playback?.IsShuffleActive : null,
                c?.IsRepeatEnabled == true ? playback?.AutoRepeatMode : null);
            _host?.Dispatcher.BeginInvoke(() =>
            {
                if (needCover)
                {
                    _coverKey = key;
                    (_cover, _accent) = Decode(coverBytes);
                }
                Apply(state with { Cover = _cover, Accent = _accent }, session, seq);
            });
        }
        catch (Exception e)
        {
            // the player closed while we were asking: the next event brings the truth
            Log.Error("media refresh", e);
        }
    }

    static async Task<byte[]?> ReadAsync(Windows.Storage.Streams.IRandomAccessStreamReference reference)
    {
        try
        {
            using var stream = await reference.OpenReadAsync();
            if (stream.Size == 0 || stream.Size > 8 * 1024 * 1024)
                return null;
            using var input = stream.AsStreamForRead();
            using var copy = new MemoryStream();
            await input.CopyToAsync(copy);
            return copy.ToArray();
        }
        catch (Exception e)
        {
            Log.Error("media cover", e);
            return null;
        }
    }

    /// <summary>Cover image (decoded small: it is shown at most at 132 px) and its accent.</summary>
    static (ImageSource?, string?) Decode(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
            return (null, null);
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.DecodePixelWidth = 264;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();

            // accent from a 24 px copy: plenty for an average, cheap to scan
            var small = new TransformedBitmap(bmp, new ScaleTransform(24.0 / bmp.PixelWidth, 24.0 / bmp.PixelHeight));
            var bgra = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
            var stride = bgra.PixelWidth * 4;
            var px = new byte[stride * bgra.PixelHeight];
            bgra.CopyPixels(px, stride, 0);
            return (bmp, CoverColor.Pick(px));
        }
        catch (Exception e) when (e is NotSupportedException or IOException or ArgumentException or InvalidOperationException or FileFormatException)
        {
            Log.Error("media cover decode", e);
            return (null, null);
        }
    }

    void Apply(MediaState? state, GsmtcSession? session, int seq)
    {
        if (_disposed || seq != _seq || session != _session)
            return;
        var trackChanged = state is not null && state.Title.Length > 0 && $"{state.Title}\n{state.Artist}" != _lastTrack;
        if (state is not null && state.Title.Length > 0)
            _lastTrack = $"{state.Title}\n{state.Artist}";
        State = state is { Title.Length: > 0 } ? state : null;
        Publish();
        if (trackChanged && State is { Playing: true } st && _host is { } host
            && host.Settings.EnableMedia && host.Settings.TrackChangeToast && !(host.Expanded))
        {
            host.Toast(new Toast
            {
                Id = "media-track",
                Glyph = "",
                Title = st.Title,
                Subtitle = st.Artist.Length > 0 ? st.Artist : st.AppName,
                Accent = st.Accent,
                Duration = TimeSpan.FromSeconds(3),
                Tab = "media",
            });
        }
        Changed?.Invoke();
    }

    /// <summary>Put the activity on the pill (or take it off) from the current state and settings.</summary>
    void Publish()
    {
        if (_host is not { } host)
            return;
        var st = State;
        if (st is null || !host.Settings.EnableMedia)
        {
            _pausedTimer.Stop();
            host.RemoveActivity(ActivityId);
            return;
        }
        if (st.Playing)
            _pausedTimer.Stop();
        else if (!host.HasActivity(ActivityId))
            return; // paused and already gone: do not bring it back
        else if (!_pausedTimer.IsEnabled)
            _pausedTimer.Start(); // a paused song stays a little, then leaves

        host.SetActivity(new LiveActivity
        {
            Id = ActivityId,
            Priority = 10,
            Accent = st.Accent,
            Glow = st.Playing,
            Center = st.Title,
            Left = () => (FrameworkElement?)CoverElement(st.Cover, 22, 6) ?? Ui.Icon("", 13),
            Right = () => Ui.Icon(st.Playing ? "" : "", 11, Ui.Brush(st.Accent, Colors.White)),
            Bubble = () => (FrameworkElement?)CoverElement(st.Cover, 20, 10) ?? Ui.Icon("", 12),
            Tab = "media",
        });
    }

    public static Border? CoverElement(ImageSource? cover, double size, double radius) => cover is null ? null : new Border
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(radius),
        Background = new ImageBrush(cover) { Stretch = Stretch.UniformToFill },
    };

    // ------------------------------------------------------------ commands ---

    public void PlayPause() => Command(s => s.TryTogglePlayPauseAsync());
    public void Next() => Command(s => s.TrySkipNextAsync());
    public void Previous() => Command(s => s.TrySkipPreviousAsync());
    public void SetShuffle(bool on) => Command(s => s.TryChangeShuffleActiveAsync(on));
    public void SetRepeat(MediaPlaybackAutoRepeatMode mode) => Command(s => s.TryChangeAutoRepeatModeAsync(mode));
    public void Seek(TimeSpan to) => Command(s => s.TryChangePlaybackPositionAsync(to.Ticks));

    /// <summary>Bring the player's window up.</summary>
    public void Raise()
    {
        var id = State?.AppId;
        if (string.IsNullOrEmpty(id))
            return;
        try
        {
            if (id.Contains('!'))
            {
                // a Store app: shell:AppsFolder starts or focuses it
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{id}") { UseShellExecute = true });
                return;
            }
            var name = Path.GetFileNameWithoutExtension(id);
            var proc = System.Diagnostics.Process.GetProcessesByName(name).FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero);
            if (proc is not null)
                Native.SetForegroundWindow(proc.MainWindowHandle);
        }
        catch (Exception e)
        {
            Log.Error("media raise", e);
        }
    }

    void Command(Func<GsmtcSession, Windows.Foundation.IAsyncOperation<bool>> op)
    {
        var s = _session;
        if (s is null)
            return;
        _ = Run();

        async Task Run()
        {
            try
            {
                await op(s);
            }
            catch (Exception e)
            {
                Log.Error("media command", e);
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _pausedTimer.Stop();
        try
        {
            Follow(null);
        }
        catch (Exception e)
        {
            Log.Error("media dispose", e);
        }
    }
}

// SPDX-License-Identifier: GPL-3.0-or-later
// Downloads: the user's Downloads folder is watched. While a browser writes
// its temporary file (*.crdownload, *.part…) the pill shows the download and
// how much has arrived; when the file takes its final name, "Download
// concluído" with "Abrir" and "Mostrar na pasta".
//
// FileSystemWatcher raises its events on the thread pool: they only mark the
// folder as touched and wake a one-second timer on the UI thread. The timer
// reads the sizes off the UI thread and stops as soon as nothing is
// downloading, so an idle island does no periodic work at all.

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Island.App.Tabs;
using Island.Core;

namespace Island.App.Services;

public sealed class DownloadService : IIslandService
{
    const string ActivityId = "download";
    const string Green = "#30d158";
    const string Blue = "#0a84ff";
    const string Glyph = ""; // Download
    static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);
    // a browser that stops writing (paused, crashed) loses its activity
    static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(90);

    readonly DownloadTracker _tracker = new();
    readonly DispatcherTimer _timer = new() { Interval = Tick };
    IIslandHost? _host;
    FileSystemWatcher? _watcher;
    string? _folder;
    bool _sampling;
    bool _disposed;

    /// <summary>Downloads in progress, newest first (UI thread).</summary>
    public IReadOnlyList<DownloadProgress> Active => _tracker.Active;

    public void Start(IIslandHost host)
    {
        _host = host;
        _timer.Tick += (_, _) => Sample();
        host.Store.Changed += _ => host.Dispatcher.BeginInvoke(Apply);
        HomeTab.Sections.Add(HomeSection);
        Apply();
    }

    bool Watching(IslandSettings s) => s.EnableDownloads;

    /// <summary>Start or stop watching to match the settings.</summary>
    void Apply()
    {
        if (_disposed || _host is not { } host)
            return;
        if (Watching(host.Settings))
        {
            if (_watcher is null)
                Watch();
            Publish();
        }
        else
        {
            Unwatch();
        }
    }

    void Watch()
    {
        try
        {
            _folder = Native.DownloadsFolder();
            if (!Directory.Exists(_folder))
            {
                Log.Info($"downloads: no folder {_folder}");
                return;
            }
            var w = new FileSystemWatcher(_folder)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                InternalBufferSize = 16 * 1024,
            };
            w.Created += (_, e) => OnTouched(e.FullPath);
            w.Changed += (_, e) => OnTouched(e.FullPath);
            w.Deleted += (_, e) => Post(() => Gone(e.FullPath));
            w.Renamed += (_, e) => Post(() => Renamed(e.OldFullPath, e.FullPath));
            w.Error += (_, e) => Log.Error("downloads watcher", e.GetException());
            w.EnableRaisingEvents = true;
            _watcher = w;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Log.Error("downloads watch", e);
            _watcher = null;
        }
    }

    void Unwatch()
    {
        _watcher?.Dispose();
        _watcher = null;
        _timer.Stop();
        _tracker.Clear();
        _host?.RemoveActivity(ActivityId);
    }

    void Post(Action a) => _host?.Dispatcher.BeginInvoke(() =>
    {
        if (!_disposed && _watcher is not null)
            a();
    });

    // the watcher's thread: a temporary file was written; the timer measures it
    void OnTouched(string path)
    {
        if (!DownloadNames.IsPartial(Path.GetFileName(path)))
            return;
        Post(() =>
        {
            if (_tracker.Seen(path, null, DateTimeOffset.Now))
                Publish();
            if (!_timer.IsEnabled)
            {
                _timer.Start();
                Sample();
            }
        });
    }

    void Gone(string path)
    {
        if (_tracker.Gone(path))
            Publish();
    }

    void Renamed(string oldPath, string newPath)
    {
        var finished = _tracker.Renamed(oldPath, newPath);
        Publish();
        if (finished is not null)
            Finished(Path.Combine(Path.GetDirectoryName(newPath) ?? _folder ?? "", finished));
        else if (DownloadNames.IsPartial(Path.GetFileName(newPath)))
            OnTouched(newPath);
    }

    /// <summary>Read the sizes on the thread pool, then update the pill.</summary>
    void Sample()
    {
        if (_sampling)
            return;
        var paths = _tracker.Paths.ToList();
        if (paths.Count == 0)
        {
            _timer.Stop();
            return;
        }
        _sampling = true;
        _ = Task.Run(() =>
        {
            var sizes = paths.Select(p => (Path: p, Size: SizeOf(p))).ToList();
            _host?.Dispatcher.BeginInvoke(() =>
            {
                _sampling = false;
                if (_disposed)
                    return;
                var now = DateTimeOffset.Now;
                foreach (var (p, size) in sizes)
                {
                    if (size is { } n)
                        _tracker.Seen(p, n, now);
                    else
                        _tracker.Gone(p); // vanished between events
                }
                _tracker.Prune(now, StallTimeout);
                if (_tracker.Count == 0)
                    _timer.Stop();
                Publish();
            });
        });
    }

    static long? SizeOf(string path)
    {
        try
        {
            var f = new FileInfo(path);
            return f.Exists ? f.Length : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    void Publish()
    {
        if (_host is not { } host)
            return;
        var active = _tracker.Active;
        if (active.Count == 0 || !Watching(host.Settings))
        {
            host.RemoveActivity(ActivityId);
            return;
        }
        var first = active[0];
        var right = active.Count > 1
            ? L.N("{n} download", "{n} downloads", active.Count)
            : Format.Bytes(first.Bytes);
        host.SetActivity(new LiveActivity
        {
            Id = ActivityId,
            Priority = Priorities.Download,
            Accent = Blue,
            Center = active.Count > 1 ? null : first.Name,
            Left = () => Ui.Icon(Glyph, 14, Ui.Brush(Blue)),
            Right = () => Ui.Text(right, 12, FontWeights.SemiBold, Ui.FgDim, trim: false),
            Bubble = () => Ui.Icon(Glyph, 12, Ui.Brush(Blue)),
            OnClick = () => OpenFolder(_folder),
        });
    }

    /// <summary>"Baixando" rows for Início.</summary>
    FrameworkElement? HomeSection(IIslandHost host)
    {
        var active = _tracker.Active;
        if (active.Count == 0 || !Watching(host.Settings))
            return null;
        var col = Ui.Column(4);
        foreach (var d in active.Take(3))
        {
            var detail = d.BytesPerSecond > 0
                ? L.F("{size} · {speed}/s", ("size", Format.Bytes(d.Bytes)), ("speed", Format.Bytes((long)d.BytesPerSecond)))
                : Format.Bytes(d.Bytes);
            var row = Ui.Row(8, Ui.Icon(Glyph, 13, Ui.Brush(Blue)), Ui.Text(L.F("Baixando {name}", ("name", d.Name)), 12.5), Ui.Text(detail, 12, fg: Ui.FgDim, trim: false));
            col.Children.Add(row);
        }
        return col;
    }

    void Finished(string path)
    {
        if (_host is not { } host || !host.Settings.DownloadFinishedToast)
            return;
        host.Toast(new Toast
        {
            Id = "download-" + path,
            Glyph = Glyph,
            Title = L.T("Download concluído"),
            Subtitle = Path.GetFileName(path),
            Accent = Green,
            Duration = TimeSpan.FromSeconds(8),
            OnActivate = () => Open(path),
            Actions =
            [
                new ToastAction(L.T("Abrir"), () => Open(path), Primary: true),
                new ToastAction(L.T("Mostrar na pasta"), () => ShowInFolder(path)),
            ],
        });
    }

    static void Open(string path) => Launch(new ProcessStartInfo(path) { UseShellExecute = true });

    static void OpenFolder(string? folder)
    {
        if (!string.IsNullOrEmpty(folder))
            Launch(new ProcessStartInfo(folder) { UseShellExecute = true });
    }

    /// <summary>Explorer with the file selected.</summary>
    static void ShowInFolder(string path) => Launch(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""));

    static void Launch(ProcessStartInfo info)
    {
        try
        {
            Process.Start(info)?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Log.Error("downloads open", e);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        HomeTab.Sections.Remove(HomeSection);
        _watcher?.Dispose();
        _watcher = null;
        _timer.Stop();
    }
}

// SPDX-License-Identifier: GPL-3.0-or-later
// Next meeting: from MeetingLeadMinutes before a calendar event the island
// shows "Daily em 5 min"; one minute before, a toast with "Entrar" (when the
// event carries a Meet/Teams/Zoom link) or "Abrir agenda".
//
// Events come from the Windows appointment store (the Calendar/Outlook
// calendars synced on this PC), read only. Windows may refuse the store to a
// desktop app without package identity: then the feature stays quiet, the
// reason goes to the log, and the microphone/camera indicator still works.
// Nothing polls: a timer wakes up when the next event enters the lead time
// (every 15 s only while one is on the pill), and calendar edits re-read.

using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Island.App.Tabs;
using Island.Core;
using Windows.ApplicationModel.Appointments;

namespace Island.App.Services;

public enum CalendarAccess { Unknown, Granted, Unavailable }

public sealed class MeetingService : IIslandService
{
    const string ActivityId = "meeting";
    const string CalendarGlyph = "";
    const string VideoGlyph = "";
    static readonly TimeSpan Tick = TimeSpan.FromSeconds(15);
    static readonly TimeSpan MaxSleep = TimeSpan.FromMinutes(15);
    static readonly TimeSpan ChangeDebounce = TimeSpan.FromSeconds(2);

    readonly DispatcherTimer _timer = new();
    readonly HashSet<string> _toasted = new();
    IIslandHost? _host;
    Task<AppointmentStore?>? _storeTask;
    string _shownKey = "";
    int _seq;
    bool _disposed;

    /// <summary>Whether Windows let the island read the calendar.</summary>
    public CalendarAccess Access { get; private set; }

    /// <summary>The event on the pill, if any (UI thread).</summary>
    public MeetingEvent? Current { get; private set; }

    public void Start(IIslandHost host)
    {
        _host = host;
        _timer.Tick += (_, _) => Resync();
        host.Store.Changed += _ => host.Dispatcher.BeginInvoke(Resync);
        HomeTab.Sections.Add(HomeSection);
        Resync();
    }

    void Resync() => _ = SyncAsync();

    async Task SyncAsync()
    {
        if (_disposed || _host is not { } host)
            return;
        var seq = ++_seq; // a newer sync wins over a slow one
        _timer.Stop();
        if (!host.Settings.EnableMeetings)
        {
            Show(null, DateTimeOffset.Now);
            return;
        }
        var store = await GetStoreAsync();
        if (store is null || seq != _seq || _disposed)
        {
            if (store is null)
                Show(null, DateTimeOffset.Now);
            return;
        }
        var now = DateTimeOffset.Now;
        var events = await ReadAsync(store, now);
        if (seq != _seq || _disposed || !host.Settings.EnableMeetings)
            return;
        now = DateTimeOffset.Now;
        var lead = Math.Clamp(host.Settings.MeetingLeadMinutes, 1, 60);
        var ev = Meetings.Upcoming(events, now, lead);
        _toasted.IntersectWith(events.Select(e => e.Id)); // forget events that left the window
        Show(ev, now);
        _timer.Interval = Meetings.NextWake(events, now, lead, ev is not null, Tick, MaxSleep);
        _timer.Start();
    }

    /// <summary>The appointment store, asked for once; null when Windows refuses it.</summary>
    Task<AppointmentStore?> GetStoreAsync() => _storeTask ??= RequestStoreAsync();

    async Task<AppointmentStore?> RequestStoreAsync()
    {
        try
        {
            var store = await AppointmentManager.RequestStoreAsync(AppointmentStoreAccessType.AllCalendarsReadOnly);
            if (store is null)
            {
                Access = CalendarAccess.Unavailable;
                Log.Info("meetings: no appointment store");
                return null;
            }
            try
            {
                // calendar edits re-read the events (debounced: sync sends bursts)
                store.ChangeTracker.Enable();
                store.StoreChanged += (_, _) => _host?.Dispatcher.BeginInvoke(() =>
                {
                    if (_disposed)
                        return;
                    _timer.Stop();
                    _timer.Interval = ChangeDebounce;
                    _timer.Start();
                });
            }
            catch (Exception e)
            {
                Log.Error("meetings: change tracking", e); // still re-read on the timer
            }
            Access = CalendarAccess.Granted;
            return store;
        }
        catch (Exception e)
        {
            // usually "access denied": the appointments capability needs package identity
            Access = CalendarAccess.Unavailable;
            Log.Error("meetings: calendar unavailable", e);
            return null;
        }
    }

    static async Task<IReadOnlyList<MeetingEvent>> ReadAsync(AppointmentStore store, DateTimeOffset now)
    {
        try
        {
            var options = new FindAppointmentsOptions { MaxCount = 50 };
            foreach (var p in new[]
            {
                AppointmentProperties.Subject, AppointmentProperties.StartTime, AppointmentProperties.Duration,
                AppointmentProperties.AllDay, AppointmentProperties.Location, AppointmentProperties.Details,
                AppointmentProperties.OnlineMeetingLink, AppointmentProperties.IsCanceledMeeting,
            })
            {
                options.FetchProperties.Add(p);
            }
            var found = await store.FindAppointmentsAsync(now.AddMinutes(-2), TimeSpan.FromHours(24), options);
            var list = new List<MeetingEvent>();
            foreach (var a in found)
            {
                if (a.AllDay || a.IsCanceledMeeting)
                    continue;
                var link = Meetings.FindLink(a.OnlineMeetingLink, a.Subject, a.Location, a.Details);
                if (link is null && Uri.TryCreate(a.OnlineMeetingLink, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps)
                    link = u.AbsoluteUri;
                list.Add(new MeetingEvent($"{a.LocalId}|{a.StartTime.ToUnixTimeSeconds()}", a.Subject ?? "", a.StartTime, a.StartTime + a.Duration, a.Location, null, link));
            }
            return list;
        }
        catch (Exception e)
        {
            Log.Error("meetings: read", e);
            return [];
        }
    }

    void Show(MeetingEvent? ev, DateTimeOffset now)
    {
        if (_host is not { } host)
            return;
        if (ev is null)
        {
            Current = null;
            _shownKey = "";
            host.RemoveActivity(ActivityId);
            return;
        }
        Current = ev;
        var minutes = Meetings.MinutesUntil(ev.Start, now);
        var text = Meetings.Text(ev.Summary, minutes);
        var key = $"{ev.Id}|{text}|{ev.Link}";
        if (key != _shownKey) // rebuilt only when something on it changes
        {
            _shownKey = key;
            var link = ev.Link;
            host.SetActivity(new LiveActivity
            {
                Id = ActivityId,
                Priority = minutes <= 1 ? Priorities.MeetingNow : Priorities.Meeting,
                Accent = Meetings.Accent,
                Center = text,
                Left = () => Ui.Icon(CalendarGlyph, 14, Ui.Brush(Meetings.Accent)),
                Right = link is null ? null : () => Ui.Icon(VideoGlyph, 13, Ui.Brush(Meetings.Accent)),
                Bubble = () => Ui.Icon(CalendarGlyph, 12, Ui.Brush(Meetings.Accent)),
                OnClick = () => Join(link),
            });
        }
        if (minutes <= 1 && host.Settings.MeetingToast && _toasted.Add(ev.Id))
            Announce(ev, text);
    }

    void Announce(MeetingEvent ev, string text)
    {
        var link = ev.Link;
        _host?.Toast(new Toast
        {
            Id = "meeting-" + ev.Id,
            Glyph = CalendarGlyph,
            Title = text,
            Subtitle = L.F("Começa às {time}", ("time", Format.Clock(ev.Start.LocalDateTime, _host.Settings.Clock24h))),
            Accent = Meetings.Accent,
            Duration = TimeSpan.FromSeconds(20),
            OnActivate = () => Join(link),
            Actions = link is not null
                ? [new ToastAction(L.T("Entrar"), () => Join(link), Primary: true)]
                : [new ToastAction(L.T("Abrir agenda"), OpenCalendar)],
        });
    }

    /// <summary>Into the call when there is a link, else the calendar.</summary>
    static void Join(string? link)
    {
        if (link is not null)
            Launch(link);
        else
            OpenCalendar();
    }

    static void OpenCalendar() => Launch("outlookcal:");

    static void Launch(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Error("meetings open", e);
        }
    }

    FrameworkElement? HomeSection(IIslandHost host)
    {
        if (Current is not { } ev || !host.Settings.EnableMeetings)
            return null;
        var text = Meetings.Text(ev.Summary, Meetings.MinutesUntil(ev.Start, DateTimeOffset.Now));
        return Ui.Row(8, Ui.Icon(CalendarGlyph, 13, Ui.Brush(Meetings.Accent)), Ui.Text(text, 12.5));
    }

    public void Dispose()
    {
        _disposed = true;
        HomeTab.Sections.Remove(HomeSection);
        _timer.Stop();
    }
}

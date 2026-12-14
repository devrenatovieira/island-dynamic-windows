// SPDX-License-Identifier: GPL-3.0-or-later
// Other apps' notifications on the island: Windows' notification list
// (UserNotificationListener) is mirrored into a history for the Notificações
// tab, and each new one pops up as a banner unless its app is muted, Do not
// disturb is on or banners are off.
//
// Windows only hands that list to apps with package identity (MSIX) whose user
// allowed "Notification access". An unpackaged copy of the island usually gets
// an exception or a denial: the service then reports why in Access, the tab
// explains it, and the rest of the island carries on.

using System.Windows.Threading;
using Island.Core;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace Island.App.Services;

public enum NotificationAccess
{
    /// <summary>Still asking Windows.</summary>
    Checking,
    Allowed,
    /// <summary>The user turned notification access off for the island.</summary>
    Denied,
    /// <summary>Windows will not give the list to this copy (no package identity, old build).</summary>
    Unsupported,
    /// <summary>The feature is switched off in Personalizar Ilha.</summary>
    Off,
}

public sealed class NotificationsService : IIslandService
{
    const string Glyph = "";

    readonly NotificationHistory _history = new();
    IIslandHost? _host;
    UserNotificationListener? _listener;
    CancellationTokenSource? _loop;
    bool _pushed;
    bool _running;
    int _interval;
    bool _reading;
    bool _disposed;

    /// <summary>Raised on the UI thread after <see cref="Items"/> or <see cref="Access"/> change.</summary>
    public event Action? Changed;

    public NotificationAccess Access { get; private set; } = NotificationAccess.Checking;

    /// <summary>Newest first.</summary>
    public IReadOnlyList<NotificationItem> Items => _history.Items;

    public void Start(IIslandHost host)
    {
        _host = host;
        host.Store.Changed += _ => host.Dispatcher.BeginInvoke(Follow);
        Follow();
    }

    /// <summary>Start or stop with the switch; a new interval restarts the polling.</summary>
    void Follow()
    {
        if (_host is null || _disposed)
            return;
        var s = _host.Settings;
        if (!s.EnableNotifications)
        {
            if (_running)
                Stop();
            else if (Access != NotificationAccess.Off)
                SetAccess(NotificationAccess.Off);
            return;
        }
        if (!_running)
        {
            _running = true;
            _interval = s.NotificationPollSeconds;
            _ = BeginAsync();
        }
        else if (_interval != s.NotificationPollSeconds && Access == NotificationAccess.Allowed && !_pushed)
        {
            _interval = s.NotificationPollSeconds;
            StartPolling();
        }
    }

    async Task BeginAsync()
    {
        SetAccess(NotificationAccess.Checking);
        try
        {
            _listener = UserNotificationListener.Current;
            var status = _listener.GetAccessStatus();
            if (status == UserNotificationListenerAccessStatus.Unspecified)
                status = await _listener.RequestAccessAsync(); // shows Windows' consent prompt once; we are on the UI thread
            if (!_running || _disposed)
                return;
            if (status != UserNotificationListenerAccessStatus.Allowed)
            {
                Log.Info($"notification access: {status}");
                SetAccess(NotificationAccess.Denied);
                return;
            }
        }
        catch (Exception e)
        {
            // typical for an unpackaged app: no package identity, no listener
            Log.Error("notification listener unavailable", e);
            _listener = null;
            if (_running)
                SetAccess(e is UnauthorizedAccessException ? NotificationAccess.Denied : NotificationAccess.Unsupported);
            return;
        }

        SetAccess(NotificationAccess.Allowed);
        try
        {
            // Windows pushes changes only to some processes; everyone else polls
            _listener.NotificationChanged += OnNotificationChanged;
            _pushed = true;
        }
        catch (Exception e)
        {
            Log.Info($"notification changes are not pushed ({e.GetType().Name}); polling");
            _pushed = false;
        }
        await ReadAsync();
        if (!_pushed && _running)
            StartPolling();
    }

    void OnNotificationChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args) =>
        _host?.Dispatcher.BeginInvoke(() => _ = ReadAsync());

    void StartPolling()
    {
        _loop?.Cancel();
        _loop?.Dispose();
        _loop = new CancellationTokenSource();
        var token = _loop.Token;
        var every = NotificationPolicy.PollInterval(_interval);
        _ = PollAsync(every, token);
    }

    async Task PollAsync(TimeSpan every, CancellationToken token)
    {
        using var timer = new PeriodicTimer(every);
        try
        {
            while (await timer.WaitForNextTickAsync(token))
                await (_host?.Dispatcher.InvokeAsync(ReadAsync).Task.Unwrap() ?? Task.CompletedTask);
        }
        catch (OperationCanceledException)
        {
            // stopped
        }
    }

    /// <summary>Read Windows' list and apply the difference. Runs on the UI thread; the WinRT call is awaited, not blocked on.</summary>
    async Task ReadAsync()
    {
        if (_listener is null || !_running || _reading)
            return;
        _reading = true;
        try
        {
            var list = await _listener.GetNotificationsAsync(NotificationKinds.Toast);
            if (!_running || _disposed)
                return;
            var items = new List<NotificationItem>(list.Count);
            foreach (var n in list)
            {
                if (ToItem(n) is { } item)
                    items.Add(item);
            }
            Apply(_history.Sync(items));
        }
        catch (Exception e)
        {
            // access withdrawn while running, or the notification platform restarted
            Log.Error("reading notifications", e);
            if (e is UnauthorizedAccessException)
            {
                StopReading();
                SetAccess(NotificationAccess.Denied);
            }
        }
        finally
        {
            _reading = false;
        }
    }

    static NotificationItem? ToItem(UserNotification n)
    {
        try
        {
            string app;
            try
            {
                app = n.AppInfo?.DisplayInfo?.DisplayName ?? "";
            }
            catch (Exception)
            {
                app = ""; // some apps have no display info
            }
            var texts = n.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric)?.GetTextElements()
                .Select(t => NotificationPolicy.OneLine(t.Text))
                .Where(t => t.Length > 0)
                .ToList() ?? [];
            var title = texts.FirstOrDefault() ?? (app.Length > 0 ? app : L.T("Notificação"));
            var body = string.Join(" ", texts.Skip(1));
            return new NotificationItem(n.Id, app, title, body, n.CreationTime);
        }
        catch (Exception e)
        {
            Log.Error("notification content", e);
            return null;
        }
    }

    void Apply(NotificationDiff diff)
    {
        if (diff.Empty || _host is null)
            return;
        foreach (var gone in diff.Removed)
            _host.WithdrawToast(gone.ToastId); // withdrawn by the app: take it off the island too
        var s = _host.Settings;
        foreach (var item in diff.Added.Reverse())
        {
            RememberApp(item.App);
            var kind = NotificationPolicy.Banner(s.EnableNotifications, s.NotificationBanners, s.DoNotDisturb, AppRules.For(s.NotificationRules, item.App));
            if (kind == BannerKind.None)
                continue;
            _host.Toast(new Toast
            {
                Id = item.ToastId,
                Kind = ToastKind.Banner,
                Glyph = Glyph,
                Title = item.Title,
                Subtitle = item.Subtitle,
                Duration = TimeSpan.FromSeconds(5),
                Sticky = kind == BannerKind.Sticky,
                Tab = "notifications",
            });
        }
        Changed?.Invoke();
    }

    /// <summary>Written only for a new app: a busy chat must not hit the disk on every message.</summary>
    void RememberApp(string app)
    {
        if (_host is null || app.Length == 0 || _host.Settings.NotificationSeenApps.Contains(app))
            return;
        _host.Store.Update(s => s.NotificationSeenApps = AppRules.Remember(s.NotificationSeenApps, app));
    }

    public void MarkRead() => _history.MarkRead();

    /// <summary>Ask Windows again (the user may have allowed access in Settings since).</summary>
    public void Retry()
    {
        if (_running && Access == NotificationAccess.Denied)
            _ = BeginAsync();
    }

    /// <summary>Dismiss one: off the island and out of Windows' notification center.</summary>
    public void Dismiss(NotificationItem item)
    {
        _host?.WithdrawToast(item.ToastId);
        try
        {
            _listener?.RemoveNotification(item.Id);
        }
        catch (Exception e)
        {
            Log.Error("dismiss notification", e);
        }
        if (_history.Remove(item.Id))
            Changed?.Invoke();
    }

    public void ClearAll()
    {
        foreach (var item in _history.Items)
            _host?.WithdrawToast(item.ToastId);
        try
        {
            _listener?.ClearNotifications();
        }
        catch (Exception e)
        {
            Log.Error("clear notifications", e);
        }
        _history.Clear();
        Changed?.Invoke();
    }

    void SetAccess(NotificationAccess access)
    {
        Access = access;
        Changed?.Invoke();
    }

    void StopReading()
    {
        _loop?.Cancel();
        _loop?.Dispose();
        _loop = null;
        if (_listener is not null && _pushed)
        {
            try
            {
                _listener.NotificationChanged -= OnNotificationChanged;
            }
            catch (Exception e)
            {
                Log.Error("notification listener", e);
            }
        }
        _pushed = false;
    }

    void Stop()
    {
        _running = false;
        StopReading();
        _listener = null;
        foreach (var item in _history.Items)
            _host?.WithdrawToast(item.ToastId);
        _history.Reset();
        SetAccess(NotificationAccess.Off);
    }

    public void Dispose()
    {
        _disposed = true;
        _running = false;
        StopReading();
    }
}

// SPDX-License-Identifier: GPL-3.0-or-later
// Live activities (music, a timer, an AI agent at work…). The highest priority
// one owns the pill; the runner-up becomes the satellite bubble beside it.

namespace Island.Core;

public interface IActivity
{
    string Id { get; }
    int Priority { get; }
}

public static class Priorities
{
    public const int AiIdle = 5;      // just the AI icon: anything else goes first
    public const int Download = 30;
    public const int Media = 40;
    public const int AiBusy = 45;
    public const int Timer = 50;
    public const int Meeting = 50;
    public const int AiDone = 55;
    public const int Recording = 60;
    public const int Call = 65;
    public const int AiWaiting = 70;
    public const int MeetingNow = 75; // a minute to go: above everything
}

public sealed class ActivityBoard<T> where T : class, IActivity
{
    readonly Dictionary<string, T> _items = new();
    // insertion order breaks priority ties: the older activity keeps the pill
    readonly List<string> _order = new();

    public event Action? Changed;

    public int Count => _items.Count;

    public IEnumerable<T> All => _order.Select(id => _items[id]);

    public bool Contains(string id) => _items.ContainsKey(id);

    public T? Get(string id) => _items.GetValueOrDefault(id);

    /// <summary>Register or replace an activity.</summary>
    public void Set(T activity)
    {
        if (!_items.ContainsKey(activity.Id))
            _order.Add(activity.Id);
        _items[activity.Id] = activity;
        Changed?.Invoke();
    }

    public bool Remove(string id)
    {
        if (!_items.Remove(id))
            return false;
        _order.Remove(id);
        Changed?.Invoke();
        return true;
    }

    /// <summary>The activity on the pill.</summary>
    public T? Top => Ranked().FirstOrDefault();

    /// <summary>The satellite bubble: the second activity, if any.</summary>
    public T? Second => Ranked().Skip(1).FirstOrDefault();

    IEnumerable<T> Ranked() =>
        _order.Select((id, i) => (item: _items[id], i))
            .OrderByDescending(x => x.item.Priority)
            .ThenBy(x => x.i)
            .Select(x => x.item);
}

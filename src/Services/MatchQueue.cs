namespace Sws2Cs2Match.Services;

internal sealed record Runner(int Slot, ulong Session, ulong SteamId, bool Bot, string Name);

internal sealed class MatchQueue
{
    public bool Locked { get; set; }
    public MatchRules Rules { get; set; }
    public int Version { get; private set; }
    public bool Contains(Runner runner) => _entries.Any(e => e.Slot == runner.Slot &&
        e.Session == runner.Session && e.SteamId == runner.SteamId && e.Bot == runner.Bot);

    public const int PageSize = 5;
    private readonly List<Runner> _entries = [];
    public IReadOnlyList<Runner> Entries => _entries;
    public int Pages => Math.Max(1, (_entries.Count + PageSize - 1) / PageSize);

    public bool Registered(int slot, ulong session, ulong steamId, bool bot) =>
        _entries.Any(e => e.Slot == slot && e.Session == session && e.Bot == bot &&
            (bot || (steamId != 0 && e.SteamId == steamId)));

    public bool Join(Runner player, out int position)
    {
        int existing = _entries.FindIndex(e => (e.Slot == player.Slot && e.Session == player.Session) ||
            (!player.Bot && !e.Bot && player.SteamId == e.SteamId));
        if (existing >= 0)
        {
            position = existing + 1;
            return false;
        }

        if (Locked) { position = 0; return false; }
        Remove(player.Slot);
        Version++;
        _entries.Add(player);
        position = _entries.Count;
        return true;
    }

    public void Remove(int slot)
    {
        if (_entries.RemoveAll(e => e.Slot == slot) != 0) Version++;
    }

    public void Rename(int index, string name) => _entries[index] = _entries[index] with { Name = name };
}

internal sealed class QueueCursor(ulong session, bool results = false)
{
    public ulong Session { get; } = session;
    public int Page { get; private set; }
    public bool Dismissed { get; private set; }
    private long? _pressedAt;

    public bool Interactive(int pages) => !Dismissed && (results || pages > 1);

    public void SetKey(bool down, long now)
    {
        if (down) _pressedAt ??= now;
        else _pressedAt = null;
    }

    public bool Refresh(int pages, bool hidden, long now)
    {
        Page = Math.Min(Page, pages - 1);
        if (hidden || !Interactive(pages)) _pressedAt = null;
        return _pressedAt is long start && now - start >= 200;
    }

    public void Click(string button, int pages, long now)
    {
        if (!Refresh(pages, false, now)) return;
        if (button == "sw_close" && results)
        {
            Dismissed = true;
            _pressedAt = null;
            return;
        }
        Navigate(button, pages);
    }

    // The admin rail already verified the hold, session and source entity.
    public void Navigate(string button, int pages)
    {
        int delta = button switch { "sw_prev" => -1, "sw_next" => 1, _ => 0 };
        Page = Math.Clamp(Page + delta, 0, pages - 1);
    }
}

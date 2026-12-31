namespace Sws2Cs2Match.Services;

internal sealed record Runner(int Slot, ulong Session, ulong SteamId, bool Bot, string Name);

internal sealed class MatchQueue
{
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

        Remove(player.Slot);
        _entries.Add(player);
        position = _entries.Count;
        return true;
    }

    public void Remove(int slot) => _entries.RemoveAll(e => e.Slot == slot);

    public void Rename(int index, string name) => _entries[index] = _entries[index] with { Name = name };
}

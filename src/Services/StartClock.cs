namespace Sws2Cs2Match.Services;

internal enum StartPhase { Gathering, Countdown, Go, Cancelled }

internal sealed class StartClock(long nowMs)
{
    public const int Duration = 10;
    private long _deadline = nowMs + 5000;
    private long? _started;
    public int Seconds { get; private set; } = Duration;

    public StartPhase Update(long now, int ready, int registered)
    {
        if (registered == 0) return StartPhase.Cancelled;
        if (ready != registered)
        {
            if (_started.HasValue)
            {
                _started = null;
                _deadline = now + 5000;
            }
            return now >= _deadline ? StartPhase.Cancelled : StartPhase.Gathering;
        }

        _started ??= now;
        Seconds = Remaining(now - _started.Value);
        return Seconds == 0 ? StartPhase.Go : StartPhase.Countdown;
    }


    public static int Remaining(long elapsedMs) =>
        Duration - (int)(Math.Clamp(elapsedMs, 0, Duration * 1000) / 1000);

    public static string Message(int seconds)
    {
        if (seconds == 0)
        {
            return "<font class='fontSize-xxl' color='#65FFAB'><b>GO! 比赛开始</b></font>";
        }

        string color = seconds <= 3 ? "#FF5252" : "#FFD66B";
        return $"<font color='#FFFFFF'>比赛即将开始</font><br><font class='fontSize-xxl' color='{color}'><b>{seconds}</b></font>";
    }
}

internal sealed class StartSignals
{
    private readonly Dictionary<int, (ulong Session, int Tick, uint Zone)> _leaves = [];

    // MurmurHash2LowerCase("Buttons.snd9", 0x53524332), CS2KZ v0.0.205.
    public static bool IsStart(uint hash, int source, int guid, int seed) =>
        hash == 0x6e514f76 && source == -1 && guid == seed;

    public void Leave(int slot, ulong session, int tick, uint zone) => _leaves[slot] = (session, tick, zone);

    public uint? Take(int slot, ulong session, int tick) =>
        _leaves.Remove(slot, out var last) && last.Session == session && last.Tick == tick ? last.Zone : null;

    public void Forget(int slot) => _leaves.Remove(slot);
    public void Clear() => _leaves.Clear();
}

internal static class StartFilter
{
    // Accept only the ABI declared by official CS2KZ v0.0.205.
    public static int? Index(string data, bool windows)
    {
        var block = System.Text.RegularExpressions.Regex.Match(data,
            @"""PassesTriggerFilters""\s*\{(?<fields>[^{}]*)\}");
        var fields = block.Groups["fields"].Value;
        var platform = windows ? "windows" : "linux";
        int expected = windows ? 271 : 272;
        return System.Text.RegularExpressions.Regex.IsMatch(fields, $@"""{platform}""\s*""{expected}""")
            ? expected : null;
    }
}

internal sealed class StartBlocks
{
    private readonly Dictionary<(nint Zone, nint Pawn), int> _pairs = [];
    private readonly HashSet<int> _reported = [];
    private readonly List<int> _pending = [];

    public void Add(int slot, nint zone, nint pawn) => _pairs[(zone, pawn)] = slot;

    public bool Deny(nint zone, nint pawn)
    {
        if (!_pairs.TryGetValue((zone, pawn), out int slot)) return false;
        if (_reported.Add(slot)) _pending.Add(slot);
        return true;
    }

    public IEnumerable<int> Drain()
    {
        foreach (int slot in _pending) yield return slot;
        _pending.Clear();
    }

    public void Forget(int slot)
    {
        foreach (var pair in _pairs.Where(p => p.Value == slot).ToArray()) _pairs.Remove(pair.Key);
        _reported.Remove(slot);
        _pending.Remove(slot);
    }

    public void Clear()
    {
        _pairs.Clear();
        _reported.Clear();
        _pending.Clear();
    }
}

using System.Runtime.InteropServices;

namespace Sws2Cs2Match.Services;

internal sealed record Standing(Runner Player, int? Rank, int? Milliseconds)
{
    public string Time => Milliseconds is int ms
        ? $"{ms / 60000:00}:{ms / 1000 % 60:00}.{ms % 1000:000}" : "未完赛";
}

internal sealed class MatchResults(IEnumerable<Runner> starters)
{
    private readonly Dictionary<Runner, int?> _times = starters.ToDictionary(p => p, _ => (int?)null);
    public bool Complete => _times.Count > 0 && _times.Values.All(t => t.HasValue);

    public void Record(Runner runner, int ms)
    {
        if (ms > 0 && _times.TryGetValue(runner, out var previous) && previous == null)
            _times[runner] = ms;
    }

    public void Remove(Runner runner) => _times.Remove(runner);

    public Standing[] Rank()
    {
        int place = 0, index = 0;
        int? previous = null;
        return _times.OrderBy(pair => pair.Value ?? int.MaxValue).Select(pair =>
        {
            ++index;
            if (previous != pair.Value) place = index;
            previous = pair.Value;
            return new Standing(pair.Key, pair.Value.HasValue ? place : null, pair.Value);
        }).ToArray();
    }
}

// Poll on the game thread. No managed delegate survives a Swiftly hot reload.
internal sealed class MatchTimer : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Begin();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Read(int slot, ulong steamId);
    private readonly nint _library;
    private readonly Begin _begin;
    private readonly Read _read;

    public MatchTimer(string game)
    {
        _library = NativeLibrary.Load(Path.Combine(game, "addons", "sws2-matchtimer", "matchtimer.so"));
        try
        {
            _begin = Marshal.GetDelegateForFunctionPointer<Begin>(NativeLibrary.GetExport(_library, "match_begin"));
            _read = Marshal.GetDelegateForFunctionPointer<Read>(NativeLibrary.GetExport(_library, "match_read"));
            Reset();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Reset()
    {
        if (_begin() != 1) throw new InvalidOperationException("SWS2 Match Timer / ICS2KZ002 未加载");
    }
    public int Time(Runner runner) => _read(runner.Slot, runner.Bot ? 0 : runner.SteamId);
    public void Dispose() => NativeLibrary.Free(_library);
}

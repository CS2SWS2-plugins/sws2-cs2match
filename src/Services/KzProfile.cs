using System.Globalization;
using System.Text.Json;

namespace Sws2Cs2Match.Services;

internal sealed record KzProfile(string Ckz, string Vnl)
{
    internal const string Unknown = "没有查询到";
    public static readonly KzProfile Loading = new("查询中", "查询中");
    public static readonly KzProfile Failed = new(Unknown, Unknown);
    public static readonly KzProfile Bot = new("—", "—");
    public bool Incomplete => Ckz.Contains(Unknown) || Vnl.Contains(Unknown);

    private static string Score(JsonElement player, string field) =>
        player.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetDouble(out var rating) && double.IsFinite(rating) && rating >= 0
            ? Math.Floor(rating).ToString("N0", CultureInfo.InvariantCulture) + "分" : Unknown;

    internal static void CheckPlayer(JsonElement player, ulong id)
    {
        uint account = (uint)id;
        string? returned = player.GetProperty("id").GetString();
        if (returned != $"STEAM_1:{account % 2}:{account / 2}" && returned != id.ToString(CultureInfo.InvariantCulture))
            throw new InvalidDataException("CS2KZ returned a different account.");
    }

    private static async Task<JsonDocument> Get(HttpClient http, string route, CancellationToken token)
    {
        var bytes = await http.GetByteArrayAsync("https://api.cs2kz.org/" + route, token).ConfigureAwait(false);
        return JsonDocument.Parse(bytes);
    }

    // Resolve the exact map once per queue. An unknown map must never look like a zero-run map.
    public static async Task<int> Map(HttpClient http, string path, CancellationToken token)
    {
        string name = path.Replace('\\', '/').Split('/')[^1];
        if (name.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        if (name.Length == 0 || name is "." or "..") throw new InvalidDataException("Missing map name.");
        using var json = await Get(http, $"maps/{Uri.EscapeDataString(name)}", token).ConfigureAwait(false);
        var map = json.RootElement;
        if (!string.Equals(map.GetProperty("name").GetString(), name, StringComparison.OrdinalIgnoreCase) ||
            map.GetProperty("state").GetString() != "approved" ||
            !map.GetProperty("courses").EnumerateArray().Any(c => c.GetProperty("name").GetString() == "Main"))
            throw new InvalidDataException($"CS2KZ 未确认地图 {name} 的主线。");
        return map.GetProperty("id").GetInt32();
    }

    private static async Task<KzProfile> Scores(HttpClient http, ulong id, CancellationToken token)
    {
        using var json = await Get(http, $"players/{id}", token).ConfigureAwait(false);
        var player = json.RootElement;
        CheckPlayer(player, id);
        return new(Score(player, "ckz_rating"), Score(player, "vnl_rating"));
    }

    private static async Task<string> Best(HttpClient http, ulong id, int map, string mode, CancellationToken token)
    {
        if (map <= 0) return Unknown;
        var route = $"records?player={id}&map={map}&course=Main&mode={mode}&sort_by=time&sort_order=ascending&limit=1";
        using var json = await Get(http, route, token).ConfigureAwait(false);
        var result = json.RootElement;
        var rows = result.GetProperty("values");
        int total = result.GetProperty("total").GetInt32();
        if (total == 0 && rows.GetArrayLength() == 0) return "未完成";
        if (total <= 0 || rows.GetArrayLength() != 1) return Unknown;
        var run = rows[0];
        CheckPlayer(run.GetProperty("player"), id);
        if (run.GetProperty("map").GetProperty("id").GetInt32() != map ||
            run.GetProperty("course").GetProperty("name").GetString() != "Main" ||
            run.GetProperty("mode").GetString() != mode) return Unknown;
        double seconds = run.GetProperty("time").GetDouble();
        if (!double.IsFinite(seconds) || seconds <= 0) return Unknown;
        var time = TimeSpan.FromMilliseconds(Math.Round(seconds * 1000, MidpointRounding.AwayFromZero));
        return FormattableString.Invariant($"{(long)time.TotalMinutes:00}:{time.Seconds:00}.{time.Milliseconds:000}");
    }

    public static async Task<KzProfile> Fetch(HttpClient http, ulong id, Task<int> mapId, CancellationToken token, Action<Exception> warn)
    {
        async Task<T> Read<T>(Task<T> task, T fallback)
        {
            try { return await task.ConfigureAwait(false); }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                warn(ex);
                return fallback;
            }
        }

        var scores = Read(Scores(http, id, token), Failed);
        int map = await mapId.ConfigureAwait(false);
        var ckz = Read(Best(http, id, map, "classic", token), Unknown);
        var vnl = Read(Best(http, id, map, "vanilla", token), Unknown);
        await Task.WhenAll(scores, ckz, vnl).ConfigureAwait(false);
        return new(Format(scores.Result.Ckz, ckz.Result), Format(scores.Result.Vnl, vnl.Result));
    }

    private static string Format(string score, string pb) =>
        score == Unknown && pb == Unknown ? "分数/PB 没有查询到" : $"{score} · PB {pb}";
}

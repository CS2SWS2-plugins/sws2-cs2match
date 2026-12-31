using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Sws2Cs2Match.Services;

internal sealed record KzProfile(string Ckz, string Vnl)
{
    public static readonly KzProfile Loading = new("查询中", "查询中");
    public static readonly KzProfile Missing = new("暂无记录", "暂无记录");
    public static readonly KzProfile Failed = new("查询失败", "查询失败");
    public static readonly KzProfile Bot = new("—", "—");

    // cs2kz.org assigns titles from the raw rating and floors only the displayed points.
    internal static string Rating(double value)
    {
        if (!double.IsFinite(value) || value < 0) throw new InvalidDataException("Invalid KZ rating.");
        string title = value switch
        {
            >= 37500 => "Legend",
            >= 35000 => "Master",
            >= 30000 => "Pro",
            >= 25000 => "Semipro",
            >= 20000 => "Expert",
            >= 15000 => "Skilled",
            >= 10000 => "Regular",
            >= 5000 => "Casual",
            > 0 => "Beginner",
            _ => "New"
        };
        return title + " " + Math.Floor(value).ToString("N0", CultureInfo.InvariantCulture);
    }

    private static string Read(JsonElement player, string field)
    {
        var value = player.GetProperty(field);
        return value.ValueKind == JsonValueKind.Null ? "暂无记录" : Rating(value.GetDouble());
    }

    public static async Task<KzProfile> Fetch(HttpClient http, ulong id, CancellationToken token)
    {
        using var response = await http.GetAsync($"https://api.cs2kz.org/players/{id}", token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return Missing;
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
        var player = json.RootElement;
        // The endpoint accepts SteamID64 but currently returns Steam2 IDs.
        uint account = (uint)id;
        string? returned = player.GetProperty("id").GetString();
        if (returned != $"STEAM_1:{account % 2}:{account / 2}" && returned != id.ToString(CultureInfo.InvariantCulture))
            throw new InvalidDataException("CS2KZ returned a different account.");
        return new KzProfile(Read(player, "ckz_rating"), Read(player, "vnl_rating"));
    }
}

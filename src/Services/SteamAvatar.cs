using System.Text.Json;
using System.Xml.Linq;

namespace Sws2Cs2Match.Services;

internal static class SteamAvatar
{
    // Follow cs2kz.org's profile page, keeping only the content hash. Never
    // forward a returned URL or query parameters to the download client.
    private static string Hash(string? url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.IdnHost is not ("avatars.steamstatic.com" or "avatars.fastly.steamstatic.com" or
                "avatars.akamai.steamstatic.com" or "avatars.cdn.queniuqe.com"))
            throw new InvalidDataException("无效 Steam 头像地址");
        string name = Path.GetFileName(uri.AbsolutePath);
        if (name.Length < 44 || name[40..] is not ("_medium.jpg" or "_full.jpg" or ".jpg") ||
            !name[..40].All(Uri.IsHexDigit)) throw new InvalidDataException("无效 Steam 头像标识");
        return name[..40];
    }

    private static async Task<string> Lookup(HttpClient http, ulong id, CancellationToken token)
    {
        try
        {
            var data = await http.GetByteArrayAsync($"https://api.cs2kz.org/players/{id}/steam-profile", token).ConfigureAwait(false);
            using var json = JsonDocument.Parse(data);
            KzProfile.CheckPlayer(json.RootElement, id);
            return Hash(json.RootElement.GetProperty("avatar_url").GetString());
        }
        catch (Exception ex) when (!token.IsCancellationRequested &&
            ex is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidDataException)
        {
            var xml = await http.GetStringAsync($"https://steamcommunity.com/profiles/{id}/?xml=1", token).ConfigureAwait(false);
            var profile = XDocument.Parse(xml).Root;
            if (profile == null || profile.Element("steamID64")?.Value.Trim() != id.ToString())
                throw new InvalidDataException("Steam 账号不匹配");
            return Hash(profile.Element("avatarFull")?.Value);
        }
    }

    public static async Task<byte[]> Download(HttpClient http, ulong id, CancellationToken token)
    {
        string hash = await Lookup(http, id, token).ConfigureAwait(false);
        try
        {
            return await http.GetByteArrayAsync($"https://avatars.steamstatic.com/{hash}_full.jpg", token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException)
        {
            return await http.GetByteArrayAsync($"https://avatars.fastly.steamstatic.com/{hash}_full.jpg", token).ConfigureAwait(false);
        }
    }
}

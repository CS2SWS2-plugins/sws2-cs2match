using System.Xml.Linq;
using StbImageSharp;

namespace Sws2Cs2Match.Services;

internal readonly record struct Layer(string Text, byte R, byte G, byte B);

internal sealed record SteamProfile(string Name, Layer[] Layers);

internal static class Avatar
{
    // Each character represents two vertical pixels. Keep every UTF-8 mask below 512 bytes.
    private const int Size = 16;
    private const int Colors = 6;

    public static bool IncludePlayer(bool testMode, bool bot, ulong steamId) =>
        bot ? testMode : steamId != 0;

    // The slot distinguishes bots, which usually share SteamID 0.
    public static Layer[] Local(ulong seed)
    {
        int accent = (int)(seed % 6);
        (byte R, byte G, byte B)[] palette =
        [
            (51, 221, 255), (255, 174, 58), (155, 240, 98),
            (255, 116, 152), (180, 144, 255), (73, 246, 194)
        ];
        var color = palette[accent];
        int variant = (int)(seed / 6 % 16);
        var pixels = new int[Size, Size];
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                int edge = Math.Min(x, 15 - x);
                int pixel = 0;
                if (edge >= 2 && y is >= 3 and <= 13 && (edge > 2 || y is >= 5 and <= 11))
                {
                    pixel = 1;
                }
                if (edge >= 3 && y is >= 5 and <= 10)
                {
                    pixel = 0;
                }
                if (edge is 4 or 5 && y >= 6 + (variant & 1) && y <= 8 + (variant & 1))
                {
                    pixel = 2;
                }
                if (edge >= 5 && y == 12 || y is 1 or 2 && edge == 3 + (variant >> 1) % 5 ||
                    edge == 1 && y is >= 6 and <= 9 && (variant & 8) != 0)
                {
                    pixel = 1 - pixel;
                }
                pixels[y, x] = pixel;
            }
        }

        string Mask(int index) => string.Join('\n', Enumerable.Range(0, Size / 2).Select(y =>
            new string(Enumerable.Range(0, Size).Select(x =>
                " ▀▄█"[(pixels[y * 2, x] == index ? 1 : 0) | (pixels[y * 2 + 1, x] == index ? 2 : 0)]).ToArray())));
        return [new(Mask(0), 22, 32, 52), new(Mask(1), color.R, color.G, color.B), new(Mask(2), 255, 255, 255)];
    }

    public static async Task<SteamProfile> FetchWithRetry(HttpClient http, ulong steamId, CancellationToken token,
        TimeSpan? delay = null)
    {
        try
        {
            return await Fetch(http, steamId, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is OperationCanceledException or HttpRequestException)
        {
            await Task.Delay(delay ?? TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
            return await Fetch(http, steamId, token).ConfigureAwait(false);
        }
    }

    public static async Task<SteamProfile> Fetch(HttpClient http, ulong steamId, CancellationToken token)
    {
        string xml = await http.GetStringAsync($"https://steamcommunity.com/profiles/{steamId}/?xml=1", token).ConfigureAwait(false);
        var profile = XDocument.Parse(xml).Root;
        if (profile?.Element("avatarIcon")?.Value is not { } url)
        {
            throw new InvalidDataException("Steam avatar missing.");
        }
        var icon = new Uri(url);
        if (icon.Scheme != "https" || !icon.IsDefaultPort ||
            !(icon.Host.EndsWith(".steamstatic.com", StringComparison.Ordinal) ||
              icon.Host.EndsWith(".akamaihd.net", StringComparison.Ordinal)))
        {
            throw new InvalidDataException("Unexpected Steam avatar host.");
        }

        byte[] bytes = await http.GetByteArrayAsync(icon, token).ConfigureAwait(false);
        return new SteamProfile(profile.Element("steamID")?.Value.Trim() ?? "", Decode(bytes));
    }

    public static Layer[] Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        if (ImageInfo.FromStream(stream) is not { Width: 32, Height: 32 })
        {
            throw new InvalidDataException("Expected a 32 by 32 Steam avatar.");
        }

        byte[] rgb = ImageResult.FromMemory(bytes, ColorComponents.RedGreenBlue).Data;
        var pixels = new (int R, int G, int B)[Size * Size];
        for (int i = 0; i < pixels.Length; i++)
        {
            int offset = ((i / Size) * 32 + (i % Size)) * 6;
            int Average(int j) => (rgb[j] + rgb[j + 3] + rgb[j + 96] + rgb[j + 99]) / 4;
            pixels[i] = (Average(offset), Average(offset + 1), Average(offset + 2));
        }

        // Split the widest colour range at its median, then render each group in its mean colour.
        var groups = new List<int[]> { Enumerable.Range(0, pixels.Length).ToArray() };
        while (groups.Count < Colors)
        {
            var split = groups.SelectMany(group => Enumerable.Range(0, 3).Select(channel =>
            {
                int Component(int i) => channel switch { 0 => pixels[i].R, 1 => pixels[i].G, _ => pixels[i].B };
                return (group, channel, range: group.Max(Component) - group.Min(Component));
            })).MaxBy(item => item.range);
            if (split.range < 12)
            {
                break;
            }

            int[] sorted = split.group.OrderBy(i => split.channel switch
            {
                0 => pixels[i].R,
                1 => pixels[i].G,
                _ => pixels[i].B
            }).ToArray();
            groups.Remove(split.group);
            groups.Add(sorted[..(sorted.Length / 2)]);
            groups.Add(sorted[(sorted.Length / 2)..]);
        }

        return groups.Select(group =>
        {
            var mask = new int[Size / 2, Size];
            foreach (int i in group)
            {
                mask[i / Size / 2, i % Size] |= 1 << (i / Size % 2);
            }
            string text = string.Join('\n', Enumerable.Range(0, Size / 2).Select(y =>
                new string(Enumerable.Range(0, Size).Select(x => " ▀▄█"[mask[y, x]]).ToArray())));
            return new Layer(text, (byte)group.Average(i => pixels[i].R),
                (byte)group.Average(i => pixels[i].G), (byte)group.Average(i => pixels[i].B));
        }).ToArray();
    }
}

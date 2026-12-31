using System.Xml.Linq;
using StbImageSharp;

namespace Sws2Cs2Match.Services;

internal readonly record struct Layer(string Text, byte R, byte G, byte B);

internal static class Avatar
{
    // Each character represents two vertical pixels. Keep every UTF-8 mask below 512 bytes.
    private const int Size = 16;
    private const int Colors = 6;

    public static async Task<Layer[]> Fetch(HttpClient http, ulong steamId, CancellationToken token)
    {
        string xml = await http.GetStringAsync($"https://steamcommunity.com/profiles/{steamId}/?xml=1", token);
        var icon = new Uri(XDocument.Parse(xml).Root!.Element("avatarIcon")!.Value);
        if (icon.Scheme != "https" || !icon.IsDefaultPort ||
            !(icon.Host.EndsWith(".steamstatic.com", StringComparison.Ordinal) ||
              icon.Host.EndsWith(".akamaihd.net", StringComparison.Ordinal)))
        {
            throw new InvalidDataException("Unexpected Steam avatar host.");
        }

        byte[] bytes = await http.GetByteArrayAsync(icon, token);
        return Decode(bytes);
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

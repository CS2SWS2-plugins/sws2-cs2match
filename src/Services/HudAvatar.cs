using System.Numerics;
using System.Xml.Linq;
using StbImageSharp;

namespace Sws2Cs2Match.Services;

internal sealed record HudProfile(string? Name, HudAvatar? Avatar);

// Adapted from sws2-cs2menus WorkshopThumbnail for the v3 preview panels (see THIRD-PARTY-NOTICES).
internal sealed record HudAvatar(string[] Colors, string[][] Rows, string[] Backgrounds)
{
    private readonly record struct Rgb24(byte R, byte G, byte B);
    private const int Width = 128;
    private const int Height = 72;
    public const int Masks = 4;
    public const int Bands = 6;
    public const int Layers = Masks * Bands;
    private const int RowsPerBand = Height / (2 * Bands);
    private const string Quadrants = "\u00a0▘▝▀▖▌▞▛▗▚▐▜▄▙▟█";

    public static async Task<HudProfile> Load(HttpClient http, ulong steamId, string directory,
        Action<string> warn, CancellationToken token)
    {
        string path = Path.Combine(directory, $"{steamId}.jpg");
        HudAvatar? cached = null;
        try
        {
            var file = new FileInfo(path);
            if (file.Exists && file.Length is > 0 and <= 524288)
            {
                cached = Decode(await File.ReadAllBytesAsync(path, token).ConfigureAwait(false));
                if (file.LastWriteTimeUtc > DateTime.UtcNow.AddDays(-1)) return new(null, cached);
            }
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            warn($"缓存读取失败 {ex.GetType().Name}");
        }

        try
        {
            var result = await Download(http, steamId, token, path, warn).ConfigureAwait(false);
            return result.Avatar != null ? result : result with { Avatar = cached };
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            warn($"Steam 资料请求失败 {Reason(ex)}");
            return new(null, cached);
        }
    }

    private static string Reason(Exception ex) => ex switch
    {
        OperationCanceledException => "超时",
        HttpRequestException { StatusCode: { } code } => $"HTTP {(int)code}",
        HttpRequestException request => request.HttpRequestError.ToString(),
        _ => ex.GetType().Name
    };

    public static async Task<HudProfile> Download(HttpClient http, ulong steamId, CancellationToken token,
        string? cachePath = null, Action<string>? warn = null)
    {
        var xml = await http.GetStringAsync($"https://steamcommunity.com/profiles/{steamId}/?xml=1", token).ConfigureAwait(false);
        var profile = XDocument.Parse(xml).Root;
        if (profile == null || profile.Element("steamID64")?.Value.Trim() != steamId.ToString())
            throw new InvalidDataException("Steam profile identity mismatch");

        var name = profile.Element("steamID")?.Value;
        var failures = new List<string>();
        foreach (var (field, suffix) in new[] { ("avatarFull", "_full.jpg"), ("avatarMedium", "_medium.jpg") })
        {
            var url = profile.Element(field)?.Value.Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) continue;
            string file = Path.GetFileName(uri.AbsolutePath);
            if (file.Length != 40 + suffix.Length || !file.EndsWith(suffix, StringComparison.Ordinal) ||
                !file[..40].All(Uri.IsHexDigit)) continue;

            // Prefer the regional Steam CDN, but only contact known avatar hosts.
            string primary = uri.IdnHost switch
            {
                "avatars.fastly.steamstatic.com" or "avatars.akamai.steamstatic.com" or
                "avatars.cdn.queniuqe.com" => uri.IdnHost,
                _ => "avatars.steamstatic.com"
            };
            string alternate = primary == "avatars.steamstatic.com" ? "avatars.fastly.steamstatic.com" : "avatars.steamstatic.com";
            foreach (string host in new[] { primary, alternate })
            {
                byte[] bytes;
                HudAvatar image;
                try
                {
                    bytes = await http.GetByteArrayAsync($"https://{host}/{file}", token).ConfigureAwait(false);
                    image = Decode(bytes);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    failures.Add($"{host} {field} {Reason(ex)}");
                    continue;
                }
                if (cachePath != null)
                {
                    string temp = cachePath + $".{Guid.NewGuid():N}.tmp";
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
                        try
                        {
                            await File.WriteAllBytesAsync(temp, bytes, token).ConfigureAwait(false);
                            File.Move(temp, cachePath, true);
                        }
                        finally
                        {
                            File.Delete(temp);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        warn?.Invoke($"缓存写入失败 {Reason(ex)}");
                    }
                }
                return new(name, image);
            }
        }
        warn?.Invoke(failures.Count == 0 ? "Steam 资料缺少有效头像地址" : string.Join(" / ", failures));
        return new(name, null);
    }

    public static HudAvatar Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        if (ImageInfo.FromStream(stream) is not { Width: > 0 and <= 256, Height: > 0 and <= 256 } info ||
            info.Width != info.Height)
        {
            throw new InvalidDataException("Invalid avatar dimensions");
        }

        var rgb = ImageResult.FromMemory(bytes, ColorComponents.RedGreenBlue).Data;
        return Encode((x, y) =>
        {
            // Area average with integer overlap weights, including fractional edge pixels.
            int size = info.Width;
            int left = x * size, top = y * size;
            var sum = Vector3.Zero;
            for (int sy = top / Height; sy * Height < top + size; sy++)
            {
                int dy = Math.Min(top + size, (sy + 1) * Height) - Math.Max(top, sy * Height);
                for (int sx = left / Height; sx * Height < left + size; sx++)
                {
                    int dx = Math.Min(left + size, (sx + 1) * Height) - Math.Max(left, sx * Height);
                    int i = (sy * size + sx) * 3;
                    sum += new Vector3(rgb[i], rgb[i + 1], rgb[i + 2]) * (dx * dy);
                }
            }
            return ToColor(sum / (size * size));
        });
    }

    public static HudAvatar Local(ulong seed)
    {
        Rgb24[] colors = [new(63, 191, 255), new(255, 159, 63), new(95, 223, 159),
            new(191, 127, 255), new(255, 95, 127), new(255, 223, 95)];
        var accent = colors[seed % (ulong)colors.Length];
        return Encode((x, y) =>
        {
            int dx = x - 36;
            int dy = y - 36;
            if (dx * dx + dy * dy > 32 * 32) return new Rgb24(24, 32, 40);
            if (dx * dx + (dy + 10) * (dy + 10) < 121 ||
                dx * dx + (dy - 28) * (dy - 28) < 484) return new Rgb24(255, 255, 255);
            return accent;
        });
    }

    private static HudAvatar Encode(Func<int, int, Rgb24> sample)
    {
        // Center a square portrait without stretching it across the map thumbnail.
        var pixels = new Rgb24[Width * Height];
        Array.Fill(pixels, new Rgb24(24, 32, 40));
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Height; x++)
            {
                pixels[y * Width + (Width - Height) / 2 + x] = sample(x, y);
            }
        }

        var colors = new string[Layers];
        var rows = new string[Layers][];
        var backgrounds = new string[Bands];
        for (var band = 0; band < Bands; band++)
        {
            var start = band * RowsPerBand * 2 * Width;
            var region = pixels[start..(start + RowsPerBand * 2 * Width)];
            var palette = FitColors(region);
            var shades = Composite(palette);
            var indices = region.Select(p => Coverage[Closest(p, shades)]).ToArray();
            backgrounds[band] = "sw-bg-" + Hex(palette[0]);
            for (var mask = 0; mask < Masks; mask++)
            {
                var layer = band * Masks + mask;
                var flag = 1 << mask;
                colors[layer] = "sw-rgb-" + Hex(palette[mask + 1]);
                rows[layer] = new string[RowsPerBand];
                for (var row = 0; row < RowsPerBand; row++)
                {
                    var cells = new char[Width / 2];
                    for (var x = 0; x < Width; x += 2)
                    {
                        var offset = row * 2 * Width + x;
                        var bits = ((indices[offset] & flag) != 0 ? 1 : 0)
                            | ((indices[offset + 1] & flag) != 0 ? 2 : 0)
                            | ((indices[offset + Width] & flag) != 0 ? 4 : 0)
                            | ((indices[offset + Width + 1] & flag) != 0 ? 8 : 0);
                        cells[x / 2] = Quadrants[bits];
                    }
                    rows[layer][row] = new string(cells).TrimEnd(Quadrants[0]);
                }
            }
        }
        return new HudAvatar(colors, rows, backgrounds);
    }

    private static string Hex(Rgb24 p) => $"{p.R:x2}{p.G:x2}{p.B:x2}";

    // Each pixel has a background or one opaque foreground (bits 0/1), followed by
    // optional half- and third-opacity overlays (bits 2/3). The order matches the XML.
    private static readonly int[] Coverage = [0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14];

    private static Rgb24[] Composite(Rgb24[] colors)
    {
        var shades = new Rgb24[Coverage.Length];
        for (var i = 0; i < shades.Length; i++)
        {
            var bits = Coverage[i];
            var rgb = ToVector(colors[bits & 3]);
            if ((bits & 4) != 0) rgb = Vector3.Lerp(rgb, ToVector(colors[3]), 0.5f);
            if ((bits & 8) != 0) rgb = Vector3.Lerp(rgb, ToVector(colors[4]), 1f / 3);
            shades[i] = ToColor(rgb);
        }
        return shades;
    }

    private static Vector3 ToVector(Rgb24 p) => new(p.R, p.G, p.B);

    private static Rgb24 ToColor(Vector3 v)
    {
        static byte Channel(float x) => (byte)Math.Clamp(MathF.Round(x), 0, 255);
        return new Rgb24(Channel(v.X), Channel(v.Y), Channel(v.Z));
    }

    // Fit the colors that actually appear after blending. Try several choices of overlay
    // colors so a small bright landmark can remain visible against a neutral background.
    private static Rgb24[] FitColors(Rgb24[] pixels)
    {
        var seeds = MakePalette(pixels);
        var best = seeds;
        long bestError = long.MaxValue;
        foreach (var (half, third) in new[] { (0, 4), (1, 0), (3, 2), (4, 3), (0, 1), (3, 4), (2, 0), (1, 2) })
        {
            var colors = seeds.Where((_, i) => i != half && i != third).Append(seeds[half]).Append(seeds[third]).ToArray();
            var residuals = new Vector3[Coverage.Length];
            var counts = new int[Coverage.Length];
            for (var pass = 0; pass < 6; pass++)
            {
                var shades = Composite(colors);
                Array.Clear(residuals);
                Array.Clear(counts);
                long error = 0;
                foreach (var pixel in pixels)
                {
                    var index = Closest(pixel, shades);
                    counts[index]++;
                    residuals[index] += ToVector(pixel) - ToVector(shades[index]);
                    error += Distance(pixel, shades[index]);
                }
                if (error < bestError)
                {
                    bestError = error;
                    best = colors.ToArray();
                }
                if (error == 0) return best;

                // Least-squares correction for each layer, weighted by its opacity.
                var changed = false;
                for (var layer = 0; layer < colors.Length; layer++)
                {
                    var delta = Vector3.Zero;
                    var weight = 0f;
                    for (var i = 0; i < Coverage.Length; i++)
                    {
                        var bits = Coverage[i];
                        var a = (bits & 4) == 0 ? 0f : 0.5f;
                        var b = (bits & 8) == 0 ? 0f : 1f / 3;
                        var contribution = layer == 4 ? b : layer == 3 ? a * (1 - b)
                            : layer == (bits & 3) ? (1 - a) * (1 - b) : 0f;
                        delta += contribution * residuals[i];
                        weight += contribution * contribution * counts[i];
                    }
                    if (weight == 0) continue;
                    var target = ToColor(ToVector(colors[layer]) + delta * (0.65f / weight));
                    var next = CssPalette[Closest(target, CssPalette)];
                    changed |= next != colors[layer];
                    colors[layer] = next;
                }
                if (!changed) break;
            }
        }
        return best;
    }

    // Keep small, contrasting features even when the background occupies most of the image.
    private static Rgb24[] MakePalette(Rgb24[] pixels)
    {
        static Rgb24 Mean(IEnumerable<Rgb24> colors)
        {
            int r = 0, g = 0, b = 0, count = 0;
            foreach (var color in colors)
            {
                r += color.R;
                g += color.G;
                b += color.B;
                count++;
            }
            return new Rgb24((byte)(r / count), (byte)(g / count), (byte)(b / count));
        }

        var palette = new Rgb24[Masks + 1];
        palette[0] = Mean(pixels);
        var distances = Enumerable.Repeat(int.MaxValue, pixels.Length).ToArray();
        for (var i = 1; i < palette.Length; i++)
        {
            var furthest = 0;
            for (var j = 0; j < pixels.Length; j++)
            {
                distances[j] = Math.Min(distances[j], Distance(pixels[j], palette[i - 1]));
                if (distances[j] > distances[furthest]) furthest = j;
            }
            palette[i] = pixels[furthest];
        }
        for (var pass = 0; pass < 6; pass++)
        {
            foreach (var group in pixels.GroupBy(p => Closest(p, palette)))
                palette[group.Key] = Mean(group);
        }
        return palette.Select(p => CssPalette[Closest(p, CssPalette)]).ToArray();
    }

    private static int Distance(Rgb24 a, Rgb24 b)
    {
        var r = a.R - b.R;
        var g = a.G - b.G;
        var bDiff = a.B - b.B;
        return r * r + g * g + bDiff * bDiff;
    }

    // Include finer steps near gray to preserve the cool and warm tones in concrete, sand and sky.
    private static readonly Rgb24[] CssPalette = (
        from r in Enumerable.Range(0, 9)
        from g in Enumerable.Range(0, 9)
        from b in Enumerable.Range(0, 9)
        select new Rgb24((byte)(r * 255 / 8), (byte)(g * 255 / 8), (byte)(b * 255 / 8)))
        .Concat(from g in Enumerable.Range(1, 31)
                from r in Enumerable.Range(g - 2, 5)
                from b in Enumerable.Range(g - 2, 5)
                select new Rgb24((byte)Math.Clamp(r * 8, 0, 255), (byte)(g * 8), (byte)Math.Clamp(b * 8, 0, 255)))
        .Distinct().ToArray();

    private static int Closest(Rgb24 p, Rgb24[] palette)
    {
        var best = 0;
        var distance = int.MaxValue;
        for (var i = 0; i < palette.Length; i++)
        {
            var d = Distance(p, palette[i]);
            if (d >= distance) continue;
            distance = d;
            best = i;
        }
        return best;
    }
}

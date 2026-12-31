using System.Text;
using Sws2Cs2Match.Services;

// A 32-bit uncompressed TGA with four distinct quadrants.
byte[] image = new byte[18 + 32 * 32 * 4];
image[2] = 2;
image[12] = image[14] = 32;
image[16] = image[17] = 32;
for (int i = 0; i < 1024; i++)
{
    image[18 + i * 4 + 2] = (byte)(i % 32 < 16 ? 255 : 0);
    image[18 + i * 4 + 1] = (byte)(i < 512 ? 255 : 0);
    image[18 + i * 4 + 3] = 255;
}

var layers = Avatar.Decode(image);
CheckMasks(layers);
for (int y = 0; y < 16; y++)
{
    for (int x = 0; x < 16; x++)
    {
        var layer = Pixel(layers, x, y);
        if (layer.R != (x < 8 ? 255 : 0) || layer.G != (y < 8 ? 255 : 0))
        {
            throw new Exception("Incorrect avatar colours or orientation.");
        }
    }
}

if (Avatar.IncludePlayer(false, true, 0) || Avatar.IncludePlayer(false, true, 123) ||
    !Avatar.IncludePlayer(true, true, 0) || !Avatar.IncludePlayer(false, false, 123) ||
    Avatar.IncludePlayer(true, false, 0))
{
    throw new Exception("Bot and human eligibility mismatch.");
}

var portraits = new List<Layer[]>();
for (ulong slot = 0; slot < 64; slot++)
{
    var portrait = Avatar.Local(slot);
    CheckMasks(portrait);
    if (portraits.Any(previous => previous.SequenceEqual(portrait)) || !portrait.SequenceEqual(Avatar.Local(slot)))
    {
        throw new Exception($"Duplicate or unstable bot portrait for slot {slot}.");
    }
    portraits.Add(portrait);
}

var handler = new FakeSteam(image);
using (var client = new HttpClient(handler))
{
    var result = await Avatar.FetchWithRetry(client, 123, CancellationToken.None, TimeSpan.Zero);
    if (handler.Requests != 3 || result.Name != "测试玩家" || !layers.SequenceEqual(result.Layers))
    {
        throw new Exception("Timeout recovery or Steam profile parsing failed.");
    }
}

var offline = new FakeSteam(null);
using (var client = new HttpClient(offline))
{
    try
    {
        await Avatar.FetchWithRetry(client, 123, CancellationToken.None, TimeSpan.Zero);
        throw new Exception("Expected timeout.");
    }
    catch (OperationCanceledException) when (offline.Requests == 2)
    {
        // One initial request and one retry only.
    }
}

if (args.Length > 0)
{
    using var http = new HttpClient();
    CheckMasks((await Avatar.Fetch(http, ulong.Parse(args[0]), CancellationToken.None)).Layers);
}
Console.WriteLine("Avatar checks passed.");

static Layer Pixel(Layer[] layers, int x, int y) =>
    layers.Single(layer => (" ▀▄█".IndexOf(layer.Text[y / 2 * 17 + x]) & (1 << (y % 2))) != 0);

static void CheckMasks(Layer[] layers)
{
    if (layers.Length is < 1 or > 6 || layers.Any(l => Encoding.UTF8.GetByteCount(l.Text) >= 512))
    {
        throw new Exception("Invalid world text budget.");
    }
    for (int y = 0; y < 16; y++)
    {
        for (int x = 0; x < 16; x++)
        {
            Pixel(layers, x, y);
        }
    }
}

internal sealed class FakeSteam(byte[]? image) : HttpMessageHandler
{
    public int Requests { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Requests++;
        if (Requests == 1 || image is null)
        {
            throw new TaskCanceledException("Simulated Steam timeout");
        }

        return Task.FromResult(new HttpResponseMessage
        {
            Content = request.RequestUri!.Host == "steamcommunity.com"
                ? new StringContent("<profile><steamID><![CDATA[测试玩家]]></steamID><avatarIcon>https://avatars.steamstatic.com/test.jpg</avatarIcon></profile>")
                : new ByteArrayContent(image)
        });
    }
}

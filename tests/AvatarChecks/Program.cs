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

if (args.Length > 0)
{
    using var http = new HttpClient();
    CheckMasks(await Avatar.Fetch(http, ulong.Parse(args[0]), CancellationToken.None));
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

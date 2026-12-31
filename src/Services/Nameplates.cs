using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace Sws2Cs2Match.Services;

internal sealed class Nameplates(ISwiftlyCore core) : IDisposable
{
    private readonly HttpClient _http = new(new HttpClientHandler { MaxConnectionsPerServer = 4 })
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 512 * 1024
    };
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<ulong, Task<Layer[]>> _avatars = [];
    private readonly Dictionary<int, Plate> _plates = [];
    private CancellationTokenSource? _timer;

    public void Start()
    {
        _timer = core.Scheduler.RepeatBySeconds(0.2f, Refresh);
        Refresh();
    }

    private async Task<Layer[]> LoadAvatar(ulong id, CancellationToken token)
    {
        try
        {
            return await Avatar.Fetch(_http, id, token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                core.Logger.LogWarning(ex, "Steam avatar unavailable for {SteamId}", id);
            }
            return [];
        }
    }

    private void Refresh()
    {
        if (_stop.IsCancellationRequested)
        {
            return;
        }

        var stale = _plates.Keys.ToHashSet();
        var connected = new HashSet<ulong>();
        foreach (var player in core.PlayerManager.GetAllPlayers())
        {
            if (!player.IsValid || player.IsFakeClient || player.SteamID == 0)
            {
                continue;
            }

            ulong id = player.SteamID;
            connected.Add(id);
            if (!player.IsAlive || player.PlayerPawn is not { IsValidEntity: true, Team: Team.T or Team.CT } pawn ||
                pawn.AbsOrigin is not { } origin || pawn.Identity is not { } identity)
            {
                continue;
            }

            if (!_avatars.TryGetValue(id, out var task))
            {
                _avatars[id] = task = LoadAvatar(id, _stop.Token);
            }

            int slot = player.PlayerID;
            stale.Remove(slot);
            uint body = identity.EntityHandle.Raw;
            string name = string.Concat(player.Name.Where(c => !char.IsControl(c))).Trim();
            bool loaded = task.IsCompletedSuccessfully && task.Result.Length > 0;
            float height = Math.Clamp(pawn.ViewOffset.Z.Value, 46f, 64f);
            try
            {
                if (!_plates.TryGetValue(slot, out var plate) || plate.Body != body || plate.Session != player.SessionId ||
                    plate.Name != name || plate.Loaded != loaded || plate.Entities.Any(e => !e.Handle.IsValid))
                {
                    plate?.Remove();
                    _plates[slot] = plate = new Plate(body, player.SessionId, name, loaded);
                    Add(plate, pawn, slot, origin, height, new Layer(name, 255, 255, 255), 16f, false);
                    if (loaded)
                    {
                        foreach (var layer in task.Result)
                        {
                            Add(plate, pawn, slot, origin, height, layer, 30f, true);
                        }
                    }
                    else
                    {
                        Add(plate, pawn, slot, origin, height, new Layer($"#{slot + 1}", 83, 218, 255), 25f, false);
                    }
                    plate.Height = height;
                }
                else if (Math.Abs(plate.Height - height) > 1f)
                {
                    foreach (var (handle, offset) in plate.Entities)
                    {
                        handle.Value?.Teleport(origin + new Vector(0, 0, height + offset), null, null);
                    }
                    plate.Height = height;
                }
            }
            catch (Exception ex)
            {
                core.Logger.LogError(ex, "Could not update match nameplate for slot {Slot}", slot);
                if (_plates.Remove(slot, out var failed))
                {
                    failed.Remove();
                }
            }
        }

        foreach (int slot in stale)
        {
            _plates[slot].Remove();
            _plates.Remove(slot);
        }
        foreach (ulong id in _avatars.Keys.Where(id => !connected.Contains(id)).ToArray())
        {
            _avatars.Remove(id);
        }
    }

    private void Add(Plate plate, CCSPlayerPawn pawn, int owner, Vector origin, float height,
        Layer layer, float offset, bool image)
    {
        var text = core.EntitySystem.CreateEntity<CPointWorldText>();
        if (text is not { IsValid: true, Identity: { } identity })
        {
            throw new InvalidOperationException("Cannot create point_worldtext.");
        }

        plate.Entities.Add((new CHandle<CPointWorldText>(identity.EntityHandle.Raw), offset));
        text.MessageText = layer.Text;
        text.FontName = image ? "Consolas" : "Arial";
        text.FontSize = 32;
        text.WorldUnitsPerPx = image ? 0.05f : 0.2f;
        text.Color = new Color(layer.R, layer.G, layer.B);
        text.Enabled = true;
        text.Fullbright = true;
        text.DrawBackground = !image;
        text.BackgroundBorderWidth = 0.5f;
        text.BackgroundBorderHeight = 0.15f;
        text.JustifyHorizontal = PointWorldTextJustifyHorizontal_t.POINT_WORLD_TEXT_JUSTIFY_HORIZONTAL_CENTER;
        text.JustifyVertical = PointWorldTextJustifyVertical_t.POINT_WORLD_TEXT_JUSTIFY_VERTICAL_CENTER;
        text.ReorientMode = PointWorldTextReorientMode_t.POINT_WORLD_TEXT_REORIENT_AROUND_UP;
        text.DispatchSpawn();
        text.Teleport(origin + new Vector(0, 0, height + offset), new QAngle(0, 0, 90), null);
        // Parenting keeps KZ jumps and teleports in sync without a per-tick position loop.
        text.AcceptInput("SetParent", "!activator", pawn, pawn);
        text.SetTransmitState(false, owner);
    }

    private sealed class Plate(uint body, ulong session, string name, bool loaded)
    {
        public uint Body { get; } = body;
        public ulong Session { get; } = session;
        public string Name { get; } = name;
        public bool Loaded { get; } = loaded;
        public float Height { get; set; }
        public List<(CHandle<CPointWorldText> Handle, float Offset)> Entities { get; } = [];

        public void Remove()
        {
            foreach (var (handle, _) in Entities)
            {
                if (handle.IsValid && handle.Value is { IsValidEntity: true } text)
                {
                    text.Despawn();
                }
            }
            Entities.Clear();
        }
    }

    public void Dispose()
    {
        _timer?.Cancel();
        _stop.Cancel();
        _http.Dispose();
        foreach (var plate in _plates.Values)
        {
            plate.Remove();
        }
        _plates.Clear();
        _avatars.Clear();
        _stop.Dispose();
    }
}

using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace Sws2Cs2Match.Services;

internal sealed class Nameplates(ISwiftlyCore core, bool testMode = false) : IDisposable
{
    public bool TestMode { get; } = testMode;

    public int Count => _plates.Count;

    private const float Offset = 16f;
    private readonly Dictionary<int, Plate> _plates = [];
    private CancellationTokenSource? _timer;

    public void Start()
    {
        _timer = core.Scheduler.RepeatBySeconds(0.2f, Refresh);
        Refresh();
    }

    private void Refresh()
    {
        if (_timer is null || _timer.IsCancellationRequested)
        {
            return;
        }

        var stale = _plates.Keys.ToHashSet();
        foreach (var player in core.PlayerManager.GetAllPlayers())
        {
            if (!player.IsValid || !NameplateLabel.IncludePlayer(TestMode, player.IsFakeClient, player.SteamID))
            {
                continue;
            }

            if (!player.IsAlive || player.PlayerPawn is not { IsValidEntity: true, Team: Team.T or Team.CT } pawn ||
                pawn.AbsOrigin is not { } origin || pawn.Identity is not { } identity)
            {
                continue;
            }

            int slot = player.PlayerID;
            stale.Remove(slot);
            uint body = identity.EntityHandle.Raw;
            string name = NameplateLabel.Format(player.Name, player.IsFakeClient, slot);
            float height = Math.Clamp(pawn.ViewOffset.Z.Value, 46f, 64f);
            try
            {
                if (!_plates.TryGetValue(slot, out var plate) || plate.Body != body || plate.Session != player.SessionId ||
                    plate.Name != name || !plate.Handle.IsValid)
                {
                    plate?.Remove();
                    _plates[slot] = plate = new Plate(body, player.SessionId, name, height);
                    Add(plate, pawn, slot, origin);
                }
                else if (Math.Abs(plate.Height - height) > 1f)
                {
                    plate.Handle.Value?.Teleport(origin + new Vector(0, 0, height + Offset), null, null);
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
    }

    private void Add(Plate plate, CCSPlayerPawn pawn, int owner, Vector origin)
    {
        var text = core.EntitySystem.CreateEntity<CPointWorldText>();
        if (text is not { IsValid: true, Identity: { } identity })
        {
            throw new InvalidOperationException("Cannot create point_worldtext.");
        }

        plate.Handle = new CHandle<CPointWorldText>(identity.EntityHandle.Raw);
        text.MessageText = plate.Name;
        text.FontName = "Arial";
        text.FontSize = 32;
        text.WorldUnitsPerPx = 0.2f;
        text.Color = Color.White;
        text.Enabled = true;
        text.Fullbright = true;
        text.DrawBackground = true;
        text.BackgroundBorderWidth = 0.5f;
        text.BackgroundBorderHeight = 0.15f;
        text.JustifyHorizontal = PointWorldTextJustifyHorizontal_t.POINT_WORLD_TEXT_JUSTIFY_HORIZONTAL_CENTER;
        text.JustifyVertical = PointWorldTextJustifyVertical_t.POINT_WORLD_TEXT_JUSTIFY_VERTICAL_CENTER;
        text.ReorientMode = PointWorldTextReorientMode_t.POINT_WORLD_TEXT_REORIENT_AROUND_UP;
        text.DispatchSpawn();
        text.Teleport(origin + new Vector(0, 0, plate.Height + Offset), new QAngle(0, 0, 90), null);
        // Parenting keeps KZ jumps and teleports in sync without a per-tick position loop.
        text.AcceptInput("SetParent", "!activator", pawn, pawn);
        text.SetTransmitState(false, owner);
    }

    private sealed class Plate(uint body, ulong session, string name, float height)
    {
        public uint Body { get; } = body;
        public ulong Session { get; } = session;
        public string Name { get; } = name;
        public float Height { get; set; } = height;
        public CHandle<CPointWorldText> Handle { get; set; } = new(uint.MaxValue);

        public void Remove()
        {
            if (Handle.IsValid && Handle.Value is { IsValidEntity: true } text)
            {
                text.Despawn();
            }
        }
    }

    public void Dispose()
    {
        _timer?.Cancel();
        _timer = null;
        foreach (var plate in _plates.Values)
        {
            plate.Remove();
        }
        _plates.Clear();
    }
}

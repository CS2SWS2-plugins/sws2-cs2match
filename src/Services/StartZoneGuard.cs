using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.EntitySystem;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.Misc;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.ProtobufDefinitions;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace Sws2Cs2Match.Services;

// CS2KZ v0.0.205 checks PassesTriggerFilters before resetting the timer on entry.
// Its public timer callbacks are post-only. Filter only the matched start brush.
internal sealed class StartZoneGuard(ISwiftlyCore core, MatchQueue queue) : IDisposable
{
    private const string Context = "sws2_match_started";
    private readonly StartSignals _signals = new();
    private readonly Dictionary<int, CHandle<CCSPlayerPawn>> _marked = [];
    private readonly Dictionary<uint, CHandle<CBaseFilter>> _zones = [];
    private CFilterContext? _filter;
    private Guid _output;
    private Guid _sound;
    private bool _active;

    public void Begin()
    {
        _output = core.EntitySystem.HookEntityOutput("trigger_multiple", "OnEndTouch", OnLeave);
        _sound = core.NetMessage.HookServerMessage<CMsgSosStartSoundEvent>(OnSound);
        core.Event.OnTick += CheckPawns;
        _active = true;
    }

    private bool Runner(IPlayer player) => player.IsValid && player.IsAlive &&
        player.Controller.Team is Team.T or Team.CT &&
        queue.Registered(player.PlayerID, player.SessionId, player.SteamID, player.IsFakeClient);

    private void OnLeave(IOnEntityFireOutputHookEvent e)
    {
        if (!_active || e.Caller is not { IsValidEntity: true, Identity: { } zone } ||
            e.Activator is not { IsValidEntity: true, DesignerName: "player" } activator) return;
        var pawn = core.EntitySystem.GetEntityByIndex<CCSPlayerPawn>(activator.Index);
        if (pawn is not { IsValidEntity: true } || core.PlayerManager.GetPlayerFromPawn(pawn) is not { } player ||
            !Runner(player) || _marked.ContainsKey(player.PlayerID)) return;
        _signals.Leave(player.PlayerID, player.SessionId, core.Engine.GlobalVars.TickCount, zone.EntityHandle.Raw);
    }

    private HookResult OnSound(CMsgSosStartSoundEvent message)
    {
        // utils::PlaySoundToClient sends a single-recipient, source-less Buttons.snd9.
        if (!_active || !core.IsGameThread || !StartSignals.IsStart(message.SoundeventHash,
            message.SourceEntityIndex, message.SoundeventGuid, message.Seed) || message.Recipients.GetRecipientCount() != 1)
            return HookResult.Continue;
        try
        {
            int slot = message.Recipients.GetRecipients().Single();
            if (_marked.ContainsKey(slot) || core.PlayerManager.GetPlayer(slot) is not { } player || !Runner(player) ||
                player.PlayerPawn is not { IsValidEntity: true } pawn) return HookResult.Continue;

            var raw = _signals.Take(slot, player.SessionId, core.Engine.GlobalVars.TickCount);
            // Legacy maps may have several brushes for the same start. Prefer the
            // explicit names over another overlapping trigger that ended this tick.
            var named = core.EntitySystem.GetAllEntitiesByDesignerName<CBaseTrigger>("trigger_multiple")
                .Where(t => t.IsValidEntity && string.Equals(t.Identity?.Name, "timer_startzone", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (named.Length > 0)
            {
                foreach (var zone in named) Attach(zone);
                if (named.Any(t => !_zones.ContainsKey(t.Identity!.EntityHandle.Raw)))
                    core.Logger.LogWarning("部分起点已有地图过滤器，未覆盖原设置。");
            }
            else if (raw.HasValue)
            {
                var zone = new CHandle<CBaseTrigger>(raw.Value);
                if (zone.IsValid && zone.Value is { IsValidEntity: true } trigger) Attach(trigger);
            }

            if (!StartSignals.CanProtect(raw, named.Length > 0, _zones.Keys))
            {
                core.Logger.LogWarning("无法识别或保护当前起点，保留地图原计时。玩家 {Slot}", slot);
                return HookResult.Continue;
            }
            Mark(slot, pawn);
            core.Logger.LogInformation("比赛起点保护已启用，玩家 {Slot}，起点数 {Count}", slot, _zones.Count);
        }
        catch (Exception ex)
        {
            core.Logger.LogWarning(ex, "未能启用比赛起点保护。");
        }
        return HookResult.Continue;
    }

    private void Attach(CBaseTrigger zone)
    {
        var raw = zone.Identity!.EntityHandle.Raw;
        if (_zones.ContainsKey(raw)) return;
        // Never replace a mapper's existing filter, even if it hasn't resolved yet.
        if (zone.Filter.IsValid || !string.IsNullOrEmpty(zone.FilterName)) return;
        if (_filter is not { IsValidEntity: true })
        {
            _filter = core.EntitySystem.CreateEntity<CFilterContext>();
            using var keys = new CEntityKeyValues();
            keys.SetString("filtercontext", Context + ":1");
            keys.SetString("ResponseContext", Context + ":1");
            keys.SetInt32("Negated", 1);
            _filter.DispatchSpawn(keys);
            if (!_filter.IsValidEntity) throw new InvalidOperationException("filter_activator_context spawn failed");
            _filter.Negated = true;
            if (string.IsNullOrEmpty(_filter.FilterContext)) _filter.FilterContext = Context + ":1";
        }
        _zones.Add(raw, zone.Filter);
        zone.Filter = new CHandle<CBaseFilter>(_filter.Identity!.EntityHandle.Raw);
    }

    private void Mark(int slot, CCSPlayerPawn pawn)
    {
        pawn.AcceptInput("AddContext", Context + ":1", pawn, pawn, 0);
        _marked[slot] = new CHandle<CCSPlayerPawn>(pawn.Identity!.EntityHandle.Raw);
    }

    private void CheckPawns()
    {
        if (!_active || _marked.Count == 0) return;
        foreach (var entry in queue.Entries)
        {
            if (!_marked.TryGetValue(entry.Slot, out var old)) continue;
            if (core.PlayerManager.GetPlayer(entry.Slot) is { } player && Runner(player) &&
                player.PlayerPawn is { IsValidEntity: true, Identity: { } identity } pawn && old.Raw != identity.EntityHandle.Raw)
            {
                Forget(entry.Slot);
                Mark(entry.Slot, pawn);
            }
        }
    }

    public void Forget(int slot)
    {
        _signals.Forget(slot);
        if (_marked.Remove(slot, out var old) && old.IsValid && old.Value is { IsValidEntity: true } pawn)
            pawn.AcceptInput("RemoveContext", Context, pawn, pawn, 0);
    }

    public void Dispose()
    {
        _active = false;
        core.Event.OnTick -= CheckPawns;
        if (_output != Guid.Empty) core.EntitySystem.UnhookEntityOutput(_output);
        if (_sound != Guid.Empty) core.NetMessage.Unhook(_sound);
        foreach (var (raw, original) in _zones)
        {
            var handle = new CHandle<CBaseTrigger>(raw);
            if (handle.IsValid && handle.Value is { IsValidEntity: true } zone &&
                _filter is { IsValidEntity: true } && zone.Filter.Raw == _filter.Identity!.EntityHandle.Raw)
                zone.Filter = original;
        }
        foreach (int slot in _marked.Keys.ToArray()) Forget(slot);
        _zones.Clear();
        _signals.Clear();
        if (_filter is { IsValidEntity: true }) _filter.Despawn();
    }
}

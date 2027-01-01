using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.Memory;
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
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte PassesTriggerFilters(nint trigger, nint other);

    private sealed record Protection(CHandle<CCSPlayerPawn> Pawn, CHandle<CBaseTrigger>[] Zones);
    private readonly StartSignals _signals = new();
    private readonly StartBlocks _blocks = new();
    private readonly Dictionary<int, Protection> _marked = [];
    private IUnmanagedFunction<PassesTriggerFilters>? _filter;
    private Guid _hook;
    private Guid _output;
    private Guid _sound;
    private bool _active;

    public void Begin()
    {
        try
        {
            var file = Path.Combine(core.GameFilesDirectory, "addons", "cs2kz", "gamedata", "cs2kz-core.games.txt");
            if ((!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows()) ||
                RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
                !File.Exists(file) || StartFilter.Index(File.ReadAllText(file), OperatingSystem.IsWindows()) is not int index)
            {
                core.Logger.LogWarning("起点保护未启用，未找到匹配的 CS2KZ v0.0.205 过滤配置 {File}", file);
                return;
            }
            var sample = core.EntitySystem.GetAllEntitiesByDesignerName<CBaseTrigger>("trigger_multiple")
                .First(t => t.IsValidEntity);
            var table = Marshal.ReadIntPtr(sample.Address);
            _filter = core.Memory.GetUnmanagedFunctionByVTable<PassesTriggerFilters>(table, index);
            int gameThread = Environment.CurrentManagedThreadId;
            _hook = _filter.AddHook(next => (trigger, other) =>
            {
                // This function is shared by many triggers. Only inspect our own
                // pairs on the simulation thread. No entity I/O inside this hook.
                if (Environment.CurrentManagedThreadId == gameThread && _active && _blocks.Deny(trigger, other))
                    return 0;
                return next()(trigger, other);
            });
            _output = core.EntitySystem.HookEntityOutput("trigger_multiple", "OnEndTouch", OnLeave);
            _sound = core.NetMessage.HookServerMessage<CMsgSosStartSoundEvent>(OnSound);
            core.Event.OnTick += CheckPawns;
            _active = true;
            core.Logger.LogInformation("比赛起点保护已就绪，等待首次起跑。");
        }
        catch (Exception ex)
        {
            Dispose();
            core.Logger.LogWarning(ex, "起点保护初始化失败，保留地图原计时。");
        }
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
            !Runner(player)) return;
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
            if (core.PlayerManager.GetPlayer(slot) is not { } player || !Runner(player) ||
                player.PlayerPawn is not { IsValidEntity: true } pawn) return HookResult.Continue;

            var raw = _signals.Take(slot, player.SessionId, core.Engine.GlobalVars.TickCount);
            // Legacy maps may have several brushes for the same start. Prefer the
            // explicit names over another overlapping trigger that ended this tick.
            var named = core.EntitySystem.GetAllEntitiesByDesignerName<CBaseTrigger>("trigger_multiple")
                .Where(t => t.IsValidEntity && string.Equals(t.Identity?.Name, "timer_startzone", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (_marked.ContainsKey(slot))
                core.Logger.LogWarning("已记录起跑后再次收到计时信号，玩家 {Slot}，离开触发区 {Zone}", slot, raw);

            var zones = named.Select(t => new CHandle<CBaseTrigger>(t.Identity!.EntityHandle.Raw)).ToArray();
            if (zones.Length == 0 && raw.HasValue) zones = [new CHandle<CBaseTrigger>(raw.Value)];
            if (zones.Length == 0 || zones.Any(z => !z.IsValid))
            {
                core.Logger.LogWarning("无法识别当前起点，保留地图原计时。玩家 {Slot}", slot);
                return HookResult.Continue;
            }
            Mark(slot, pawn, zones);
            core.Logger.LogInformation("已记录比赛起跑，玩家 {Slot}，起点 {Zones}，等待再次进入",
                slot, string.Join(",", zones.Select(z => z.Raw)));
        }
        catch (Exception ex)
        {
            core.Logger.LogWarning(ex, "未能启用比赛起点保护。");
        }
        return HookResult.Continue;
    }

    private void Mark(int slot, CCSPlayerPawn pawn, CHandle<CBaseTrigger>[] zones)
    {
        _blocks.Forget(slot);
        _marked[slot] = new Protection(new CHandle<CCSPlayerPawn>(pawn.Identity!.EntityHandle.Raw), zones);
        foreach (var zone in zones)
            if (zone.IsValid && zone.Value is { IsValidEntity: true } trigger)
                _blocks.Add(slot, trigger.Address, pawn.Address);
    }

    private void CheckPawns()
    {
        if (!_active || _marked.Count == 0) return;
        foreach (int slot in _blocks.Drain())
            core.Logger.LogInformation("比赛起点保护已拦截重复触发，玩家 {Slot}", slot);

        foreach (var entry in queue.Entries)
        {
            if (!_marked.TryGetValue(entry.Slot, out var old)) continue;
            if (core.PlayerManager.GetPlayer(entry.Slot) is not { } player || !Runner(player) ||
                player.PlayerPawn is not { IsValidEntity: true, Identity: { } identity } pawn)
            {
                if (old.Pawn.Raw != 0)
                {
                    _blocks.Forget(entry.Slot);
                    _marked[entry.Slot] = old with { Pawn = default };
                }
                continue;
            }
            if (old.Pawn.Raw != identity.EntityHandle.Raw || old.Zones.Any(z => !z.IsValid))
                Mark(entry.Slot, pawn, old.Zones.Where(z => z.IsValid).ToArray());
        }
    }

    public void Forget(int slot)
    {
        _signals.Forget(slot);
        _blocks.Forget(slot);
        _marked.Remove(slot);
    }

    public void Dispose()
    {
        _active = false;
        core.Event.OnTick -= CheckPawns;
        if (_hook != Guid.Empty) _filter?.RemoveHook(_hook);
        if (_output != Guid.Empty) core.EntitySystem.UnhookEntityOutput(_output);
        if (_sound != Guid.Empty) core.NetMessage.Unhook(_sound);
        _hook = _output = _sound = Guid.Empty;
        _marked.Clear();
        _blocks.Clear();
        _signals.Clear();
    }
}

using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace Sws2Cs2Match.Services;

internal readonly record struct StartPoint(Vector Origin, QAngle Angles)
{
    public static StartPoint? Find(ISwiftlyCore core)
    {
        StartPoint? result = null;
        foreach (var entity in core.EntitySystem.GetAllEntitiesByDesignerName<CBaseEntity>("info_teleport_destination"))
        {
            if (!entity.IsValidEntity || !string.Equals(entity.Identity?.Name, "timer_start", StringComparison.OrdinalIgnoreCase) ||
                entity.AbsOrigin is not { } origin) continue;

            // Multiple KZ courses can have identically named destinations.
            if (result != null) return null;
            result = new StartPoint(origin, entity.AbsRotation ?? QAngle.Zero);
        }
        return result;
    }
}

internal sealed class RaceStart(ISwiftlyCore core, StartPoint start, MatchQueue queue, MatchTimer timer, Action aborted) : IDisposable
{
    private sealed record Held(ulong Session, CHandle<CCSPlayerPawn> Pawn, MoveType_t Move, MoveType_t Actual);
    private readonly Dictionary<int, Held> _held = [];
    private readonly StartClock _clock = new(Environment.TickCount64);
    private long _nextDraw;
    private long _nextTeamCheck;
    private int _lastSecond = -1;
    private bool _active;
    private StartZoneGuard? _guard;
    public MatchResults? Results { get; private set; }

    public void Collect()
    {
        if (Results == null) return;
        foreach (var runner in queue.Entries)
            Results.Record(runner, timer.Time(runner));
    }

    public bool Running { get; private set; }
    public StartPoint Origin => start;
    public int Seconds => _lastSecond;

    private bool Registered(IPlayer player) =>
        queue.Registered(player.PlayerID, player.SessionId, player.SteamID, player.IsFakeClient);

    public void Begin()
    {
        _active = true;
        core.Event.OnTick += Tick;
        Tick();
    }

    private void Tick()
    {
        if (!_active) return;
        try
        {
            long now = Environment.TickCount64;
            bool manageTeams = now >= _nextTeamCheck;
            if (manageTeams) _nextTeamCheck = now + 500;
            int ready = 0;
            foreach (var player in core.PlayerManager.GetAllPlayers().ToArray())
            {
                if (!player.IsValid || player.Controller is not { IsValidEntity: true, IsHLTV: false } controller)
                    continue;

                if (!Registered(player))
                {
                    Release(player.PlayerID);
                    if (manageTeams && controller.Team != Team.Spectator)
                        player.ChangeTeam(Team.Spectator);
                    continue;
                }

                // Team switches and respawns can take several frames to create a live pawn.
                if (controller.Team is not (Team.T or Team.CT))
                {
                    Release(player.PlayerID);
                    if (manageTeams) player.ChangeTeam(Team.CT);
                    continue;
                }
                if (!player.IsAlive)
                {
                    Release(player.PlayerID);
                    if (manageTeams) player.Respawn();
                    continue;
                }
                if (player.PlayerPawn is not { IsValidEntity: true, Identity: { } identity, Team: Team.T or Team.CT } pawn)
                    continue;

                Hold(player, pawn, identity.EntityHandle.Raw);
                if (pawn.AbsOrigin is { } origin && origin.DistanceSquared(start.Origin) <= 1f) ready++;
            }

            var phase = _clock.Update(now, ready, queue.Entries.Count);
            if (phase == StartPhase.Cancelled)
            {
                Cancel();
                return;
            }
            if (phase == StartPhase.Gathering)
            {
                _lastSecond = -1;
                if (now >= _nextDraw)
                {
                    core.PlayerManager.SendCenterHTML($"正在集合选手  {ready} / {queue.Entries.Count}", 350);
                    _nextDraw = now + 250;
                }
                return;
            }

            int seconds = _clock.Seconds;
            if (phase == StartPhase.Go)
            {
                timer.Reset();
                Results = new MatchResults(queue.Entries);
                _guard = new StartZoneGuard(core, queue);
                _guard.Begin();
                StopHolding();
                Running = true;
                core.PlayerManager.SendCenterHTML(StartClock.Message(0), 1500);
                core.PlayerManager.SendChat($"{Helper.ChatColors.Green}比赛开始！");
                return;
            }

            if (seconds != _lastSecond || now >= _nextDraw)
            {
                core.PlayerManager.SendCenterHTML(StartClock.Message(seconds), 350);
                _lastSecond = seconds;
                _nextDraw = now + 250;
            }
        }
        catch (Exception ex)
        {
            core.Logger.LogError(ex, "Match countdown failed. Releasing players.");
            Cancel();
        }
    }

    private void Cancel()
    {
        StopHolding();
        aborted();
    }

    private void Hold(IPlayer player, CCSPlayerPawn pawn, uint raw)
    {
        int slot = player.PlayerID;
        if (!_held.TryGetValue(slot, out var state) || state.Session != player.SessionId || state.Pawn.Raw != raw)
        {
            Release(slot);
            if (!player.IsFakeClient)
            {
                player.ExecuteCommand("kz_stop");
                if (queue.Rules.ModeCommand is { } mode) player.ExecuteCommand(mode);
            }
            var move = pawn.MoveType;
            var actual = pawn.ActualMoveType;
            // A ladder or noclip state at the old position must not carry over to the start.
            if (move is MoveType_t.MOVETYPE_LADDER or MoveType_t.MOVETYPE_NOCLIP)
            {
                move = actual = MoveType_t.MOVETYPE_WALK;
            }
            _held[slot] = new Held(player.SessionId, new CHandle<CCSPlayerPawn>(raw), move, actual);
            player.Teleport(start.Origin, start.Angles, Vector.Zero);
        }
        else if (pawn.AbsOrigin is { } pos && pos.DistanceSquared(start.Origin) > 0.25f ||
                 pawn.AbsVelocity.LengthSquared() > 0.01f)
        {
            // Checkpoint teleports and external velocity changes cannot grant a head start.
            player.Teleport(start.Origin, null, Vector.Zero);
        }

        if (pawn.MoveType != MoveType_t.MOVETYPE_NONE || pawn.ActualMoveType != MoveType_t.MOVETYPE_NONE)
        {
            pawn.MoveType = pawn.ActualMoveType = MoveType_t.MOVETYPE_NONE;
            pawn.MoveTypeUpdated();
        }
    }

    public void Release(int slot)
    {
        if (Running) _guard?.Forget(slot);
        if (!_held.Remove(slot, out var state)) return;
        try
        {
            if (state.Pawn.IsValid && state.Pawn.Value is { IsValidEntity: true } pawn &&
                pawn.MoveType == MoveType_t.MOVETYPE_NONE)
            {
                pawn.MoveType = state.Move;
                pawn.ActualMoveType = state.Actual;
                pawn.MoveTypeUpdated();
            }
        }
        catch (Exception ex)
        {
            core.Logger.LogError(ex, "Failed to restore movement for player {Slot}", slot);
        }
    }

    private void StopHolding()
    {
        if (!_active) return;
        _active = false;
        try
        {
            core.Event.OnTick -= Tick;
        }
        finally
        {
            foreach (int slot in _held.Keys.ToArray()) Release(slot);
        }
    }

    public void Dispose()
    {
        StopHolding();
        _guard?.Dispose();
        _guard = null;
        timer.Dispose();
    }
}

using SwiftlyS2.Shared.Misc;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.SchemaDefinitions;
using Sws2Cs2Match.Services;

namespace Sws2Cs2Match;

public partial class Sws2Cs2Match
{
    private Guid _ruleCommand;
    private Guid _ruleChat;
    private readonly Dictionary<int, Guid> _spectate = [];

    private HookResult FilterRaceCommand(int slot, string input, bool chat)
    {
        if (_race == null || _queue == null || !_queue.Rules.Blocked(input, chat) ||
            Core.PlayerManager.GetPlayer(slot) is not { IsValid: true } player ||
            !_queue.Registered(slot, player.SessionId, player.SteamID, player.IsFakeClient))
            return HookResult.Continue;

        player.SendChat($"本场规则为 {_queue.Rules.Summary}，比赛期间禁止此操作。");
        return HookResult.Stop;
    }

    private void LockRegistration()
    {
        if (_race != null || _queue == null) return;
        _queue.Locked = !_queue.Locked;
        _revision++;
        Core.PlayerManager.SendChat(_queue.Locked ? "管理员已锁定报名。" : "报名已重新开放，输入 !bl 参赛。");
    }

    private void SetRules(MatchRules rules)
    {
        if (_race != null || _queue == null || _queue.Rules == rules) return;
        _queue.Rules = rules;
        _revision++;
        Core.PlayerManager.SendChat($"比赛规则已调整为 {rules.Summary}。");
    }

    private IPlayer? ResolveRunner(Runner runner)
    {
        var player = Core.PlayerManager.GetPlayer(runner.Slot);
        return player is { IsValid: true } && player.SessionId == runner.Session &&
            player.SteamID == runner.SteamId && player.IsFakeClient == runner.Bot &&
            _queue?.Contains(runner) == true ? player : null;
    }

    private void RemoveRunner(IPlayer admin, Runner runner)
    {
        if (_queue == null || !_queue.Contains(runner)) return;
        if (_race != null && _queue.Entries.Count == 1)
        {
            admin.SendChat("只剩最后一名选手，请直接结束本场。");
            return;
        }
        var target = ResolveRunner(runner);
        _race?.Results?.Remove(runner);
        _queue.Remove(runner.Slot);
        _revision++;
        _hud?.Forget(runner.Slot);
        _race?.Release(runner.Slot);
        if (target != null)
        {
            if (!target.IsFakeClient) target.SendChat("管理员已将你移出本场比赛。");
            if (_race != null)
            {
                if (!target.IsFakeClient) target.ExecuteCommand("kz_stop");
                target.ChangeTeam(Team.Spectator);
            }
        }
        admin.SendChat($"已移除选手 {runner.Name}。");
    }

    private void Spectate(IPlayer admin, Runner runner)
    {
        if (_queue == null || runner.Slot == admin.PlayerID || ResolveRunner(runner) is not { IsAlive: true })
        {
            admin.SendChat("无法观战自己或未存活的选手。");
            return;
        }
        if (_race != null && StateFor(admin).Joined)
        {
            admin.SendChat("你正在参赛，切换观战会中断跑图。");
            return;
        }
        var queue = _queue;
        var race = _race;
        int slot = admin.PlayerID;
        ulong session = admin.SessionId;
        Guid token = _spectate[slot] = Guid.NewGuid();
        if (admin.Controller.Team != Team.Spectator) admin.ChangeTeam(Team.Spectator);
        void Apply(int retries)
        {
            if (_spectate.GetValueOrDefault(slot) != token) return;
            _spectate.Remove(slot);
            if (_queue != queue || _race != race || Core.PlayerManager.GetPlayer(slot) is not { IsValid: true } viewer ||
                viewer.SessionId != session || !CanControl(viewer) || viewer.Controller is not { IsValidEntity: true } controller) return;
            if (ResolveRunner(runner) is not { IsAlive: true, PlayerPawn: { IsValidEntity: true } pawn })
            {
                viewer.SendChat("选手已离线或未存活。");
                return;
            }
            if (controller.Team != Team.Spectator || controller.ObserverPawn.Value?.ObserverServices is not { } observer)
            {
                if (retries == 0) { viewer.SendChat("切换观战超时，请重试。"); return; }
                _spectate[slot] = token;
                Core.Scheduler.NextTick(() => Apply(retries - 1));
                return;
            }
            observer.ObserverMode = 4;
            observer.ObserverLastMode = (ObserverMode_t)0;
            observer.ObserverTarget.Value = pawn;
            observer.ObserverModeUpdated();
            observer.ObserverTargetUpdated();
            controller.DesiredObserverMode = 4;
            controller.DesiredObserverTarget.Value = pawn;
            viewer.SendChat($"正在观战 {runner.Name}。");
        }
        Core.Scheduler.NextTick(() => Apply(16));
    }
}

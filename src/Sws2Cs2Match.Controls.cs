using SwiftlyS2.Shared.Players;
using Sws2Cs2Match.Services;
using Sws2Cs2Menus.Contracts;

namespace Sws2Cs2Match;

public partial class Sws2Cs2Match
{
    private sealed record OpenPanel(ulong Session, IMenuDefinition Menu, ControlState State, PanelView View, Runner? Selected);
    private readonly Dictionary<int, OpenPanel> _panels = [];
    private CancellationTokenSource? _refresh;
    private Guid _panelCommand;
    private int _revision;
    private Runner[]? _previous;

    private void LoadControls()
    {
        Core.Event.OnClientKeyStateChanged += HoldKey;
        Core.Event.OnCustomHudClicked += ControlClick;
        Core.Event.OnClientPutInServer += HideControlsFromNewClient;
        _panelCommand = Core.Command.RegisterCommand("matchpanel", context =>
        {
            if (GetMatchAdmin(context) is { } admin) TogglePanel(admin);
        }, registerRaw: true, permission: "", helpText: "打开或关闭比赛控制面板");
        _refresh = Core.Scheduler.RepeatBySeconds(0.25f, RefreshPanels);
    }

    private bool OwnsPanel(IPlayer player, IMenuService menus) =>
        _panels.TryGetValue(player.PlayerID, out var panel) && panel.Session == player.SessionId &&
        (_rails.TryGetValue(player.PlayerID, out var hud)
            ? hud.Valid && Bound(player) && !menus.IsOpen(player)
            : ReferenceEquals(menus.GetCurrentMenu(player), panel.Menu));

    private void TogglePanel(IPlayer player)
    {
        if (_menus is not { IsAvailable: true } menus)
        {
            player.SendChat("比赛面板暂不可用，请检查 sws2-cs2menus。");
            return;
        }
        if (OwnsPanel(player, menus))
        {
            ClosePanel(player, menus);
            return;
        }
        ShowPanel(player, menus, PanelView.Home, true);
    }

    private ControlState StateFor(IPlayer admin)
    {
        var stage = _race != null ? (_race.Running ? MatchStage.Running : MatchStage.Starting) :
            _queue != null ? MatchStage.Registration : _previous != null ? MatchStage.Ended : MatchStage.Idle;
        return new(stage, _revision, _queue?.Entries.Count ?? _previous?.Length ?? 0,
            _queue?.Registered(admin.PlayerID, admin.SessionId, admin.SteamID, false) == true,
            _plates?.TestMode == true, _start.HasValue, _race?.Seconds ?? -1,
            _queue?.Version ?? 0, _queue?.Locked ?? false, _queue?.Rules ?? default);
    }

    private void RefreshPanels()
    {
        _race?.Collect();
        if (_race?.Results?.Complete == true)
        {
            EndRace(true);
            return;
        }
        if (_panels.Count == 0) return;
        if (_menus is not { IsAvailable: true } menus)
        {
            foreach (int slot in _rails.Keys.ToArray()) ReleaseHold(slot);
            _panels.Clear();
            return;
        }
        foreach (var (slot, panel) in _panels.ToArray())
        {
            if (Core.PlayerManager.GetPlayer(slot) is not { IsValid: true } player || !OwnsPanel(player, menus))
            {
                ReleaseHold(slot);
                _panels.Remove(slot);
                continue;
            }
            var state = StateFor(player);
            if (!CanControl(player))
            {
                Unbind(slot);
                ClosePanel(player, menus);
                continue;
            }
            if (!_rails.ContainsKey(slot) && panel.State.ShouldReleaseInput(state))
            {
                ClosePanel(player, menus);
                continue;
            }
            if (state == panel.State) continue;
            bool keepView = panel.State.ValidFor(state, panel.View);
            ShowPanel(player, menus, keepView ? panel.View : PanelView.Home, selected: keepView ? panel.Selected : null);
        }
    }

    private void ShowPanel(IPlayer admin, IMenuService menus, PanelView view, bool opening = false, Runner? selected = null)
    {
        var state = StateFor(admin);
        string title = view switch
        {
            PanelView.Registration => $"报名管理 · {state.Title}",
            PanelView.Rules => "比赛规则与起点",
            PanelView.Mode => "选择比赛模式",
            PanelView.Type => "选择比赛类型",
            PanelView.Runner => selected?.Name ?? "选手管理",
            PanelView.ConfirmRemove => "确认移除选手？",
            PanelView.ConfirmRestart => "确认重赛并清除本轮计时？",
            PanelView.Roster => state.Stage == MatchStage.Ended ? "上场选手名单" : "参赛选手",
            PanelView.ConfirmStart => "确认集合选手？",
            PanelView.ConfirmStop => state.Test && state.Stage != MatchStage.Running ? "确认退出测试？" : "确认结束本场？",
            _ => $"比赛控制  ·  {state.Title}"
        };
        var confirm = view is PanelView.ConfirmStart or PanelView.ConfirmStop or PanelView.ConfirmRestart or PanelView.ConfirmRemove;
        long openedAt = Environment.TickCount64;
        var builder = menus.CreateMenu(title).Id($"match.control.{view}")
            .Layout(confirm ? MenuLayout.Confirmation : MenuLayout.List)
            .ShowBack(false).ShowClose().CloseOnSelect(false).PageSize(5)
            .Comment($"{Core.Engine.GlobalVars.MapName}   /   {(state.Test ? "Bot 测试" : "CS2KZ")}   /   {state.Count} 人   ·   !matchpanel 收起");

        void Button(string id, string text, string hint, Action<IPlayer> action,
            bool enabled = true, bool destructive = false)
        {
            builder.AddOption(option => option.Id(id).Text(text).Comment(hint).Disabled(!enabled)
                .Tag(new MenuOptionAppearance("", destructive))
                .OnSelected(context =>
                {
                    var player = context.Player;
                    if (!enabled || !player.IsValid || !menus.IsAvailable || !OwnsPanel(player, menus) ||
                        !ReferenceEquals(context.Menu, _panels[player.PlayerID].Menu)) return;
                    if (!CanControl(player, true))
                    {
                        ClosePanel(player, menus);
                        return;
                    }
                    var current = StateFor(player);
                    if (!state.ValidFor(current, view))
                    {
                        player.SendChat("比赛状态已变化，请重新确认。");
                        ShowPanel(player, menus, PanelView.Home);
                        return;
                    }
                    // Ignore the second click of a double-click that opened the confirmation.
                    if (confirm && id != "cancel" && Environment.TickCount64 - openedAt < 350) return;
                    action(player);
                    RefreshPanels();
                }));
        }

        void Home(IPlayer p) => ShowPanel(p, menus, PanelView.Home);
        void Open(PanelView next, Runner? target = null) => ShowPanel(admin, menus, next, selected: target);
        void Back(PanelView next = PanelView.Home, string id = "home") =>
            Button(id, "‹  返回上一级", next switch
            {
                PanelView.Rules => "比赛规则与起点",
                PanelView.Roster => "选手管理",
                PanelView.Runner => selected?.Name ?? "选手详情",
                _ => "比赛控制"
            }, _ => Open(next, next == PanelView.Runner ? selected : null));
        void Roster() => Button("roster", $"选手管理  ·  {state.Count} 人",
            state.CanStop ? "查看名单、观战或移除选手" : "查看上场报名顺位和 SteamID64",
            _ => Open(PanelView.Roster), state.Count > 0);
        void Stop() => Button("stop", state.Test && state.Stage != MatchStage.Running ? "退出 Bot 测试" : "结束本场",
            state.Stage == MatchStage.Running ? "公布排名和用时，未完成者显示未完赛" : state.Test ? "清除测试队列，恢复测试前的准备状态" : "解除冻结，关闭名牌和起点保护",
            _ => Open(PanelView.ConfirmStop), destructive: true);

        if (view == PanelView.Registration)
        {
            Back();
            Button("lock", state.Locked ? "重新开放报名" : "锁定报名", "保留已报名选手，只控制新报名",
                _ => { LockRegistration(); Open(PanelView.Registration); });
            Button("join", state.Joined ? "你已报名" : "我也参赛", "未报名的管理员开赛后进入观战",
                p => Join(p, false), !state.Joined && !state.Locked);
            if (state.Test)
                Button("bot", "添加一名 Bot", "加入一个尚未报名的存活 Bot", p => Join(p, true), !state.Locked);
            else
                Button("test", "切换到 Bot 测试", "暂存当前名单、规则与起点", p => SetTest(p, true));
        }
        else if (view == PanelView.Rules)
        {
            Back();
            Button("mode", $"比赛模式  ·  {state.Rules.ModeName}", "不限、CKZ 或 VNL", _ => Open(PanelView.Mode));
            Button("type", $"比赛类型  ·  {state.Rules.Type}", "PRO 禁止检查点传送，NUB 允许", _ => Open(PanelView.Type));
            Button("origin", state.ManualStart ? "重新设置起点" : "设当前位置为起点",
                state.ManualStart ? "点击覆盖起点和朝向" : "默认查找地图起点", SetStart);
        }
        else if (view == PanelView.Mode)
        {
            Back(PanelView.Rules);
            foreach (var mode in Enum.GetValues<MatchMode>())
            {
                var rules = state.Rules with { Mode = mode };
                Button($"mode{mode}", rules.ModeName, mode == MatchMode.Any ? "沿用选手当前模式" : $"集合时切换至 {mode}",
                    _ => { SetRules(rules); Open(PanelView.Rules); }, state.Rules != rules);
            }
        }
        else if (view == PanelView.Type)
        {
            Back(PanelView.Rules);
            foreach (var type in Enum.GetValues<RaceType>())
            {
                var rules = state.Rules with { Type = type };
                Button($"type{type}", type.ToString(), type == RaceType.PRO ? "禁止检查点传送和撤销" : "允许检查点传送",
                    _ => { SetRules(rules); Open(PanelView.Rules); }, state.Rules != rules);
            }
        }
        else if (view == PanelView.Roster)
        {
            Back();
            IReadOnlyList<Runner> runners = _queue?.Entries ?? _previous ?? [];
            for (int i = 0; i < runners.Count; i++)
            {
                if (i > 0 && i % PanelLocation.RunnersPerPage == 0) Back(id: $"back{i}");
                var runner = runners[i];
                Button($"runner{i}", $"{i + 1:00}   {runner.Name}", runner.Bot ? "BOT" : $"SteamID64  {runner.SteamId}",
                    _ => Open(PanelView.Runner, runner), state.CanStop);
            }
        }
        else if (view == PanelView.Runner && selected != null)
        {
            Back(PanelView.Roster);
            Button("watch", "观战选手", "切换到观察者，以第一人称跟随", p => Spectate(p, selected),
                selected.Slot != admin.PlayerID && (state.Stage == MatchStage.Registration || !state.Joined));
            Button("remove", "移除选手", state.Stage == MatchStage.Registration ? "取消本次报名" : "取消参赛并移到观战席",
                _ => Open(PanelView.ConfirmRemove, selected), state.Stage == MatchStage.Registration || state.Count > 1, true);
        }
        else if (view == PanelView.ConfirmRemove && selected != null)
        {
            Back(PanelView.Runner, "cancel");
            Button("delete", $"确认移除 {selected.Name}", selected.Bot ? "BOT" : $"SteamID64  {selected.SteamId}",
                p => { RemoveRunner(p, selected); Home(p); }, destructive: true);
        }
        else if (confirm)
        {
            Back(id: "cancel");
            if (view is PanelView.ConfirmStart or PanelView.ConfirmRestart)
            {
                bool restart = view == PanelView.ConfirmRestart;
                Button("go", $"集合 {state.Count} 人并开始倒计时", $"{state.Rules.Summary} · 传送已报名选手，其他人观战，倒计时 10 秒。", p =>
                {
                    StartRace(p, restart);
                    if (_race == null) Home(p);
                }, restart ? state.Count > 0 : state.CanStart);
            }
            else
                Button("finish", state.Test && state.Stage != MatchStage.Running ? "确认退出测试" : "确认结束本场", "停止当前流程，恢复正常起点触发。",
                    p => { if (state.Test && state.Stage != MatchStage.Running) SetTest(p, false); else StopRace(p); }, state.CanStop, true);
        }
        else if (!state.CanStop)
        {
            Button("prepare", state.Stage == MatchStage.Ended ? "开启下一场报名" : "开放比赛报名",
                "显示头顶名称和左侧队列，玩家输入 !bl 加入", Prepare);
            Button("test", "进入 Bot 测试", "建立独立报名队列，可添加存活 Bot", p => SetTest(p, true));
            if (state.Stage == MatchStage.Ended) Roster();
        }
        else if (state.Stage == MatchStage.Registration)
        {
            Button("start", "开始比赛", state.CanStart ? "确认选手人数并集合到起点" : "等待选手报名",
                _ => Open(PanelView.ConfirmStart), state.CanStart);
            Button("entry", "报名管理", state.Locked ? "已锁定 · 重新开放报名" : "锁定报名、自己参赛、Bot 测试", _ => Open(PanelView.Registration));
            Roster();
            Button("rules", "比赛规则与起点", state.Rules.Summary, _ => Open(PanelView.Rules));
            Stop();
        }
        else
        {
            if (state.CanResume)
                Button("resume", "取消开赛并恢复报名", "解除冻结并重新开放报名", _ => ResumePreparation(true));
            Roster();
            Button("restart", "重新开始比赛", $"保留名单、起点和规则 · {state.Rules.Summary}",
                _ => Open(PanelView.ConfirmRestart), state.Count > 0);
            Stop();
        }

        var menu = builder.Build();
        if (_rails.TryGetValue(admin.PlayerID, out var hud))
        {
            hud.DrawQueue(_hud?.PageFor(admin.PlayerID) ?? 0, _hud == null ? 0 : _queue?.Pages ?? 0);
            hud.Draw(menu, Core.Engine.GlobalVars.MapName, state, view);
            _panels[admin.PlayerID] = new(admin.SessionId, menu, state, view, selected);
            return;
        }
        var result = opening ? menus.Open(admin, menu) : menus.ReplaceCurrent(admin, menu);
        if (result == MenuOpenResult.Opened)
            _panels[admin.PlayerID] = new(admin.SessionId, menu, state, view, selected);
        else admin.SendChat("比赛控制面板打开失败，请检查菜单服务。");
    }

    private void ClosePanel(IPlayer player, IMenuService menus)
    {
        if (_rails.ContainsKey(player.PlayerID)) ReleaseHold(player.PlayerID);
        else if (OwnsPanel(player, menus)) menus.Close(player);
        _panels.Remove(player.PlayerID);
    }

    private void CloseControls()
    {
        foreach (int slot in _bindings.Keys.ToArray()) Unbind(slot);
        if (_menus is { IsAvailable: true } menus)
            foreach (int slot in _panels.Keys.ToArray())
                if (Core.PlayerManager.GetPlayer(slot) is { IsValid: true } player) ClosePanel(player, menus);
        _panels.Clear();
    }

    private void UnloadControls()
    {
        Core.Event.OnClientKeyStateChanged -= HoldKey;
        Core.Event.OnCustomHudClicked -= ControlClick;
        Core.Event.OnClientPutInServer -= HideControlsFromNewClient;
        _refresh?.Cancel();
        Core.Command.UnregisterCommand(_panelCommand);
        CloseControls();
    }
}

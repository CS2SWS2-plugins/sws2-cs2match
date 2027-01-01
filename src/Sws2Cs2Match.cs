using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Commands;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.Plugins;
using Sws2Cs2Admin.Contracts;
using Sws2Cs2Match.Services;
using Sws2Cs2Menus.Contracts;

namespace Sws2Cs2Match;

public partial class Sws2Cs2Match(ISwiftlyCore core) : BasePlugin(core)
{
    private IAdminService? _admins;
    private Guid _command;
    private Guid _testCommand;
    private Guid _joinCommand;
    private Guid _startCommand;
    private Guid _setStartCommand;
    private Guid _stopCommand;
    private StartPoint? _start;
    private StartPoint? _suspendedStart;
    private RaceStart? _race;
    private IMenuService? _menus;
    private MatchQueue? _queue;
    private MatchQueue? _suspendedQueue;
    private QueueHud? _hud;
    private Nameplates? _plates;

    public override void Load(bool hotReload)
    {
        _command = Core.Command.RegisterCommand("match", OnMatch, registerRaw: true,
            permission: "", helpText: "开启比赛并启用长按 E，off 结束比赛");
        _testCommand = Core.Command.RegisterCommand("matchtest", OnMatchTest, registerRaw: true,
            permission: "", helpText: "切换 Bot 测试模式 (on/off)");
        _joinCommand = Core.Command.RegisterCommand("bl", OnJoin, registerRaw: true,
            permission: "", helpText: "报名参加 KZ 比赛");
        _startCommand = Core.Command.RegisterCommand("matchstart", OnStart, registerRaw: true,
            permission: "", helpText: "集合已报名选手并开始十秒倒计时");
        _setStartCommand = Core.Command.RegisterCommand("matchsetstart", OnSetStart, registerRaw: true,
            permission: "", helpText: "将当前位置设为本场统一起点");
        _stopCommand = Core.Command.RegisterCommand("matchstop", OnStop, registerRaw: true,
            permission: "", helpText: "停止本场比赛并解除冻结");
        _ruleCommand = Core.Command.HookClientCommand((slot, input) => FilterRaceCommand(slot, input, false));
        _ruleChat = Core.Command.HookClientChat((slot, input, _) => FilterRaceCommand(slot, input, true));
        LoadControls();
        Core.Event.OnClientDisconnected += OnDisconnect;
        Core.Event.OnMapUnload += OnMapUnload;
    }

    public override void UseSharedInterface(IInterfaceManager interfaceManager)
    {
        _menus = interfaceManager.TryGetSharedInterface<IMenuService>(MenuServiceConstants.InterfaceKey, out var menus)
            ? menus : null;
        _admins = interfaceManager.TryGetSharedInterface<IAdminService>(AdminServiceConstants.InterfaceKey, out var admins)
            ? admins : null;
    }

    private IPlayer? GetMatchAdmin(ICommandContext context)
    {
        if (!context.IsSentByPlayer || context.Sender is not { IsValid: true, IsFakeClient: false } player)
        {
            return null;
        }

        return CanControl(player, true) ? player : null;
    }

    private bool CanControl(IPlayer player, bool notify = false)
    {
        if (!player.IsValid || player.IsFakeClient) return false;
        if (_admins is not { IsAvailable: true } admins)
        {
            if (notify) player.SendChat("管理员服务不可用，无法控制比赛。");
            return false;
        }

        if (!admins.IsAdmin(player.SteamID) || !admins.HasPermission(player, "sws2.admin.match"))
        {
            if (notify) player.SendChat("你没有控制比赛的权限。");
            return false;
        }

        return true;
    }

    private void OnMatchTest(ICommandContext context)
    {
        if (GetMatchAdmin(context) is not { } player)
        {
            return;
        }

        bool active = _plates?.TestMode == true;
        if (context.Args.Length != 1 || context.Args[0].ToLowerInvariant() is not ("on" or "off"))
        {
            player.SendChat($"Bot 测试模式当前{(active ? "开启" : "关闭")}。用法：!matchtest on 或 !matchtest off");
            return;
        }

        SetTest(player, context.Args[0].Equals("on", StringComparison.OrdinalIgnoreCase));
    }

    private void SetTest(IPlayer player, bool enable)
    {
        bool active = _plates?.TestMode == true;
        if (enable == active)
        {
            player.SendChat(enable ? "Bot 测试模式已开启。" : "Bot 测试模式已关闭。");
            return;
        }

        if (enable && _race != null)
        {
            player.SendChat("请先使用 !matchstop 结束本场比赛。");
            return;
        }

        if (enable)
        {
            if (_queue != null)
            {
                _suspendedQueue = _queue;
                _suspendedStart = _start;
            }
            _start = null;
            StartPreparation(new MatchQueue(), true);
            player.SendChat($"已开启 Bot 测试，已创建 {_plates!.Count} 个名牌。输入 !bl 报名，!bl bot 添加一名 Bot。");
        }
        else
        {
            var resume = _suspendedQueue;
            var resumeStart = _suspendedStart;
            ResetMatch();
            _start = resumeStart;
            if (resume != null) StartPreparation(resume, false);
            else CloseControls();
            player.SendChat(resume != null ? "已关闭测试，恢复比赛准备阶段。" : "已关闭测试，名牌和队列已移除。");
        }
    }

    private void StartPreparation(MatchQueue queue, bool testMode)
    {
        _hud?.Dispose();
        _plates?.Dispose();
        _previous = null;
        _revision++;
        _queue = queue;
        _plates = new Nameplates(Core, testMode);
        _plates.Start();
        _hud = new QueueHud(Core, queue, testMode, () => _menus, Bound, slot => _rails.GetValueOrDefault(slot));
        _hud.Start();
    }

    private void OnJoin(ICommandContext context)
    {
        if (!context.IsSentByPlayer || context.Sender is not { IsValid: true, IsFakeClient: false } player)
        {
            return;
        }
        bool bot = context.Args.Length == 1 && context.Args[0].Equals("bot", StringComparison.OrdinalIgnoreCase);
        if (context.Args.Length > 0 && (!bot || _plates?.TestMode != true))
        {
            player.SendChat("使用 !bl 报名参赛。");
            return;
        }
        if (bot && GetMatchAdmin(context) == null) return;
        Join(player, bot);
    }

    private void Join(IPlayer player, bool addBot)
    {
        if (addBot && _plates?.TestMode != true) return;
        if (_race != null)
        {
            player.SendChat("报名已截止。");
            return;
        }
        if (_queue == null || _hud == null)
        {
            player.SendChat("比赛尚未开放报名。");
            return;
        }

        if (_queue.Locked)
        {
            player.SendChat("管理员已锁定报名。");
            return;
        }

        IPlayer target = player;
        if (addBot)
        {
            var bot = Core.PlayerManager.GetAllPlayers().FirstOrDefault(p =>
                p.IsValid && p.IsFakeClient && p.IsAlive && p.PlayerPawn?.Team is Team.T or Team.CT &&
                !_queue.Entries.Any(e => e.Slot == p.PlayerID));
            if (bot == null)
            {
                player.SendChat("没有可报名的存活 Bot。");
                return;
            }
            target = bot;
        }

        if (!target.IsFakeClient && target.SteamID == 0)
        {
            player.SendChat("Steam 身份尚未就绪，请稍后重试。");
            return;
        }
        var runner = new Runner(target.PlayerID, target.SessionId, target.SteamID, target.IsFakeClient,
            NameplateLabel.Format(target.Name, target.IsFakeClient, target.PlayerID));
        if (!_queue.Join(runner, out int position))
        {
            player.SendChat($"你已报名，当前排在第 {position} 位。");
            return;
        }

        string who = runner.Bot ? runner.Name : "你";
        player.SendChat($"{who}已报名，当前排在第 {position} 位。");
        if (!_hud.Ready) player.SendChat("左侧 HUD 暂不可用，报名已保留。");
    }

    private void OnDisconnect(IOnClientDisconnectedEvent args)
    {
        _spectate.Remove(args.PlayerId);
        Unbind(args.PlayerId);
        _panels.Remove(args.PlayerId);
        _race?.Collect();
        _race?.Release(args.PlayerId);
        _queue?.Remove(args.PlayerId);
        _suspendedQueue?.Remove(args.PlayerId);
        _hud?.Forget(args.PlayerId);
    }

    private void OnMatch(ICommandContext context)
    {
        if (GetMatchAdmin(context) is not { } player) return;
        if (context.Args.Length == 1 && context.Args[0].Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            StopRace(player);
            return;
        }
        if (context.Args.Length != 0)
        {
            player.SendChat("使用 !match 开启比赛，!match off 结束比赛。");
            return;
        }
        if (_queue == null) Prepare(player);
        else BindControls(player);
    }

    private void Prepare(IPlayer player)
    {
        if (_race != null)
        {
            player.SendChat(_race.Running ? "比赛正在进行。" : "比赛正在集合或倒计时。");
            return;
        }
        if (_plates is not null)
        {
            player.SendChat(_plates.TestMode ? "请先使用 !matchtest off 关闭测试。" : "比赛已在准备阶段。");
            return;
        }

        if (_suspendedQueue is { } resume)
        {
            _start = _suspendedStart;
            _suspendedQueue = null;
            _suspendedStart = null;
            StartPreparation(resume, false);
            BindControls(player);
            Core.PlayerManager.SendChat("已恢复测试前的比赛报名。");
            return;
        }
        StartPreparation(new MatchQueue(), false);
        BindControls(player);
        Core.PlayerManager.SendChat($"{Helper.ChatColors.Red}管理员开启了比赛模式，使用!bl报名参赛");
    }

    private void OnSetStart(ICommandContext context)
    {
        if (GetMatchAdmin(context) is { } player) SetStart(player);
    }

    private void SetStart(IPlayer player)
    {
        if (_queue == null || _race != null)
        {
            player.SendChat("只能在比赛准备阶段设置起点。");
            return;
        }
        if (!player.IsAlive || player.PlayerPawn is not { IsValidEntity: true, AbsOrigin: { } origin } pawn)
        {
            player.SendChat("请先加入跑图并站在比赛起点。");
            return;
        }
        _revision++;
        _start = new StartPoint(origin, pawn.EyeAngles);
        player.SendChat("已将当前位置和朝向设为本场比赛起点。");
    }

    private void OnStart(ICommandContext context)
    {
        if (GetMatchAdmin(context) is { } player) StartRace(player);
    }

    private void StartRace(IPlayer admin, bool restart = false)
    {
        if (!restart && _race != null)
        {
            admin.SendChat(_race.Running ? "比赛正在进行。" : "比赛正在集合或倒计时。");
            return;
        }
        if (_queue == null || _plates == null)
        {
            admin.SendChat("请先使用 !match 开启比赛准备。");
            return;
        }
        if (!Core.PlayerManager.GetAllPlayers().Any(p => p.IsValid &&
            _queue.Registered(p.PlayerID, p.SessionId, p.SteamID, p.IsFakeClient)))
        {
            admin.SendChat("没有在线报名选手，无法开始比赛。");
            return;
        }
        if ((_race?.Origin ?? _start ?? StartPoint.Find(Core)) is not { } start)
        {
            admin.SendChat("未找到唯一的 KZ 起点。请站到起点，在「比赛规则与起点」中选择「设当前位置为起点」或输入 !matchsetstart。");
            return;
        }

        MatchTimer timer;
        try { timer = new MatchTimer(Core.GameFilesDirectory); }
        catch (Exception ex)
        {
            Core.Logger.LogWarning("比赛计时接口连接失败：{Reason}", ex.Message);
            admin.SendChat("无法获取官方成绩，请检查 meta list 中的 SWS2 Match Timer 和 CS2KZ。");
            return;
        }
        _hud?.Dispose();
        _hud = null;
        _revision++;
        _race?.Dispose();
        Core.PlayerManager.SendChat($"{(restart ? "重新开始比赛" : "正在集合选手")}，规则 {_queue.Rules.Summary}。");
        _race = new RaceStart(Core, start, _queue, timer, () => ResumePreparation(false));
        _race.Begin();
    }

    private void ResumePreparation(bool manual)
    {
        _revision++;
        _race?.Dispose();
        _race = null;
        if (_queue == null || _plates == null) return;
        _queue.Locked = false;
        _hud = new QueueHud(Core, _queue, _plates.TestMode, () => _menus, Bound, slot => _rails.GetValueOrDefault(slot));
        _hud.Start();
        Core.PlayerManager.SendChat(manual ? "管理员已取消开赛，已解除冻结并恢复报名。" : "选手未能全部到达起点，已解除冻结并恢复报名。");
    }

    private void OnStop(ICommandContext context)
    {
        if (GetMatchAdmin(context) is { } player) StopRace(player);
    }

    private void StopRace(IPlayer admin)
    {
        if (_queue == null)
        {
            if (_hud != null)
            {
                _hud.Dispose();
                _hud = null;
                Core.PlayerManager.SendChat("已收起本场成绩。");
            }
            else admin.SendChat("当前没有比赛。");
            return;
        }
        EndRace(false);
    }

    private void EndRace(bool automatic)
    {
        if (_queue == null) return;
        _race?.Collect();
        var standings = _race?.Results?.Rank();
        var rules = _queue.Rules;
        var suspended = _suspendedQueue;
        var origin = _suspendedStart;
        CloseControls();
        _previous = _queue.Entries.ToArray();
        ResetMatch();
        Core.PlayerManager.SendChat(automatic ? "全部参赛选手已完赛，比赛结束。" : "管理员已结束比赛模式。");
        if (standings is not { Length: > 0 }) return;
        if (suspended != null)
        {
            _suspendedQueue = suspended;
            _suspendedStart = origin;
            Core.PlayerManager.SendChat("输入 !match 恢复测试前的报名名单。");
        }
        var board = new MatchQueue { Rules = rules };
        foreach (var row in standings) board.Join(row.Player, out _);
        _hud = new QueueHud(Core, board, false, () => _menus, Bound, slot => _rails.GetValueOrDefault(slot), standings);
        _hud.Start();
    }

    private void OnMapUnload(IOnMapUnloadEvent args)
    {
        CloseControls();
        _previous = null;
        ResetMatch();
    }

    private void ResetMatch()
    {
        _revision++;
        _race?.Dispose();
        _race = null;
        _start = null;
        _plates?.Dispose();
        _plates = null;
        _hud?.Dispose();
        _hud = null;
        _queue = null;
        _spectate.Clear();
        _suspendedQueue = null;
        _suspendedStart = null;
    }

    public override void Unload()
    {
        Core.Command.UnhookClientCommand(_ruleCommand);
        Core.Command.UnhookClientChat(_ruleChat);
        UnloadControls();
        Core.Command.UnregisterCommand(_startCommand);
        Core.Command.UnregisterCommand(_setStartCommand);
        Core.Command.UnregisterCommand(_stopCommand);
        Core.Command.UnregisterCommand(_joinCommand);
        Core.Event.OnClientDisconnected -= OnDisconnect;
        Core.Command.UnregisterCommand(_testCommand);
        Core.Command.UnregisterCommand(_command);
        Core.Event.OnMapUnload -= OnMapUnload;
        _menus = null;
        _admins = null;
        ResetMatch();
    }
}

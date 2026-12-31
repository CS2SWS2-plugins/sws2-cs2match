using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Commands;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.Plugins;
using Sws2Cs2Admin.Contracts;
using Sws2Cs2Match.Services;

namespace Sws2Cs2Match;

public partial class Sws2Cs2Match(ISwiftlyCore core) : BasePlugin(core)
{
    private IAdminService? _admins;
    private Guid _command;
    private Guid _testCommand;
    private bool _resumeMatch;
    private Nameplates? _plates;

    public override void Load(bool hotReload)
    {
        _command = Core.Command.RegisterCommand("match", OnMatch, registerRaw: true,
            permission: "", helpText: "开启比赛准备阶段");
        _testCommand = Core.Command.RegisterCommand("matchtest", OnMatchTest, registerRaw: true,
            permission: "", helpText: "切换离线 Bot 测试模式 (on/off)");
        Core.Event.OnMapUnload += OnMapUnload;
    }

    public override void UseSharedInterface(IInterfaceManager interfaceManager)
    {
        _admins = interfaceManager.TryGetSharedInterface<IAdminService>(AdminServiceConstants.InterfaceKey, out var admins)
            ? admins : null;
    }

    private IPlayer? GetMatchAdmin(ICommandContext context)
    {
        if (!context.IsSentByPlayer || context.Sender is not { IsValid: true, IsFakeClient: false } player)
        {
            return null;
        }

        if (_admins is not { IsAvailable: true } admins)
        {
            player.SendChat("管理员服务不可用，无法开启比赛模式。");
            return null;
        }

        if (!admins.IsAdmin(player.SteamID) || !admins.HasPermission(player, "sws2.admin.match"))
        {
            player.SendChat("你没有开启比赛模式的权限。");
            return null;
        }

        return player;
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

        bool enable = context.Args[0].Equals("on", StringComparison.OrdinalIgnoreCase);
        if (enable == active)
        {
            player.SendChat(enable ? "Bot 测试模式已开启。" : "Bot 测试模式已关闭。");
            return;
        }

        if (enable)
        {
            _resumeMatch = _plates is not null;
            _plates?.Dispose();
            _plates = new Nameplates(Core, testMode: true);
            _plates.Start();
            player.SendChat($"已开启离线测试，已创建 {_plates.Count} 个名牌（含真人）。存活的 Bot 将显示模拟头像和名称。");
        }
        else
        {
            bool resume = _resumeMatch;
            ResetMatch();
            if (resume)
            {
                _plates = new Nameplates(Core);
                _plates.Start();
            }
            player.SendChat(resume ? "已关闭测试，恢复比赛准备阶段。" : "已关闭测试，名牌已移除。");
        }
    }

    private void OnMatch(ICommandContext context)
    {
        if (GetMatchAdmin(context) is not { } player)
        {
            return;
        }

        if (_plates is not null)
        {
            player.SendChat(_plates.TestMode ? "请先使用 !matchtest off 关闭测试。" : "比赛已在准备阶段。");
            return;
        }

        _plates = new Nameplates(Core);
        _plates.Start();
        Core.PlayerManager.SendChat($"{Helper.ChatColors.Red}管理员开启了比赛模式");
    }

    private void OnMapUnload(IOnMapUnloadEvent args) => ResetMatch();

    private void ResetMatch()
    {
        _plates?.Dispose();
        _plates = null;
        _resumeMatch = false;
    }

    public override void Unload()
    {
        Core.Command.UnregisterCommand(_testCommand);
        Core.Command.UnregisterCommand(_command);
        Core.Event.OnMapUnload -= OnMapUnload;
        _admins = null;
        ResetMatch();
    }
}

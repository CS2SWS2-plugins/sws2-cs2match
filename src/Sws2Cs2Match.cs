using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Commands;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.Plugins;
using Sws2Cs2Admin.Contracts;
using Sws2Cs2Match.Services;

namespace Sws2Cs2Match;

public partial class Sws2Cs2Match(ISwiftlyCore core) : BasePlugin(core)
{
    private IAdminService? _admins;
    private Guid _command;
    private Nameplates? _plates;

    public override void Load(bool hotReload)
    {
        _command = Core.Command.RegisterCommand("match", OnMatch, registerRaw: true,
            permission: "", helpText: "开启比赛准备阶段");
        Core.Event.OnMapUnload += OnMapUnload;
    }

    public override void UseSharedInterface(IInterfaceManager interfaceManager)
    {
        _admins = interfaceManager.TryGetSharedInterface<IAdminService>(AdminServiceConstants.InterfaceKey, out var admins)
            ? admins : null;
    }

    private void OnMatch(ICommandContext context)
    {
        if (!context.IsSentByPlayer || context.Sender is not { IsValid: true, IsFakeClient: false } player)
        {
            return;
        }

        if (_admins is not { IsAvailable: true } admins)
        {
            player.SendChat("管理员服务不可用，无法开启比赛模式。");
            return;
        }

        if (!admins.IsAdmin(player.SteamID) || !admins.HasPermission(player, "sws2.admin.match"))
        {
            player.SendChat("你没有开启比赛模式的权限。");
            return;
        }

        if (_plates is not null)
        {
            player.SendChat("比赛已在准备阶段。");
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
    }

    public override void Unload()
    {
        Core.Command.UnregisterCommand(_command);
        Core.Event.OnMapUnload -= OnMapUnload;
        _admins = null;
        ResetMatch();
    }
}

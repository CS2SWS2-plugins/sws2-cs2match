# sws2-cs2match

专为 CS2KZ 跑图比赛开发的 SwiftlyS2 插件。先加载 `sws2-cs2menus` 和 `sws2-cs2admin`，将比赛插件的 ZIP 解压到 `csgo/addons/swiftlys2/plugins/`，再加载 `sws2-cs2match`。

## 测试 !match

- 在管理员插件中给指定管理员或组授予 `sws2.admin.match`。已有 `sws2.admin.*` 的 Owner 可直接使用。权限以管理员服务每次查询的结果为准。
- 管理员在聊天栏输入 `!match` 后进入准备阶段，全服聊天栏以红字显示「管理员开启了比赛模式，使用!bl报名参赛」。
- 重复开启只提示操作者。换图或重载插件后重置。普通玩家、无权限管理员、机器人和服务端控制台不能开启，管理员服务不可用时也无法开启。
- 准备阶段只显示名牌并接受报名，不改变热身、回合、队伍或比分。

## 比赛报名与左侧 HUD

正常状态下不显示队列和头顶名称。`!match` 自动开启两者。任何已通过 Steam 验证的真人玩家（包括观战者）都可以在聊天中输入 `!bl` 报名。队列按报名顺序排列，重复输入只提示当前顺位。断线移出队列，重连需要重新报名。死亡、重生或转入观战保留报名。

所有玩家都能看到左侧队列，每页五人，超过一页每八秒轮换。新报名时切到该选手所在页。打开管理或地图菜单时，队列对该玩家暂时隐藏。面板只读，不捕获按键，底部沿用地图 HUD 的 E 图标，报名只需输入 `!bl`。

队列复用菜单插件默认的 `panorama/layout/custom_game/sws2cs2menus/menu.vxml_c` 与 `workshop_previews_v3`。在服务器控制台执行 `sw_hudstatus`，确认 `layoutReady=True` 和 `previewLayoutReady=True`。已挂载新版资源时无需重编工坊。缺少布局时报名仍有效，插件每五秒重新检查。只有旧布局时显示文字，更新 HUD 资源后请重载插件并让客户端重连。

首次显示参赛者时，服务器通过 HTTPS 访问 Steam 公开资料与头像 CDN，后台生成 72×72 头像。网络失败使用本地默认头像。只有左侧队列使用头像，头顶仍只显示名称。

## 单人 Bot 测试

测试模式默认关闭。使用与 `!match` 相同的管理员权限，无需先开启比赛。

1. 在服务器中添加 Bot，让它加入 T 或 CT 并存活。插件不会自行增删 Bot。
2. 在聊天栏输入 `!matchtest on`。真人和 Bot 都显示游戏内名称。提示的名牌总数包含本人，自己看不到自己的名牌。
3. 输入 `!bl` 自己报名，再用 `!bl bot` 每次添加一个未报名的存活 Bot。测试队列独立，头像在本地生成。靠近 Bot 观察名牌，再切换到自由观战。测试中可以加入新 Bot 或让 Bot 重生。
4. 输入 `!matchtest` 查看状态，`!matchtest off` 退出。若原本已开启比赛则恢复原报名队列，否则移除全部名牌和队列。换图和重载也会关闭测试模式。

Bot 只模拟参赛者的名牌和报名，不获得管理员权限，也不修改游戏账号、SteamID、队伍和 KZ 记录。

## 构建与发布

将 `sws2-cs2admin` 和 `sws2-cs2menus` 放在本仓库旁边，使用 .NET 10 SDK 执行以下命令。

```sh
dotnet restore sws2-cs2match.csproj
dotnet format sws2-cs2match.sln --verify-no-changes --no-restore --severity warn
dotnet build sws2-cs2match.csproj -c Release --no-restore -warnaserror
dotnet publish sws2-cs2match.csproj -c Release --no-build
```

本地安装包位于 `build/sws2-cs2match.zip`。推送 develop 或更新指向 main 的 PR 时，CI 检查格式和编译，通过后提供 Actions 测试包。同仓库 PR 还会生成预发布包。PR 由维护者手动合并或关闭，关闭时清理对应预发布包。

main 更新后自动发布正式包。首次为 v1.0.0，之后按最新正式标签递增补丁版本。

## CS2KZ 头顶名牌

开启 `!match` 后，存活的 T 和 CT 真人玩家头顶只显示游戏内名称。名牌绑定角色，对其他玩家和观战者开放，不向本人发送。中途加入、重生、改名和切换观战状态时自动更新。插件不修改 KZ 的计时、传送、碰撞或隐藏玩家设置。

每位玩家只使用一个世界文字实体。名牌直接读取游戏内名称，无需访问 Steam 社区或安装额外工坊资源。

实服验证时，请让两名玩家分别测试跑动、蹲跳和检查点传送，再让一人切换第一人称跟随和自由观战，观察另一名玩家的名牌。测试时先关闭 KZ 的隐藏玩家功能，确认名牌位置和字体正常，再分别测试隐藏设置。

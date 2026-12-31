# sws2-cs2match

专为 CS2KZ 跑图比赛开发的 SwiftlyS2 插件。先加载 `sws2-cs2admin`，将比赛插件的 ZIP 解压到 `csgo/addons/swiftlys2/plugins/`，再加载 `sws2-cs2match`。

## 测试 !match

- 在管理员插件中给指定管理员或组授予 `sws2.admin.match`。已有 `sws2.admin.*` 的 Owner 可直接使用。权限以管理员服务每次查询的结果为准。
- 管理员在聊天栏输入 `!match` 后进入准备阶段，全服聊天栏以红字显示「管理员开启了比赛模式」。
- 重复开启只提示操作者。换图或重载插件后重置。普通玩家、无权限管理员、机器人和服务端控制台不能开启，管理员服务不可用时也无法开启。
- 当前仅记录准备状态，不改变热身、回合、队伍或比分。

## 单人 Bot 测试

测试模式默认关闭。使用与 `!match` 相同的管理员权限，无需先开启比赛。

1. 在服务器中添加 Bot，让它加入 T 或 CT 并存活。插件不会自行增删 Bot。
2. 在聊天栏输入 `!matchtest on`。真人和 Bot 都使用本地彩色头像及游戏内名称，不访问 Steam。每个 Bot 按玩家槽位区分。提示的名牌总数包含本人，自己看不到自己的名牌。
3. 靠近 Bot 观察名牌，再切换到自由观战。测试中可以加入新 Bot 或让 Bot 重生。
4. 输入 `!matchtest` 查看状态，`!matchtest off` 退出。若原本已开启比赛则恢复正常比赛准备，否则移除全部名牌。换图和重载也会关闭测试模式。

Bot 只模拟参赛者的名牌展示，不获得管理员权限，也不修改游戏账号、SteamID、队伍和 KZ 记录。

## 构建与发布

将 `sws2-cs2admin` 放在本仓库旁边，使用 .NET 10 SDK 执行以下命令。

```sh
dotnet restore sws2-cs2match.csproj
dotnet format sws2-cs2match.sln --verify-no-changes --no-restore --severity warn
dotnet build sws2-cs2match.csproj -c Release --no-restore -warnaserror
dotnet publish sws2-cs2match.csproj -c Release --no-build
```

本地安装包位于 `build/sws2-cs2match.zip`。推送 develop 或更新指向 main 的 PR 时，CI 检查格式和编译，通过后提供 Actions 测试包。同仓库 PR 还会生成预发布包。PR 由维护者手动合并或关闭，关闭时清理对应预发布包。

main 更新后自动发布正式包。首次为 v1.0.0，之后按最新正式标签递增补丁版本。

## CS2KZ 头顶名牌

开启 `!match` 后，存活的 T 和 CT 真人玩家头顶显示名称和 Steam 头像。名牌绑定角色，对其他玩家和观战者开放，不向本人发送。中途加入、重生、改名和切换观战状态时自动更新。插件不修改 KZ 的计时、传送、碰撞或隐藏玩家设置。

服务器通过 HTTPS 请求 Steam 公开资料和头像，使用玩家的 SteamID64，无需 API 密钥。首次加载时先显示游戏内名称和本地头像，成功后换成 Steam 资料名和头像。网络超时或请求错误时等待 5 秒重试一次，仍失败则保留本地显示并记录简短警告。头像缩为 16×16 像素，最多使用六层等宽字符，加上名称每位玩家最多占用七个世界文字实体。无需安装额外工坊资源。

实服验证时，请让两名玩家分别测试跑动、蹲跳和检查点传送，再让一人切换第一人称跟随和自由观战，观察另一名玩家的名牌。测试时先关闭 KZ 的隐藏玩家功能，确认名牌位置和头像字体正常，再分别测试隐藏设置。

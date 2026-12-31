# sws2-cs2match

适用于 SwiftlyS2 的 CS2 比赛准备插件。先加载 `sws2-cs2admin`，将比赛插件的 ZIP 解压到 `csgo/addons/swiftlys2/plugins/`，再加载 `sws2-cs2match`。

## 测试 !match

- 在管理员插件中给指定管理员或组授予 `sws2.admin.match`。已有 `sws2.admin.*` 的 Owner 可直接使用。权限以管理员服务每次查询的结果为准。
- 管理员在聊天栏输入 `!match` 后进入准备阶段，全服聊天栏以红字显示「管理员开启了比赛模式」。
- 重复开启只提示操作者。换图或重载插件后重置。普通玩家、无权限管理员、机器人和服务端控制台不能开启，管理员服务不可用时也无法开启。
- 当前仅记录准备状态，不改变热身、回合、队伍或比分。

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

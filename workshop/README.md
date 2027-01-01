本次升级沿用原工坊 ID。合并 panorama 后重新编译 queue128.css、control.xml、control.css，保留 queue128.xml 与菜单原有资源。超过五人时，长按 E，管理员通过右侧「比赛队列」箭头切换左侧页码，普通玩家使用左侧箭头。松开再按应保留各自页码，选手管理翻页不应改变左侧页码。

# 右侧管理员面板

将本目录的 panorama 合并进原 sws2cs2menus 工程。在 Workshop Tools 编译 layout/custom_game/sws2cs2match/control.xml 和 styles/custom_game/sws2cs2match/control.css。更新原条目并保留工坊 ID。确保服务器和客户端已挂载 control.vxml_c 及 control.vcss_c。

用管理员输入 `!match`，短按 E 不应打开面板，按住约 0.2 秒可点击右侧按钮，松开时鼠标和面板一起消失。观战和比赛中重复测试。用第二名玩家验证看不到管理员面板。执行 `!match off` 后按住 E 不再打开面板。

# 比赛队列高清头像

安装比赛插件后，现有 sws2cs2menus v3 布局可直接显示 72×72 预览。启用 128×128 预览需要更新一次原有 HUD 工坊条目。

1. 在 CS2 Workshop Tools 中打开当前 sws2cs2menus addon。保留原有 menu.xml、menu.css、workshop_previews_v3.css 和其他工坊资源。
2. 把本目录下的 panorama 合并到游戏目录 content/csgo_addons/sws2cs2menus/ 下。新增的两个文件分别位于 panorama/layout/custom_game/sws2cs2match/queue128.xml 和 panorama/styles/custom_game/sws2cs2match/queue128.css。保留其中的 sws2cs2match 目录名。
3. 编译新增 XML 和 CSS，确认生成 queue128.vxml_c 和 queue128.vcss_c。更新同一个工坊条目，保留现有 Workshop ID。
4. 服务器挂载新资源后重启，客户端重新连接。输入 !match，检查服务器日志出现「队列头像布局 128×128」，再输入 !bl。若仍显示 72×72，检查新增文件是否都已编译并挂载。若提示缺少 v3 预览资源，请检查 sw_hudstatus 的 previewLayoutReady。
5. 建议用真人测试头像，Bot 仅显示 BOT。检查断线补位、长按 E 翻页、打开菜单后返回和比赛开始时面板关闭。

服务器通过 CS2KZ 和 Steam 获取公开头像，使用 Steam 大图生成分层色块预览。不读取旧头像缓存。网络失败、账号不匹配或图片无效时显示「获取失败」。预览效果受客户端字体和 HUD 缩放影响。

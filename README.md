# Game Pet · 看屏军师桌宠

一个**浮在游戏窗口上**的桌面宠物：按一下热键，它抓一张你正在玩的游戏画面，你问一句，
它看着画面回答你——答案直接出现在宠物旁边的面板里。

不是录屏、不是直播、不是语音，就是「看一眼 + 回一句」，一分钟能用十次。

![桌宠与面板](evidence/gamepet-demo.png)

```
┌────────── 已有：DSH 桌面端 ──────────┐
│  模型 / 凭据 / 附件 / 提示词           │
│  dsh-game-pet 插件（大脑）             │
│    POST /game-pet/ask                 │
└──────────────▲───────────────────────┘
               │ 127.0.0.1 + token
┌──────────────┴───────────────────────┐
│  GamePet.exe（壳 / 脸）                │
│    透明置顶宠物窗 · WebView2 面板      │
│    PrintWindow 抓图 · 全局热键 · 托盘  │
└───────────────────────────────────────┘
```

壳只负责「浮起来、抓一张、把话递进去、把回答画出来」；模型、key、提示词全留在 DSH。
这样**换模型/改提示词不用重编译**，改样式只改 HTML，换壳也不影响大脑。

## 目录

| 路径 | 作用 |
|---|---|
| `dsh-game-pet/` | DSH 插件（Host 半，Node ESM）：路由、提示词、面板页面、宠物素材 |
| `shell/` | 原生壳（C# / WinForms + WebView2），用系统自带 `csc.exe` 编译，无需 SDK |
| `tools/` | 素材生成、bridge 探针、GitHub 辅助脚本 |
| `evidence/` | 实测截图与采集证据 |
| `技术报告-桌宠看屏问答-v1.md` | 立项时的技术调研与取舍 |

## 跑起来

**1. 装插件**（一次性）

```powershell
# 在 DSH 里：plugin_manager install_bundle，target 指向本目录的 dsh-game-pet
```

装好后插件会把地址和令牌写到 `%DSH_HOME%\game-pet\bridge.json`。

**2. 编壳**

```powershell
pwsh -File shell\build.ps1
```

需要：Windows 10/11、.NET Framework 4.8（系统自带）、WebView2 Runtime（Win11 自带）。
`shell\lib` 里缺 DLL 时先跑 `pwsh -File tools\fetch-webview2.ps1`。

**3. 用**

- 双击 `shell\build\GamePet.exe`：宠物出现在右下角，托盘有图标。
- `Ctrl+Alt+G` 或点宠物：抓当前窗口 → 弹出面板 → 输入问题 → Enter。
- 拖动宠物换位置；右键出菜单；`Esc` 收面板。

命令行（调试用）：

```
GamePet.exe --panel                     启动后直接开面板
GamePet.exe --ask "现在该怎么调整？"      开面板并立刻提问
GamePet.exe --window fm                 锁定抓图目标为某个进程
GamePet.exe --save-capture out.jpg      把这一帧存下来
GamePet.exe --capture-first             只抓一张然后退出（排查抓图用）
```

## 它是怎么工作的

1. **抓图**：`PrintWindow(hwnd, hdc, PW_RENDERFULLCONTENT)`。这是让窗口「自己画到我的
   画布上」，所以宠物盖在游戏上面、或者游戏在后台，都能抓到。抓不到时依次退到
   `WM_PRINT` → 窗口 DC 的 `BitBlt` → 按窗口屏幕矩形读屏。
2. **递话**：壳把 JPEG（长边压到 1600）base64 后 POST 给插件，带 `x-game-pet-token`。
3. **看一眼**：插件 `attachments.saveImage()` 入库，拼成 `{type:'image'}` + 文本消息，
   交给 `llm.stream()`。模型默认跟随 DSH 的默认模型（当前 `deepseek-flash`，本身能读图）。
4. **回流**：插件把增量按 NDJSON 一行一条写回，壳边收边通过 WebView2 消息通道推给面板，
   面板把文字一个个补进气泡。

## 想改什么，改哪里

| 想改 | 改哪 | 要重启吗 |
|---|---|---|
| 说话风格 / 战术提示 | `dsh-game-pet/prompt.md`（或 `%DSH_HOME%\game-pet\prompt.md` 覆盖） | 不用，下次提问就生效 |
| 用哪个模型 | 插件 config 的 `provider`/`model`，留空则跟随 DSH 默认 | 重启 DSH |
| 面板长相 / 气泡样式 | `dsh-game-pet/web/assets/panel.css`、`panel.js` | 不用，刷新面板；浏览器打开 `/game-pet/ui` 可实时调样式 |
| 宠物形象 | `tools/make_sprites.py` 重画，或直接替换 `dsh-game-pet/web/assets/pet-*.png` | 不用，壳启动时会从插件拉最新素材 |
| 热键 / 抓图尺寸 / JPEG 质量 | `%LOCALAPPDATA%\GamePet\settings.json` | 重启壳 |
| 窗口行为（置顶、焦点、拖动） | `shell/src/PetWindow.cs` | 重编译 |

## 实测结论（2026-12-01）

真的抓了 FM2023 的画面、真的让模型看着它回答：

- 抓图：1707×1067 的 FM 窗口 → 压到 1600×1000 JPEG，约 190 KB；
- 提问：「我这套阵容打曼城，赛前该怎么针对？」
- 回答（流式，约 3 秒）提到了画面里的具体信息：右后卫缺人、塞斯卡 38 球做支点。

交互路径用窗口消息验证过（`node tools\probe-interaction.mjs hotkey|click`）：
热键和点宠物都能正确抓图并弹出面板。拖动、右键菜单这类要动真光标的还没验。

## 把插件挪了位置怎么办

插件是按**目录链接**装进 profile 的。如果你把这个仓库搬走或改名，需要在 DSH 里重新安装
（`plugin_manager` 的 `install_bundle` 指向新的 `dsh-game-pet` 目录），否则 DSH 启动时找不到它。

## 已知限制

- **抓不到独占全屏的游戏**。窗口化或无边框窗口化可以。
- **在 DSH 工作区目录里直接运行时抓图会是黑的**：从被沙箱接管的目录启动的进程拿不到
  DWM 的窗口内容（`PrintWindow` 返回假、画面全黑）。把 `GamePet.exe` 放到普通目录
  （例如 `%LOCALAPPDATA%\GamePet`）运行即可，这也是正常安装方式。
- 面板是**实心**的：WebView2 不能做逐像素透明的子窗口，所以宠物是原生分层窗口，
  面板是单独的不透明圆角窗。想做成「气泡直接贴在宠物身上」需要换 Electron 那一套。
- 面板出现时会**抢一次焦点**（要打字）。宠物本身永不抢焦点。
- 一次提问 = 一次无状态模型调用；面板会带上最近几轮问答作为上下文，但没有会话记忆。

## 下一步可以做的

- 会话化：把 `sessionId` 接进 `llm.stream`，让它记得你们聊过什么；
- 热键直接问、不用打字（语音转文字本地跑）；
- 抓图前自动切到「战术」页面之类的常见操作：目前只提示你切，没帮你点。

## 许可

代码 MIT。`web/assets` 里的蜜蜂是用 `tools/make_sprites.py` 现画的，没有第三方素材。
`shell/lib` 下的 WebView2 SDK 二进制归 Microsoft，按它们的许可随应用分发。

# 设计

两部分，都不依赖别的本地工具：

- `src/Plugin`：BepInEx 5 插件（net472，`AliceGearAssistant.dll`），在游戏进程内读状态、点界面、跑任务。
- `src/Launcher`：独立窗口程序（net48 WPF，`AliceGearAssistant.exe`），启动游戏、下发任务、看进度和日志、定时、看门。

## 原则

1. **后台**：不调用 `SetCursorPos`、`SendInput`、`SetForegroundWindow` 之类的系统接口。启动游戏后用不激活的方式最小化。
2. **与语言无关**：只按 C# 类型、序列化字段名、物体名、表 ID 判断，不读界面文字。
3. **只做玩家能做的操作**：走完整的射线检测和按下、松开、点击流程，等同于真人点按钮。不改数值，不伪造通信，不开调试开关，不绕过官方票券。
4. **不花付费货币**：见“保护”。
5. **诚实报告**：每个任务的结果只能是 `done`、`nothing`（没有可做的）、`locked`（未解锁）、`maintenance`、`skipped`（配置关闭，或这一轮提前结束没轮到、被手动停止）、`blocked`（要人处理，写明原因）、`failed`。没确认生效的不算 `done`。

## 插件

- 编译只引用 BepInEx、Harmony 和游戏目录里的 `UnityEngine*.dll`；游戏自己的类全部用反射按名字取，集中在 `Game/`。启动时自检，缺了哪个就停用用到它的任务，并在日志写明缺什么。
- `Input/`：虚拟指针 `VirtualPointer`。把游戏类里的 `UnityEngine.Input` 调用换成同签名替身（Harmony transpiler），并给输入模块装 `inputOverride`；切换页面后输入模块会重建，所以每次点击前都重装。只在点击的那几帧接管，其余时间原样转发，不影响玩家自己操作。
- `Ui/`：找按钮、射线检测、点击、长按、拖动、等待。被挡住就等，不硬点。点完必须看到页面、窗口或数据变化才算成功；重试有上限；消耗类动作不重发。
- `Safety/`：黑名单窗口和按钮，启动时逐个核对，有一个对不上就停用全部任务；运行中每帧比对付费货币余额，减少或读不到就立刻停掉整轮。
- `Tasks/`：任务，每个都能单独运行（运行器会先把游戏带回主页）。写法见 [writing-tasks.md](writing-tasks.md)。
  运行器每帧看有没有报错框，一出现就结束当前任务和整轮，不等任务自己超时。
- `Server/`：只监听 `127.0.0.1`。

## 插件与启动器的接口

插件启动后写 `BepInEx/plugins/AliceGearAssistant/runtime/session.json`：`{"port":int,"token":"…","pid":int,"version":"…","gameVersion":"…"}`。
所有请求要带请求头 `X-Token`；带 `Origin` 头的一律拒绝。UTF-8 JSON。
游戏正常退出时删掉这个文件；崩溃时会留下，启动器要核对 `pid`。
出错时状态码不是 200，内容是 `{"error":"中文说明"}`：400 参数不对，401 令牌不对，403 来源不对，404 没有这个接口，409 正忙，503 游戏主线程 10 秒没响应（多半是弹了系统消息框）。

| 请求 | 内容 |
|---|---|
| `GET /status` | `{"state":"idle|running|stopping","page":"…","scene":"…","loggedIn":bool,"current":{"task":"…","step":"…","startedAt":"ISO8601"}|null,"queue":["id"],"results":[Result],"selfCheck":[{"name":"…","ok":bool,"detail":"…"}]}` |
| `GET /tasks` | `[{"id":"…","name":"中文名","desc":"…","defaultOn":bool}]` |
| `GET /log?after=N` | `{"next":N,"lines":[{"n":int,"time":"…","level":"info|warn|error","text":"…"}]}` |
| `POST /run` | `{"tasks":["id"],"options":{"任务id":{"选项名":值}}}`，按给出的顺序跑，同一任务可以出现多次。忙时返回 409。成功返回 `{"ok":true}`，下同 |
| `POST /stop` | 当前动作收尾后停，20 秒还停不下来就强制放弃 |
| `POST /quit` | 空闲时正常退出游戏，忙时返回 409 |

`Result`：`{"task":"…","status":"见上","detail":"中文说明","startedAt":"…","seconds":float,"restart":bool}`。
`restart`（默认 false）：重启游戏后能接着跑。弹了断线、登录过期、数据换版本这类报错框，或者卡在标题、载入没有进展时是 true。启动器看到它，会关掉游戏重开，从这一项继续。维护、条款、账号异常、标题画面要求强制更新这些不写 true。
`status` 里的 `results` 是正在跑的或最近一轮的。

每轮结束写 `runtime/results/<yyyyMMdd>-<序号>.json`：
`{"startedAt":"…","finishedAt":"…","results":[Result],"gem":{"before":int|null,"after":int|null},"dailyMissions":[{"type":"daily|event","id":uint,"text":"游戏里的说明","progress":0~1,"goal":int,"endAt":Unix秒,"status":0|1|2}]|null}`。
`dailyMissions` 是这一轮最后一次读到的每日任务：`id` 是主数据键的哈希，`status` 0 没达成、1 达成没领、2 已领；没读过就是 null。

选项（都可以不写）：

| 选项 | 默认 | 作用 |
|---|---|---|
| `enter.followGuides` | true | 主页有新解锁功能的引导时，自动跟着走完 |
| `enter.fullDownload` | false | 标题阶段问要不要现在下载全部资源时选“是” |
| `auto_battle.stage` | 空 | 指定打哪一关，写主线关卡的表内 ID；空着就打最新能打的 |
| `auto_battle.switchParty` | true | 为了指定武器、指定角色的每日任务换编队 |
| `auto_battle.evenIfFull` | true | 金币、贝壳等到了持有上限也继续打，超出的会丢掉；关掉就停下报告 |
| `story.stages` | 10 | 推主线最多推几关 |
| `story.skipStory` | true | 剧情用官方的跳过按钮；关掉就一句一句点过去 |

## 启动器

`src/Launcher`，一个窗口，加一套命令行，两者用同一份流程（`Core/DailyRun.cs`）：
检查目录、BepInEx、插件 → 从 DMM 启动游戏并最小化 → 等 `session.json` → `POST /run` → 每秒看状态 → 需要时重启接着跑 → 可选 `POST /quit`。

- 点“安装”装插件和 BepInEx；插件和程序带的不一样时，下次启动游戏前自动更新。
- 任务顺序在 `Core/Plan.cs`：按下一节的顺序只留勾选的，插件新增而这里不认识的排在收尾（`mission_claim`、`inbox`、`verify`）之前。
- 重启接着跑：游戏进程没了，或结果里有 `restart`。最多 2 次。已有结果的任务不重跑，中断的那一项重做，所以任务开头都要先读数据，不能假设从零开始。
- 看门：类名 `#32770` 的系统消息框立刻提示；5 分钟没有进展给警告；10 分钟没有响应就结束这一轮并写明原因。不强行结束游戏进程。
- 每个要跑的任务在报告里都有一条，没轮到的写 `skipped` 和原因。
- 设置、日志、每轮报告在 `%LOCALAPPDATA%\AliceGearAssistant`（`settings.json`、`logs/`、`runs/`）；程序旁边有 `local/` 文件夹时改放那里。
- 插件和 BepInEx 官方压缩包嵌在 exe 里，`Core/Installer.cs` 负责装、修、卸：先写临时文件再一起换上，出错还原；装过什么记在插件目录的 `installed.json`，卸载只删记下的。游戏目录写不进时以管理员身份重开自己，并给 BepInEx 要写的几处放开普通用户权限，因为 DMM 用普通权限开游戏。提权进程做不成时，把原因写进 `--note` 指定的临时文件带回来。
- 和汉化（AliceGearZhCN）共用 BepInEx：谁装的记在谁的 `installed.json`。先卸载的一方如果发现对方还在，就把清单并进对方的记录，由最后卸载的一方删干净。
- 界面图片由 `Art/GameImages.cs` 从本机游戏的资源包里直接读：只认 Unity 2022.3 的格式，按名字取图，读不到返回 null。不写缓存，官方图片不进仓库和发布包，文档里也不放带官方图的截图。

命令行：`--run [任务id,…] [--exit] [--game 目录]`、`--check`、`--install`、`--uninstall`、`--help`。JSON 写到标准输出（被别的程序读取时非 ASCII 字符写成 `\u`），过程写到标准错误。

| 退出码 | 意思 |
|---|---|
| 0 | 全部完成（`done`、`nothing`、`locked`） |
| 1 | 有失败的，或没跑完、被停止 |
| 2 | 有要人处理的 |
| 3 | 维护中 |
| 4 | 没能开始：找不到游戏、没装插件、启动不了、插件没加载 |
| 5 | 游戏里已经有一轮在跑 |
| 64 | 参数不对 |

测试（`tests/Launcher.Tests`）用 `tests/FakeGame` 代替游戏：它用插件里真正的接口代码，任务是假的。环境变量 `AGA_LAUNCH_TARGET` 把启动地址换成假游戏，只给测试用。

## 每日任务

登录奖励和ギアオク在日本时间 15:00 换日，每日任务在日本时间 0:00 到期（实测接口返回的 `endAt`）。每天固定时间跑一次，两边都不会漏。顺序：

`enter`（进主页并清弹窗）→ `inbox` → `mission_claim` → `beginner_claim` → `free_gacha`（只点 `freePlayBtn_`）→ `gear_shop_free` → `analyze` → `auto_battle`（用掉每日戦術計画書）→ `analyze` → `mission_claim` → `inbox` → `verify`（读每日任务数据，逐条列出没完成的和原因）。

另有默认关闭的 `story`（推主线，用于新号解锁功能）。

- `beginner_claim`、`mission_claim`：领了会超过持有上限的不领，列在结果里。
- `free_gacha`：要自己选奖励的、能反复重抽的、在合集里的免费招募不抽，提示手动。
- `analyze`：一轮里第一次先放充电快的贝壳，后面那次放充电久的。
- `auto_battle`：只排每日票的张数，出击前再核对每一场用的都是每日票。指定武器的任务看的是编队里的装备，和打哪一关无关，所以是换编队，不是换关卡。同一章里有打过的关就打打过的，不替玩家推进没看的主线。
- `verify`：指定武器、解析、领奖没做完报 `blocked`；强化装备、多人任务、活动任务、指定角色本程序不替玩家做，指揮官モード、解析还没解锁时也做不了，这些只列出来，不影响 `done`。
- `story`：从最早没过的关卡往后推，顺着新手引导走；打输只重来一次，再输就放弃并报 `failed`。问答、小游戏、調査任務要手动。

## 复核后补充的要求

- 不用 `forcePress()` 和 `onClick.Invoke()`：它们绕过遮挡，弹窗关闭动画里会重复确认。
- 游戏自己会抢前台：`AppCoreInfo.setFullScreenEnableWindowControll` 末尾调用 `SetForegroundWindow`（关网页面板时触发）。任务运行期间用补丁跳过置前动作。
- 报错框 `GameRestarterDialog` 用 IMGUI 画，虚拟指针点不到：用 `IsValid` 识别，结果里写 `restart`，由启动器重启游戏后接着跑。
- 列表条目有的整条包着一个按钮（支援者），只为了按下的动画；有的里面另有小按钮（关卡的“查看报酬”）。点条目时按大小区分，只避开后者。
- 付费保护写在点击层：最上层是付费、续关、扩容或カラット招募窗口时，只允许点取消。
- 主线关卡的 `useAutoTicket=1`，没通关也能用指揮官モード；活动关多数是 2，要先通关。按字段判断，不写死。
- 坐标每次现算：装了汉化后对话框大小和按名称的排序会变。

# 更新、修复和卸载

## 从旧版直接更新

1. 退出游戏、旧助手和汉化安装器。只替换 `AliceGearAssistant.exe`，保留原来的 `local` 目录。原来没有这个目录时，程序继续用 `%LOCALAPPDATA%\AliceGearAssistant`。不要在新位置新建空的 `local` 来覆盖原设置。
2. 打开新助手，确认游戏目录后点“更新”。已经安装过的插件缺文件时点“修复”。不用先卸载。用“开始”或定时运行时如果游戏中的插件更新，程序会先停下，手动用旧安装器覆盖仍可能降级。请用最新的启动器重装后再开始。
3. 也装着旧汉化时，先更新助手，完成后再更新汉化。两边都更新后，可以任选先后卸载。旧安装器不会等另一边写完，也可能按旧清单删除当前配置，或把只有旧文件的文件夹当成在用的插件。**不要在这两次更新之间卸载、并行运行旧程序或用旧程序回装。**

已交付的助手 beta.1 至 beta.3 和部分旧汉化都没有现在的保护。进入新版之前若旧工具已经覆盖了原件，程序无法从空文件中还原内容。保留手上的备份，尤其是旧的 `doorstop_config.ini`、`*.zhcn-backup`、自定义汉化词库和助手的 `local` 文件夹。正常使用后产生的设置与日志有别于安装时文件，这是预期行为。

## 遇到问题怎么继续

| 看到的情况 | 下一步 |
|---|---|
| 操作中途退出、文件被占用或磁盘空间不足 | 先关掉占用文件的程序或腾出空间，使用同一版重试同一项操作。安装和卸载都可重试。 |
| 提示汉化操作尚未完成 | 回到对应汉化安装器完成上次操作，然后再试助手。助手不会替汉化运行未完成的步骤。 |
| 提示文件缺失或可能被隔离 | 先核对下载来源和校验值，再查看隔离区或保护历史。确认后点“修复”。持续被移除请保留提示和版本号，暂停重试。 |
| 提示其他组件、架构或路径冲突 | 记录提示中的路径。用该组件原有的工具修复或卸载相冲突的组件。目录联接应先还原为普通目录。请勿删掉整个插件目录。 |
| 提示没有安装记录、记录来自别处或没法确认引导归属 | 还要使用助手就重新安装。只想卸载时可以保留无法确认的引导。确定不再需要任何插件时，可先把 `winhttp.dll` 和 `doorstop_config.ini` 移到游戏目录外保管。 |
| 原件与备份不符 | 保留现在的文件和原备份，核对提示中的另存位置。找不到可靠原件时请用原软件或自己的备份恢复，不要用空文件补位。 |
| 旧汉化卸载后还有 `.zhcn-backup` | 确认没有插件还需要当前引导，先留好现用文件，再按原名称核对备份，只有确认备份是安装前的原件时才去掉末尾的 `.zhcn-backup`。 |

## 卸载后文件在哪里

- 启动器的 `settings.json`、`logs` 和 `runs` 留在上述原用户目录。游戏里生成的 `BepInEx/config/BepInEx.cfg`、`BepInEx/LogOutput.log` 和两份缓存也留在原处。正常写入不阻止卸载，不用旧日志覆盖新日志。
- 要换下的个人文件或运行记录会先保存到游戏目录的 `AliceGear-保留\<时间>\原相对路径`。助手每轮结果的相对路径是 `BepInEx\plugins\AliceGearAssistant\runtime\results`。多次操作后请看结果中的实际路径，核对再清理。
- 最小化静音偏好在同级的 `runtime\resident.json`。遇到会把遗留目录认作活动插件的旧汉化，助手会先把该文件移入上述保留目录。重装时原处没有设置且只有一份格式匹配的另存文件，才会自动放回。发现多份时，请按时间和内容核对后再决定用哪一份。
- 有其他插件、手装引导或归属不清时会保留 BepInEx。一个版本混用多份安装记录时，不会仅因引导字节与官方包相同就认领整套。手装或改过的插件、词包等不能靠文件名判断来源。卸载不代表所有历史文件都被删除。

## 兼容约定

`src/Launcher/known-files.txt` 是从历史实物逐件计算的相对路径和 SHA-256。两边各自保存同一份表与 `tests/upgrade-cases.json`，可脱离另一仓库编译。各自的新载荷以本版内嵌资源为准。旧表通过路径和内容识别文件，不单凭文件名、版本号、长度或别处同一段字节认领。对预装同版官方引导还要检查实际归属。

- 助手使用 `installed.json` 和 `installed.json.recovery`。清单的 `gameDir`、`loader`、`backup`、`originalHashes` 与汉化的 `GameDir`、`Loader`、`Backup`、`OriginalHashes` 配合。读旧记录需要同目录实物等依据。两份记录不一致时不按单方新增权限扩大删除范围，交接时保留其他字段。确定能还原的备份才替换当前文件。
- 同一 Windows 会话内，共用 `Local\AliceGear.Install.` 加游戏目录摘要的互斥锁。取绝对路径、去掉末尾分隔符、转大写，按 UTF-8 计算 SHA-256，使用大写十六进制。等待最多 60 秒。旧版本不参与锁。
- 按文件先写临时件再替换。意外退出后重新检查现场，按实际结果继续。不能识别的临时内容先保留。检测到另一边的 `.alicegear-zhcn.pending` 或 `.alicegear-zhcn.done` 先停止，由原安装器重试。强制结束进程、锁定和只读测试不等于真实断电、磁盘损坏或系统提权实测。

## 每次打包与复验

用 Windows、.NET SDK 和 Python 3.10 以上。在独立目录准备准确版本的原始 ZIP 或 EXE、BepInEx 5.4.21 的 x86 与 x64 包和真实游戏接口引用。不要把历史包、游戏文件、验收快照、日志或凭据提交到仓库。

1. 在 `tests/upgrade.py` 的 `HISTORY` 追加上一候选的**真实压缩包摘要**。保留不同内容的同号汉化安装器。`released_versions` 的未交付清单与实际发行状态同步。`PreviousVersion` 指紧邻的上一个构建版本，`PublishedVersion` 指玩家实际拿到的上一个版本。内部候选不能替代玩家版本。保留固定 beta.3 反例，并对最近交付版再次跑双向升级。
2. 用 `python -I -S -B -X utf8 release/known-files.py 归档目录 --out src/Launcher/known-files.txt` 从原始归档重算，使用 `--check` 可只检查。核实来源与表摘要，同步两边的判例文件及其中的 `table`。各自将这份文件以 `known-files.txt` 原名嵌入。发布说明使用 `release/更新内容.md`，正文从 `## 更新内容` 开始，每项独立一行。
3. 提交本地源码并保持工作区干净。下例中 `$refs` 是用于构建的本地游戏引用目录，`$managed` 是与游戏版本一致的托管程序集目录，`$history` 只放核验过的历史包，`$out` 选新的空目录。为离线编译预置 `lib/BepInEx_win_x64_5.4.23.6.zip` 和还原依赖。未传汉化候选只核对历史，不能据此认定两款新包联测通过。

```powershell
$env:AGA_GAME_DIR = $refs
& ./release/build.ps1 -Version 0.1.0-beta.9 -PreviousVersion 0.1.0-beta.8 -PublishedVersion 0.1.0-beta.3 -GameTypes $managed -HistoryDir $history -ZhHistoryDir $history -OutputDir $out
```

4. 脚本从本地提交重新编译，在 `构建-*` 保存受测 EXE、日志、资源指纹和源码归档。`复核-*` 固定测试脚本、运行器、旁边的 EXE、历史实物、候选包及内容表。先单独记下入口摘要，复验时从送审材料核对，不能在执行时从同一待验目录重新取一个值作基准。旧包只读副本留在本机。可以在第 3 步直接带 `-ZhCandidate` 和 `-ZhSha256`，或对同一冻结件按下例补验。

```powershell
if ((Get-FileHash -LiteralPath $entry -Algorithm SHA256).Hash -ne $expectedEntrySha) { throw '复核入口不符' }
& $entry -ZhCandidate $zh -Sha256 $expectedZhSha -Evidence $newEvidence
```

`$entry` 是冻结目录内的 `联合复核.ps1`，`$newEvidence` 每次用全新的目录。`-HistoryOnly` 可单独重跑历史，`-VerifyOnly` 仅核输入。修改任一候选后用新摘要重新验收，保留旧结果。

5. 复算 `frozen.json`、`embedded.json`、`history.json`、`result.json` 和 `coverage.json`。按 `matrix.json`、各场景的 `initial.json` 和 `final.json`、每次前后目录差异、`recovery.json` 与 `recovery/*.jsonl.gz` 查实际动作。互斥并发子进程另计，现场观察不计命令次数。确认两工具的程序、插件、内容表和对应判例一致，再安排游戏内检查。

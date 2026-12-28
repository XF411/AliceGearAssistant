# 历史包升级验收通过后才输出 ZIP。见 docs/upgrade.md。
# 只打包从本次提交重新编译并经过测试的文件。构建用的引擎程序集不进入交付物。
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$HistoryDir = "$PSScriptRoot\..\dist",
    [string]$ZhHistoryDir = "$PSScriptRoot\..\..\AliceGear-zhCN\dist",
    [string]$ZhCandidate,
    [string]$ZhSha256,
    [string]$PreviousVersion,
    [string]$PublishedVersion,
    [string]$OutputDir = "$PSScriptRoot\..\dist",
    [string]$ExtraHistory,
    [string]$GameTypes
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$') { throw '版本号要写成 0.1.0 或 0.1.0-beta.3' }
$root = Split-Path $PSScriptRoot
function Get-CleanSourceRevision {
    $head = git -C $root rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0 -or $head -notmatch '^[0-9a-f]{40}$') { throw '无法核实打包来源，请在助手源码仓库执行。' }
    $changes = git -C $root status --porcelain=v1 --untracked-files=all
    if ($LASTEXITCODE -ne 0 -or $changes) { throw '工作区有未提交的修改或无法核实。请先核实当前分支和改动，提交本轮源码后再打包。' }
    return $head
}
$revision = Get-CleanSourceRevision
$OutputDir = [IO.Path]::GetFullPath($OutputDir)
$out = "$OutputDir\AliceGearAssistant-$Version.zip"
if (Test-Path -LiteralPath $out) { throw "同名成品已存在，不能覆盖。请检查版本号或另存上次的候选包。" }
$stage = Join-Path $OutputDir ("验收-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $stage -Force | Out-Null
$pending = Join-Path $stage "AliceGearAssistant-$Version.zip"
if (($ZhCandidate -and !$ZhSha256) -or (!$ZhCandidate -and $ZhSha256)) { throw '汉化候选和 SHA256 必须同时提供' }
if (!$GameTypes -and $env:AGA_GAME_DIR) { $GameTypes = Join-Path $env:AGA_GAME_DIR 'alice_main_Data\Managed' }
if (!$GameTypes) { throw '请用 -GameTypes 指定能核对当前游戏类名的程序集目录' }
$report = Join-Path $OutputDir ("构建-" + $revision.Substring(0,10) + "-" + [Guid]::NewGuid().ToString("N").Substring(0,8))
python.exe -I -S -B -X utf8 "$PSScriptRoot\prepare.py" $revision $Version $report $GameTypes
if ($LASTEXITCODE) { throw '干净构建或测试没有通过' }
$runner = "$report\runner\Launcher.Tests.exe"
$changes = [IO.File]::ReadAllText("$PSScriptRoot\更新内容.md").Replace([Environment]::NewLine, [string][char]10)
if ($changes -notmatch '(?m)^## 更新内容\n+(?:- [^\n]+\n?)+') { throw '缺少供更新提示读取的更新条目' }
[IO.File]::WriteAllText("$report\更新内容.md", $changes, [Text.UTF8Encoding]::new($false))

$licenses = [IO.File]::ReadAllText("$PSScriptRoot\第三方许可.txt")
foreach ($f in @(Get-ChildItem "$PSScriptRoot\licenses\*.txt" | Sort-Object Name) + (Get-Item "$root\src\Launcher\Fonts\OFL.txt")) {
    $licenses += "`n`n==================== $($f.BaseName) ====================`n`n" + [IO.File]::ReadAllText($f.FullName)
}
$readme = [IO.File]::ReadAllText("$PSScriptRoot\说明.txt").Replace('{VERSION}', $Version) + [Environment]::NewLine + $changes

Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$stream = [IO.File]::Create($pending)
$zip = New-Object IO.Compression.ZipArchive($stream, [IO.Compression.ZipArchiveMode]::Create, $false, [Text.Encoding]::UTF8)
function Add-Entry([string]$name, [byte[]]$data) {
    $entry = $zip.CreateEntry("AliceGearAssistant-$Version/$name", [IO.Compression.CompressionLevel]::Optimal)
    $entry.LastWriteTime = [DateTimeOffset]::new(2026, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
    $to = $entry.Open(); $to.Write($data, 0, $data.Length); $to.Dispose()
}
# 记事本要 BOM 和 CRLF 才稳
function ConvertTo-Bytes([string]$text) { return [byte[]]((0xEF, 0xBB, 0xBF) + [Text.Encoding]::UTF8.GetBytes($text.Replace("`r`n", "`n").Replace("`n", "`r`n"))) }
Add-Entry 'AliceGearAssistant.exe' ([IO.File]::ReadAllBytes("$report\runner\AliceGearAssistant.exe"))
Add-Entry '说明.txt' (ConvertTo-Bytes $readme)
Add-Entry '第三方许可/许可证.txt' (ConvertTo-Bytes $licenses)
foreach ($f in Get-ChildItem "$PSScriptRoot\licenses\*.zip") { Add-Entry "第三方许可/$($f.Name)" ([IO.File]::ReadAllBytes($f.FullName)) }     # LGPL 要求随附源码
$zip.Dispose(); $stream.Dispose()
if ((Get-CleanSourceRevision) -ne $revision) { throw '打包时源码发生变化，本轮停止' }
$sealed = Join-Path $OutputDir ("复核-" + $Version + "-" + [Guid]::NewGuid().ToString("N"))
$testArgs = @("-I", "-B", "-S", "-X", "utf8", "$root\release\frozen.py", "--seal", $sealed,
              "--candidate", $pending, "--version", $Version, "--runner", $runner, "--commit", $revision,
              "--history", $HistoryDir, "--zh-history", $ZhHistoryDir)
if ($PreviousVersion) { $testArgs += @("--previous", $PreviousVersion) }
if ($PublishedVersion) { $testArgs += @("--released", $PublishedVersion) }
if ($ExtraHistory) { $testArgs += @("--extra", $ExtraHistory) }
$evidence = Join-Path $OutputDir ("验收记录-" + $Version + "-" + [Guid]::NewGuid().ToString("N"))
"本次离线验收证据保存在 $evidence"
$expected = (Get-FileHash $pending -Algorithm SHA256).Hash
python.exe @testArgs
if ($LASTEXITCODE -ne 0) { throw '冻结失败' }
$entry = Join-Path $sealed "联合复核.ps1"
$entryHash = (Get-FileHash -LiteralPath $entry -Algorithm SHA256).Hash
python.exe -I -B -S -X utf8 "$root\tests\frozen_checks.py" $sealed $entryHash "${evidence}-input-checks.json"
if ($LASTEXITCODE -ne 0) { throw '冻结入口正反向核验失败' }
if ((Get-FileHash -LiteralPath $entry -Algorithm SHA256).Hash -ne $entryHash) { throw '冻结入口被替换' }
if ($ZhCandidate) {
    if (!$ZhSha256) { throw '请同时传入已核验的汉化候选 SHA256' }
    & $entry -ZhCandidate $ZhCandidate -Sha256 $ZhSha256 -Evidence $evidence
} else {
    if ($ZhSha256) { throw '未提供对应汉化候选' }
    & $entry -HistoryOnly -Evidence $evidence
}
if ($LASTEXITCODE -ne 0) { throw "升级回归失败，未生成正式交付文件。待排查的 ZIP 在 $pending" }
if ((Get-FileHash $pending -Algorithm SHA256).Hash -ne $expected) { throw "验收期间压缩包发生变化" }
if ((Get-CleanSourceRevision) -ne $revision) { throw "验收期间源码提交发生变化，不能沿用本轮结果" }
[IO.File]::Move($pending, $out)
[IO.Directory]::Delete($stage)
"$out  $([math]::Round((Get-Item $out).Length / 1MB, 1)) MB  sha256 $((Get-FileHash $out -Algorithm SHA256).Hash.ToLower())"

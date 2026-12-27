# 历史包升级验收通过后才输出 ZIP。见 docs/upgrade.md。
# 要有装好 BepInEx 的游戏（编译插件要引用里面的程序集）。BepInEx 的官方压缩包会自动下载并核对校验值。
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$HistoryDir = "$PSScriptRoot\..\dist",
    [string]$ZhHistoryDir = "$PSScriptRoot\..\..\AliceGear-zhCN\dist",
    [string]$ZhCandidate,
    [string]$ExtraHistory
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$') { throw '版本号要写成 0.1.0 或 0.1.0-beta.3' }
$root = Split-Path $PSScriptRoot
$out = "$root\dist\AliceGearAssistant-$Version.zip"
if (Test-Path -LiteralPath $out) { throw "同名成品已存在，不能覆盖。请检查版本号或另存上次的候选包。" }
$stage = Join-Path "$root\dist" ("验收-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $stage -Force | Out-Null
$pending = Join-Path $stage "AliceGearAssistant-$Version.zip"
dotnet.exe build "$root\tests\Launcher.Tests" -c Release --nologo -v q --no-incremental "-p:Version=$Version"
if ($LASTEXITCODE -ne 0) { throw '编译失败' }

$licenses = [IO.File]::ReadAllText("$PSScriptRoot\第三方许可.txt")
foreach ($f in @(Get-ChildItem "$PSScriptRoot\licenses\*.txt" | Sort-Object Name) + (Get-Item "$root\src\Launcher\Fonts\OFL.txt")) {
    $licenses += "`n`n==================== $($f.BaseName) ====================`n`n" + [IO.File]::ReadAllText($f.FullName)
}
$readme = [IO.File]::ReadAllText("$PSScriptRoot\说明.txt").Replace('{VERSION}', $Version)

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
Add-Entry 'AliceGearAssistant.exe' ([IO.File]::ReadAllBytes("$root\src\Launcher\bin\Release\net48\AliceGearAssistant.exe"))
Add-Entry '说明.txt' (ConvertTo-Bytes $readme)
Add-Entry '第三方许可/许可证.txt' (ConvertTo-Bytes $licenses)
foreach ($f in Get-ChildItem "$PSScriptRoot\licenses\*.zip") { Add-Entry "第三方许可/$($f.Name)" ([IO.File]::ReadAllBytes($f.FullName)) }     # LGPL 要求随附源码
$zip.Dispose(); $stream.Dispose()
$runner = "$root\tests\Launcher.Tests\bin\Release\net48\Launcher.Tests.exe"
& $runner --only install --work (Join-Path $root ('dist\安装自检-' + [Guid]::NewGuid().ToString('N')))
if ($LASTEXITCODE -ne 0) { throw '安装器契约自检失败' }
$testArgs = @("-X", "utf8", "$root\tests\upgrade.py", "--candidate", $pending, "--version", $Version, "--runner", $runner,
              "--history", $HistoryDir, "--zh-history", $ZhHistoryDir)
if ($ZhCandidate) { $testArgs += @("--zh-candidate", $ZhCandidate) }
if ($ExtraHistory) { $testArgs += @("--extra", $ExtraHistory) }
$evidence = Join-Path "$root\dist" ("验收记录-" + $Version + "-" + [Guid]::NewGuid().ToString("N"))
$testArgs += @("--evidence", $evidence)
"本次离线验收证据保存在 $evidence"
$expected = (Get-FileHash $pending -Algorithm SHA256).Hash
python.exe @testArgs
if ($LASTEXITCODE -ne 0) { throw "升级回归失败，未生成正式交付文件。待排查的 ZIP 在 $pending" }
if ((Get-FileHash $pending -Algorithm SHA256).Hash -ne $expected) { throw "验收期间压缩包发生变化" }
[IO.File]::Move($pending, $out)
[IO.Directory]::Delete($stage)
"$out  $([math]::Round((Get-Item $out).Length / 1MB, 1)) MB  sha256 $((Get-FileHash $out -Algorithm SHA256).Hash.ToLower())"

# 打出发给别人的压缩包：powershell -ExecutionPolicy Bypass -File release\build.ps1 0.1.0-beta.3
# 要有装好 BepInEx 的游戏（编译插件要引用里面的程序集）。BepInEx 的官方压缩包会自动下载并核对校验值。
param([Parameter(Mandatory = $true)][string]$Version)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$') { throw '版本号要写成 0.1.0 或 0.1.0-beta.3' }
$root = Split-Path $PSScriptRoot
dotnet.exe build "$root\src\Launcher" -c Release --nologo -v q --no-incremental "-p:Version=$Version"
if ($LASTEXITCODE -ne 0) { throw '编译失败' }

$licenses = [IO.File]::ReadAllText("$PSScriptRoot\第三方许可.txt")
foreach ($f in @(Get-ChildItem "$PSScriptRoot\licenses\*.txt" | Sort-Object Name) + (Get-Item "$root\src\Launcher\Fonts\OFL.txt")) {
    $licenses += "`n`n==================== $($f.BaseName) ====================`n`n" + [IO.File]::ReadAllText($f.FullName)
}
$readme = [IO.File]::ReadAllText("$PSScriptRoot\说明.txt").Replace('{VERSION}', $Version)

Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$out = "$root\dist\AliceGearAssistant-$Version.zip"
New-Item -ItemType Directory -Force "$root\dist" | Out-Null
$stream = [IO.File]::Create($out)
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
"$out  $([math]::Round((Get-Item $out).Length / 1MB, 1)) MB  sha256 $((Get-FileHash $out -Algorithm SHA256).Hash.ToLower())"

# 把源码构建的 LocalParty 装成**本地 mod**（不依赖工坊，退订后仍可用）
#
# 用法：
#   pwsh -File install.ps1            # 只检查，不动文件（默认 dry-run）
#   pwsh -File install.ps1 -Apply     # 真的复制到 mods\LocalParty\
#   pwsh -File install.ps1 -Apply -ModsDir <别的目录>   # 装到临时目录做验证
#
# 注意：必须先退订工坊版本再 -Apply，否则同 id 的 mod 会出现两份。
param(
    [string]$Source = 'D:\AI\AI实验室\杀戮尖塔2mod开发\LocalPartyPlus\dist\OnePersonManyCharacters',
    [string]$ModsDir = 'D:\Steam\steamapps\common\Slay the Spire 2\mods',
    [switch]$Apply
)
$ErrorActionPreference = 'Stop'
$target = Join-Path $ModsDir 'OnePersonManyCharacters'
$workshop = 'D:\Steam\steamapps\workshop\content\2868840\3770627684'

foreach ($p in $Source, $ModsDir) { if (-not (Test-Path $p)) { throw "路径不存在: $p（先跑 build.ps1）" } }

Write-Output "source   : $Source"
Write-Output "target   : $target"
if (Test-Path $workshop) { Write-Output '⚠ 工坊版本仍在（3770627684）—— 请先在 Steam 退订，否则会同时加载两份同 id 模组' }
else { Write-Output '✓ 工坊版本已不在' }

$files = Get-ChildItem $Source -File
Write-Output ("待复制: " + (($files | ForEach-Object Name) -join ', '))

if (-not $Apply) { Write-Output '（dry-run：加 -Apply 才会真的复制）'; return }

New-Item -ItemType Directory -Force -Path $target | Out-Null
Copy-Item (Join-Path $Source '*') $target -Force

# 验证：装进去的 dll 与源文件哈希一致
$srcHash = (Get-FileHash (Join-Path $Source 'OnePersonManyCharacters.dll') -Algorithm SHA256).Hash
$dstHash = (Get-FileHash (Join-Path $target 'OnePersonManyCharacters.dll') -Algorithm SHA256).Hash
Write-Output "已安装到 $target"
Write-Output ("dll 哈希一致: " + ($srcHash -eq $dstHash))
Get-ChildItem $target | Select-Object Name, Length | Format-Table -AutoSize
if ($srcHash -ne $dstHash) { throw '安装后 dll 哈希不一致，安装失败' }

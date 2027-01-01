# LocalPartyPlus 构建脚本：源码级编译 + 组装成可直接放进 mods\ 的完整模组目录
#
# 用法：
#   pwsh -File build.ps1              # 编译并组装到 dist\OnePersonManyCharacters\
#   pwsh -File build.ps1 -Clean       # 先清 dist\ 再编译
#
# 产物（dist\OnePersonManyCharacters\ 下）：
#   LocalParty.dll          源码编译产物（net9.0，引用 _refs\game\sts2.dll）
#   LocalParty.pdb          调试符号（崩溃日志能落到行号）
#   LocalParty.pck          Godot 资源包（仅 mod_image.png，沿用 vendor 原件）
#   OnePersonManyCharacters.json       模组清单（id/版本/min_game_version）
#   config.ini              默认配置（人数 / 角色 / 自动切换）
#   LICENSE                 上游 MIT 许可
param(
    [string]$ProjectDir = $PSScriptRoot,
    [string]$Vendor = (Join-Path $PSScriptRoot 'vendor\LocalParty-v0.7.6'),
    [string]$DistDir = (Join-Path $PSScriptRoot 'dist'),
    [switch]$Clean
)
$ErrorActionPreference = 'Stop'

$csproj = Join-Path $ProjectDir 'LocalPartyPlus.csproj'
$stage = Join-Path $DistDir 'OnePersonManyCharacters'
$license = Join-Path $Vendor 'LICENSE'
if (-not (Test-Path $license)) { $license = Join-Path $ProjectDir 'mod\LICENSE' }
foreach ($p in $csproj, $license) { if (-not (Test-Path $p)) { throw "路径不存在: $p" } }

if ($Clean -and (Test-Path $DistDir)) { Remove-Item -Recurse -Force $DistDir }

Write-Output "[1/3] dotnet build $csproj"
& dotnet build $csproj -c Release "-p:DistDir=$stage" -p:InstallToGameMods=false -v m --nologo
if ($LASTEXITCODE -ne 0) { throw "编译失败（exit $LASTEXITCODE）" }

Write-Output "[2/3] 组装模组目录 → $stage"
New-Item -ItemType Directory -Force -Path $stage | Out-Null
# csproj 的 StageToDist 已经把 dll/pdb 放进 $stage，这里补上 pck / 清单 / 配置 / 许可
foreach ($f in 'OnePersonManyCharacters.dll', 'OnePersonManyCharacters.pdb') {
    $src = Join-Path $stage $f
    if (-not (Test-Path $src)) { throw "编译产物缺失: $src" }
}
Copy-Item (Join-Path $ProjectDir 'mod\OnePersonManyCharacters.pck') $stage -Force
Copy-Item -LiteralPath $license -Destination $stage -Force
Copy-Item (Join-Path $ProjectDir 'mod\OnePersonManyCharacters.json') $stage -Force
Copy-Item (Join-Path $ProjectDir 'mod\config.ini') $stage -Force

Write-Output "[3/3] 产物清单"
Get-ChildItem $stage | Select-Object Name, Length | Format-Table -AutoSize

# 自检：模组必须的 4 个文件都在；dll 哈希打印出来便于与安装目标比对
$required = 'OnePersonManyCharacters.dll', 'OnePersonManyCharacters.pck', 'OnePersonManyCharacters.json', 'config.ini'
$missing = $required | Where-Object { -not (Test-Path (Join-Path $stage $_)) }
if ($missing) { throw "产物缺文件: $($missing -join ', ')" }
$hash = (Get-FileHash (Join-Path $stage 'OnePersonManyCharacters.dll') -Algorithm SHA256).Hash
Write-Output "OnePersonManyCharacters.dll SHA256 = $hash"
Write-Output "OK → $stage"

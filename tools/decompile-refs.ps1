# 刷新反编译参考材料（游戏更新后、或要查新 API 细节时用）
#
# 产物（都在 _decompile\ 下，可随时重生成，删了不影响源码工程）：
#   LocalParty.il.txt   上游 DLL 的 IL 清单（查字符串常量 / 原始调用签名）
#   sts2-api.txt        当前 _refs\game\sts2.dll 的类型+成员快照（verify-targets.ps1 依赖）
#   sts2-full\          sts2 全量反编译 C# 源码（约 18MB / 3900 文件，按需再生成）
#   game\               常用类型的单文件反编译（NGame / Player / RunManager / …）
#
# 关键坑：DumpApi 必须能解析 Steamworks.NET.dll，否则 RunManager 这类类型只输出一行
#         `ERROR FileNotFoundException`，成员全缺，verify-targets 会误报 MISSING。
param(
    [string]$Root = (Split-Path $PSScriptRoot -Parent),
    [string]$GameRefs = 'D:\AI\AI实验室\杀戮尖塔2mod开发\_refs\game',
    [string]$ToolsDir = 'D:\AI\AI实验室\杀戮尖塔2mod开发\还不够难\tools',
    [string]$GameDir = 'D:\Steam\steamapps\common\Slay the Spire 2\data_sts2_windows_x86_64',
    [switch]$Full
)
$ErrorActionPreference = 'Stop'
$dec = Join-Path $Root '_decompile'
New-Item -ItemType Directory -Force $dec | Out-Null

Write-Output '[1/3] 上游 DLL 的 IL 清单'
ilspycmd --ilcode (Join-Path $Root 'vendor\LocalParty-v0.7.6\LocalParty.dll') > (Join-Path $dec 'LocalParty.il.txt')

Write-Output '[2/3] sts2 类型/成员快照'
$dump = Join-Path $ToolsDir 'DumpApi\bin\Debug\net9.0\DumpApi.exe'
& $dump (Join-Path $GameRefs 'sts2.dll') (Join-Path $dec 'sts2-api.txt') "$GameRefs;$GameDir"

Write-Output '[3/3] 常用类型单文件反编译'
New-Item -ItemType Directory -Force (Join-Path $dec 'game') | Out-Null
$types = 'MegaCrit.Sts2.Core.Nodes.NGame',
         'MegaCrit.Sts2.Core.Entities.Players.Player',
         'MegaCrit.Sts2.Core.Runs.RunManager',
         'MegaCrit.Sts2.Core.Runs.RunState',
         'MegaCrit.Sts2.Core.Multiplayer.Game.TreasureRoomRelicSynchronizer',
         'MegaCrit.Sts2.Core.Multiplayer.Game.ActChangeSynchronizer'
foreach ($t in $types) {
    $name = ($t -split '\.')[-1]
    ilspycmd -t $t (Join-Path $GameRefs 'sts2.dll') > (Join-Path $dec "game\$name.cs")
}

if ($Full) {
    Write-Output '[+] 全量反编译 sts2（约 20-40s / 18MB）'
    $out = Join-Path $dec 'sts2-full'
    ilspycmd -p -o $out --nested-directories (Join-Path $GameRefs 'sts2.dll')
}
Write-Output 'OK'

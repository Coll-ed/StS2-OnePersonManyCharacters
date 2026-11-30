# 核对"按名字找的游戏成员"是否还在（编译器与 CompatScan 都覆盖不到的那一半）
#
# 覆盖两类：
#   A) Harmony / AccessTools 的 typeof(X) + "成员名"（字符串命名，签名变了也不会报错）
#   B) 反射里手写的成员名 / 类型名（RequireMethod(…, "X")、GetMethod(…, "X")、FindBaseType(…, "NMerchantSlot")）
#
# 依赖：_decompile\sts2-api.txt（DumpApi 对当前 _refs\game\sts2.dll 的快照）
#   刷新：...\还不够难\tools\DumpApi\bin\Debug\net9.0\DumpApi.exe ..\_refs\game\sts2.dll .\_decompile\sts2-api.txt ..\_refs\game
#
# 用法：pwsh -File tools\verify-targets.ps1 [-ApiTxt <path>] [-SrcDir <path>]
param(
    [string]$ApiTxt = (Join-Path $PSScriptRoot '..\_decompile\sts2-api.txt'),
    [string]$SrcDir = (Join-Path $PSScriptRoot '..\src')
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path $ApiTxt)) { throw "缺少 API 快照: $ApiTxt（先用 DumpApi 生成）" }
if (-not (Test-Path $SrcDir)) { throw "缺少源码目录: $SrcDir" }

$api = [IO.File]::ReadAllText($ApiTxt)

function Test-Member([string]$name) {
    # 不用 \b：编译器生成的字段名形如 <Room>k__BackingField，尖括号不是单词字符
    $pat = "(?m)^\s*(TYPE|METHOD|PROP|FIELD|EVENT)\s+.*(?<![A-Za-z0-9_])" + [regex]::Escape($name) + "(?![A-Za-z0-9_])"
    return [regex]::IsMatch($api, $pat)
}

$targets = @()   # @{name; kind; where}
Get-ChildItem -Recurse -File $SrcDir -Filter *.cs | ForEach-Object {
    $file = $_.Name
    $text = [IO.File]::ReadAllText($_.FullName)

    # A) typeof(X), "成员"
    foreach ($m in [regex]::Matches($text, '(?:HarmonyPatch|AccessTools\.(?:Method|Field|Property|PropertySetter|PropertyGetter))\(\s*typeof\(([\w\.]+)\)\s*,\s*"([^"]+)"')) {
        if ($m.Groups[1].Value -like 'LocalParty*' -or $m.Groups[1].Value -like '*Patch') { continue }
        $targets += [pscustomobject]@{ name = $m.Groups[2].Value; kind = 'typeof'; where = $file }
    }

    # B) 同一行里的 Require*/Get*/FindBaseType(…, "名字")
    foreach ($line in ($text -split "`r?`n")) {
        if ($line -notmatch 'RequireMethod|RequireProperty|RequireField|FindBaseType|GetMethod\(|GetProperty\(|GetField\(|GetEvent\(') { continue }
        foreach ($m in [regex]::Matches($line, '"([A-Za-z_][A-Za-z0-9_]{2,})"')) {
            $targets += [pscustomobject]@{ name = $m.Groups[1].Value; kind = 'reflect'; where = $file }
        }
    }
}

# 与游戏 API 无关的字面量（节点路径 / 主题名 / 日志文本等），确认过不是成员名
$ignore = @('LocalParty', 'LocalPartySubmenu', 'LocalPartyButton', 'LocalPartyRuntimePoller', 'LocalPartySwitchMemberButton',
            'LocalParty-player-names', 'ui/back_button', 'font_size', 'font_color', 'font_hover_color',
            'font_placeholder_color', 'font_shadow_color', 'margin_bottom', 'normal', 'hover', 'pressed', 'focus',
            'card', 'potion', 'relic', 'Portrait', 'Hitbox', 'Deck', 'BackButton', 'RESET', 'zh', 'P')

$targets = $targets | Where-Object { $_.name -notin $ignore } | Sort-Object name, kind -Unique
$bad = @()
foreach ($t in $targets) {
    if (-not (Test-Member $t.name)) { $bad += $t }
}

Write-Output ("checked=" + $targets.Count + "  missing=" + $bad.Count + "  api=" + $ApiTxt)
if ($bad.Count -gt 0) {
    Write-Output '--- 缺失（游戏里找不到这个名字，运行时会静默降级或抛异常）---'
    $bad | ForEach-Object { "  {0,-32} [{1}] {2}" -f $_.name, $_.kind, $_.where }
    exit 1
}
Write-Output 'OK：所有按名字引用的游戏成员都存在于当前 API 快照'
exit 0

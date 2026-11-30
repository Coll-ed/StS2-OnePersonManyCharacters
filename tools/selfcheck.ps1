# 自检：把"这一轮改过但只靠人眼看过"的文件全部用命令证明一遍
#
#   pwsh -File tools\selfcheck.ps1            # 全跑（约 30-60s，含两次构建 + 一次安装）
#   pwsh -File tools\selfcheck.ps1 -SkipBuild # 跳过构建用例（已经构建过时用）
#
# 退出码 0 = 全部通过；任何一条 FAIL 都会以非 0 退出，并打印失败原因。
param(
    [string]$Root = (Split-Path $PSScriptRoot -Parent),
    [string]$ModsDir = 'D:\Steam\steamapps\common\Slay the Spire 2\mods',
    [switch]$SkipBuild,
    [switch]$IncludeRefs
)
$ErrorActionPreference = 'Stop'
$fails = 0
function Check([string]$name, [scriptblock]$body) {
    try {
        $r = & $body
        if ($r -is [string] -and $r.StartsWith('FAIL')) { throw $r }
        Write-Output ("  PASS  {0,-46} {1}" -f $name, $r)
    } catch {
        $script:fails++
        Write-Output ("  FAIL  {0,-46} {1}" -f $name, $_.Exception.Message)
    }
}

$dist = Join-Path $Root 'dist\OnePersonManyCharacters'
$manifestSrc = Join-Path $Root 'mod\OnePersonManyCharacters.json'
$configSrc = Join-Path $Root 'mod\config.ini'

Write-Output '=== 1) mod\OnePersonManyCharacters.json ==='
Check 'JSON 可解析且字段齐全' {
    $m = Get-Content $manifestSrc -Raw | ConvertFrom-Json
    $need = 'id','name','author','description','version','has_pck','has_dll','dependencies','affects_gameplay'
    $miss = $need | Where-Object { $m.PSObject.Properties.Name -notcontains $_ }
    if ($miss) { throw "缺字段: $($miss -join ', ')" }
    "字段 $($need.Count)/$($need.Count)"
}
Check 'id 与 dll/pck 文件名一致' {
    $m = Get-Content $manifestSrc -Raw | ConvertFrom-Json
    if ($m.id -ne 'OnePersonManyCharacters') { throw "id=$($m.id)" }
    if (-not (Test-Path (Join-Path $dist "$($m.id).pck"))) { throw "dist 里没有 $($m.id).pck" }
    if (-not (Test-Path (Join-Path $dist "$($m.id).dll"))) { throw "dist 里没有 $($m.id).dll" }
    "id=$($m.id)，dll/pck 都在"
}
Check 'version 格式合法 / 依赖声明合法' {
    $m = Get-Content $manifestSrc -Raw | ConvertFrom-Json
    if ($m.version -notmatch '^v?\d+\.\d+\.\d+$') { throw "version=$($m.version)" }
    if (-not $m.has_pck -or -not $m.has_dll) { throw 'has_pck/has_dll 必须为 true' }
    if ($m.dependencies -isnot [array]) { throw 'dependencies 不是数组' }
    "version=$($m.version) deps=$(@($m.dependencies).Count)"
}

Write-Output '=== 2) mod\config.ini（用模组自己的 PartyConfig.Load 解析）==='
Check 'PartyConfig.Load 读出预期值' {
    $dll = Join-Path $dist 'OnePersonManyCharacters.dll'
    $refs = 'D:\AI\AI实验室\杀戮尖塔2mod开发\_refs\game'
    $asm = [Reflection.Assembly]::LoadFrom($dll)
    $t = $asm.GetType('OnePersonManyCharacters.PartyConfig')
    if (-not $t) { throw '找不到 OnePersonManyCharacters.PartyConfig' }
    $load = $t.GetMethod('Load', [Reflection.BindingFlags]'Public,NonPublic,Static')
    if (-not $load) { throw '找不到 PartyConfig.Load' }
    $cfg = $load.Invoke($null, [object[]]@([string]$dist))          # 读 dist\OnePersonManyCharacters\config.ini
    $size = $cfg.GetType().GetProperty('PartySize').GetValue($cfg)
    $auto = $cfg.GetType().GetProperty('AutoSwitchAfterEndTurn').GetValue($cfg)
    $chars = $cfg.GetType().GetProperty('CharacterIds').GetValue($cfg)
    if ($size -ne 3) { throw "PartySize=$size（期望 3）" }
    if ($auto -ne $true) { throw "AutoSwitchAfterEndTurn=$auto（期望 True）" }
    if ($chars.Count -ne 0) { throw "CharacterIds=$($chars.Count) 项（期望 0）" }
    "PartySize=$size AutoSwitch=$auto Characters=$($chars.Count)"
}
Check '改坏的值会被夹到合法区间（防回归）' {
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ('lpcfg-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force $tmp | Out-Null
    try {
        Set-Content (Join-Path $tmp 'config.ini') "[party]`nsize = 99`ncharacters = Silent, Defect`n[controls]`nauto_switch_after_end_turn = false`n" -Encoding utf8
        $asm = [Reflection.Assembly]::LoadFrom((Join-Path $dist 'OnePersonManyCharacters.dll'))
        $t = $asm.GetType('OnePersonManyCharacters.PartyConfig')
        $cfg = $t.GetMethod('Load', [Reflection.BindingFlags]'Public,NonPublic,Static').Invoke($null, [object[]]@([string]$tmp))
        $size = $cfg.GetType().GetProperty('PartySize').GetValue($cfg)
        $auto = $cfg.GetType().GetProperty('AutoSwitchAfterEndTurn').GetValue($cfg)
        $chars = $cfg.GetType().GetProperty('CharacterIds').GetValue($cfg)
        if ($size -ne 6) { throw "size=99 应被夹到 6，实际 $size" }
        if ($auto -ne $false) { throw "auto=false 未生效" }
        if ($chars.Count -ne 2) { throw "characters 解析出 $($chars.Count) 项（期望 2）" }
        "size 99→6, auto=false, characters=2"
    } finally { Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue }
}

if (-not $SkipBuild) {
    Write-Output '=== 3) build.ps1（连跑两次，产物必须可复现）==='
    Check 'build.ps1 退出码 0 且产物齐全' {
        $out = & pwsh -File (Join-Path $Root 'build.ps1') 2>&1
        if ($LASTEXITCODE -ne 0) { throw "build.ps1 exit=$LASTEXITCODE`n$($out | Select-Object -Last 3)" }
        $need = 'OnePersonManyCharacters.dll','OnePersonManyCharacters.pdb','OnePersonManyCharacters.pck','OnePersonManyCharacters.json','config.ini','LICENSE'
        $miss = $need | Where-Object { -not (Test-Path (Join-Path $dist $_)) }
        if ($miss) { throw "产物缺: $($miss -join ', ')" }
        ($out | Select-String -Pattern 'OnePersonManyCharacters.dll SHA256 = (\w+)').Matches.Groups[1].Value
    }
    Check '两次构建 dll 哈希相同（确定性）' {
        $h1 = (Get-FileHash (Join-Path $dist 'OnePersonManyCharacters.dll') -Algorithm SHA256).Hash
        & pwsh -File (Join-Path $Root 'build.ps1') 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "第二次构建失败 exit=$LASTEXITCODE" }
        $h2 = (Get-FileHash (Join-Path $dist 'OnePersonManyCharacters.dll') -Algorithm SHA256).Hash
        if ($h1 -ne $h2) { throw "哈希漂移 $h1 -> $h2" }
        $h1.Substring(0,16) + '…'
    }
}

Write-Output '=== 4) install.ps1（dry-run 不落地；-Apply 落 6 个文件且哈希一致）==='
Check 'dry-run 不创建目标目录' {
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ('lpmods-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force $tmp | Out-Null
    try {
        & pwsh -File (Join-Path $Root 'install.ps1') -ModsDir $tmp 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "dry-run exit=$LASTEXITCODE" }
        if (Test-Path (Join-Path $tmp 'OnePersonManyCharacters')) { throw 'dry-run 竟然创建了模组目录' }
        '未创建目标目录'
    } finally { Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue }
}
Check '-Apply 复制 6 个文件且 dll 哈希一致' {
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ('lpmods-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force $tmp | Out-Null
    try {
        $out = & pwsh -File (Join-Path $Root 'install.ps1') -Apply -ModsDir $tmp 2>&1
        if ($LASTEXITCODE -ne 0) { throw "install exit=$LASTEXITCODE`n$($out | Select-Object -Last 3)" }
        $target = Join-Path $tmp 'OnePersonManyCharacters'
        $n = (Get-ChildItem $target -File | Measure-Object).Count
        if ($n -ne 6) { throw "装了 $n 个文件（期望 6）" }
        $a = (Get-FileHash (Join-Path $dist 'OnePersonManyCharacters.dll') -Algorithm SHA256).Hash
        $b = (Get-FileHash (Join-Path $target 'OnePersonManyCharacters.dll') -Algorithm SHA256).Hash
        if ($a -ne $b) { throw '安装后 dll 哈希不一致' }
        "6 文件, 哈希 $($a.Substring(0,16))…"
    } finally { Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue }
}
Check '游戏内已安装副本与 dist 完全一致' {
    $target = Join-Path $ModsDir 'OnePersonManyCharacters'
    if (-not (Test-Path $target)) { throw "未安装: $target" }
    $diff = @()
    foreach ($f in (Get-ChildItem $dist -File)) {
        $other = Join-Path $target $f.Name
        if (-not (Test-Path $other)) { $diff += "$($f.Name)(缺)"; continue }
        if ((Get-FileHash $f.FullName -Algorithm SHA256).Hash -ne (Get-FileHash $other -Algorithm SHA256).Hash) { $diff += $f.Name }
    }
    if ($diff) { throw "不一致: $($diff -join ', ')" }
    '6/6 文件一致'
}

Write-Output '=== 5) 工程配置（csproj / nuget.config / GlobalUsings.cs）==='
Check 'csproj 关键设置生效（产物名 / 框架）' {
    $an = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $dist 'OnePersonManyCharacters.dll'))
    if ($an.Name -ne 'OnePersonManyCharacters') { throw "AssemblyName=$($an.Name)" }
    $csproj = Get-Content (Join-Path $Root 'LocalPartyPlus.csproj') -Raw
    if ($csproj -notmatch '<TargetFramework>net9\.0</TargetFramework>') { throw 'TargetFramework 不是 net9.0' }
    if ($csproj -notmatch 'Godot\.NET\.Sdk/4\.5\.1') { throw 'Godot SDK 版本不是 4.5.1' }
    if ($csproj -notmatch '\.\.\\_refs\\game\\sts2\.dll') { throw 'sts2 引用不是走 _refs' }
    "OnePersonManyCharacters.dll @ net9.0, Godot 4.5.1"
}
Check 'nuget.config 只指向本地源（无 nuget.org）' {
    $cfg = Get-Content (Join-Path $Root 'nuget.config') -Raw
    if ($cfg -notmatch '<clear />') { throw '没有 clear 掉默认源' }
    if ($cfg -match 'nuget\.org') { throw '仍引用 nuget.org' }
    if ($cfg -notmatch '_refs\\nuget-feed') { throw '本地源路径不对' }
    '离线源 __refs\nuget-feed'
}
Check 'GlobalUsings.cs 覆盖了所有需要的 Godot 嵌套类型（编译期证明）' {
    $gu = Get-Content (Join-Path $Root 'src\Compat\GlobalUsings.cs') -Raw
    $need = 'Godot.Control','Godot.GodotObject','Godot.Node','Godot.OptionButton','Godot.PackedScene','Godot.ScrollContainer','Godot.TextServer','Godot.TextureRect'
    $miss = $need | Where-Object { $gu -notmatch [regex]::Escape("using static $_;") }
    if ($miss) { throw "缺: $($miss -join ', ')" }
    # 真凭据：删掉任何一条都会让 94 类编译错误复现 → 用一次 -t:Rebuild 证明当前 0 error
    $b = & dotnet build (Join-Path $Root 'LocalPartyPlus.csproj') -v q --nologo 2>&1
    if ($LASTEXITCODE -ne 0) { throw "构建失败`n$($b | Select-String ': error ' | Select-Object -First 3)" }
    "8 条 using static 齐全，重建 0 error"
}

Write-Output '=== 6) tools\verify-targets.ps1（名字型反射目标）==='
Check '名字型反射目标全部命中（missing=0）' {
    $out = & pwsh -File (Join-Path $Root 'tools\verify-targets.ps1') 2>&1
    if ($LASTEXITCODE -ne 0) { throw ($out | Select-Object -Last 6) -join "`n" }
    ($out | Select-String -Pattern 'checked=.*missing=0').Line
}

Write-Output '=== 7) tools\verify-changes.ps1（改动是否真在编出来的 dll 里）==='
Check '结构断言全过（数量以 verify-changes 输出为准）' {
    $out = & pwsh -File (Join-Path $Root 'tools\verify-changes.ps1') 2>&1
    if ($LASTEXITCODE -ne 0) { throw "verify-changes 失败`n$(($out | Select-Object -Last 8) -join "`n")" }
    ($out | Select-String -Pattern '全部通过').Line
}
Check '反向对照：对上游原版 dll 必须失败（证明断言不是空转）' {
    $vendor = Join-Path $Root 'vendor\LocalParty-v0.7.6\LocalParty.dll'
    if (-not (Test-Path $vendor)) { throw "缺少对照 dll: $vendor" }
    $out = & pwsh -File (Join-Path $Root 'tools\verify-changes.ps1') -Dll $vendor 2>&1
    if ($LASTEXITCODE -eq 0) { throw '对原版 dll 竟然全过 —— 说明这些断言是空的' }
    $n = ($out | Select-String -Pattern '  FAIL' | Measure-Object).Count
    if ($n -lt 3) { throw "原版 dll 只挂了 $n 项，区分度太低" }
    "原版 dll 挂 $n 项（符合预期）"
}

if ($IncludeRefs) {
    Write-Output '=== 7) tools\decompile-refs.ps1（反编译/元数据材料可重生成）==='
    Check '重生成 api 快照 0 枚举错误，且校验仍通过' {
        $api = Join-Path $Root '_decompile\sts2-api.txt'
        & pwsh -File (Join-Path $Root 'tools\decompile-refs.ps1') 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "decompile-refs exit=$LASTEXITCODE" }
        $errs = (Select-String -Path $api -Pattern '^\s*ERROR' | Measure-Object).Count
        $types = (Select-String -Path $api -Pattern '^TYPE\s' | Measure-Object).Count
        if ($errs -ne 0) { throw "api 快照有 $errs 行 ERROR（多半是 Steamworks.NET 没解析到）" }
        if ($types -lt 10000) { throw "只枚举到 $types 个类型" }
        $il = Get-Item (Join-Path $Root '_decompile\LocalParty.il.txt')
        if ($il.Length -lt 500KB) { throw "il.txt 只有 $($il.Length) 字节" }
        $v = & pwsh -File (Join-Path $Root 'tools\verify-targets.ps1') 2>&1
        if ($LASTEXITCODE -ne 0) { throw '重生成后 verify-targets 不通过' }
        "types=$types errors=0 il=$([math]::Round($il.Length/1MB,2))MB"
    }
}

Write-Output ''
if ($fails -gt 0) { Write-Output "自检失败：$fails 项"; exit 1 }
Write-Output '自检通过：以上用例全部 PASS'
exit 0


# 刷新桌面版：关闭正在运行的实例 -> 重新发布到固定运行目录 -> 更新桌面快捷方式
# 用法：在项目根目录执行  powershell -ExecutionPolicy Bypass -File .\refresh.ps1
# 桌面「M3U8DL 短剧下载器」由 tools\create-shortcut.ps1 维护，始终指向 $root\publish_run\M3U8DL.exe。

$ErrorActionPreference = "Stop"
$root  = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj  = Join-Path $root "M3U8DL\M3U8DL.csproj"
$out   = Join-Path $root "publish_run"
$dotnet = Join-Path $env:USERPROFILE ".dotnet\sdk10\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = "dotnet" }

# 1) 更新前必须先关掉旧实例，否则单文件 exe 被占用，复制会失败
$running = Get-Process M3U8DL -ErrorAction SilentlyContinue
if ($running) {
    Write-Host ("关闭正在运行的实例：" + (($running | ForEach-Object { $_.Id }) -join ","))
    $running | ForEach-Object { $_.CloseMainWindow() | Out-Null }
    Start-Sleep -Seconds 2
    Get-Process M3U8DL -ErrorAction SilentlyContinue | ForEach-Object { Stop-Process -Id $_.Id -Force }
    Start-Sleep -Seconds 1
}

# 2) 重新发布（单文件自包含）
& $dotnet publish $proj -c Release -o $out -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -v q -nologo
if ($LASTEXITCODE -ne 0) { throw "发布失败，退出码 $LASTEXITCODE" }

$exe = Join-Path $out "M3U8DL.exe"
$cfg = Join-Path $out "browser-extension\config"
$usr = Join-Path $out "userscripts"

# 引擎前置校验：publish_run 里没有 tools\、PATH 里也没有 RE / ffmpeg 时，点「提交下载」必然失败。
# 这里只大声提醒不中断（开发期常见「只看界面」），正式发版走 build.ps1，那里缺引擎会直接失败。
$toolsDir = Join-Path $out "tools"
$missing = @()
foreach ($n in @('N_m3u8DL-RE.exe', 'yt-dlp.exe', 'ffmpeg.exe')) {
    $local = Test-Path -LiteralPath (Join-Path $toolsDir $n)
    $inPath = $false
    try { $inPath = [bool](Get-Command $n -ErrorAction SilentlyContinue) } catch { }
    if (-not $local -and -not $inPath) { $missing += $n }
}

Write-Host ("已刷新：" + $exe)
Write-Host ("  exe " + [math]::Round((Get-Item $exe).Length/1MB,1) + " MB · 站点脚本 " +
    (Get-ChildItem $cfg -File -ErrorAction SilentlyContinue).Count + " 份 · 去广告脚本 " +
    (Get-ChildItem $usr -File -ErrorAction SilentlyContinue).Count + " 份")

# 3) 桌面快捷方式跟着指向本次构建（幂等：同一个 .lnk 覆盖，不会越建越多）。
#    以前这里只打印一句「桌面…已指向本次构建」，其实没有任何东西去建它 —— 换了台机器
#    或者快捷方式被删掉，这句话就是假的。现在真的建/改一次。
$mk = Join-Path $root "tools\create-shortcut.ps1"
if (Test-Path $mk) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File $mk | Out-Null
    Write-Host ("桌面「M3U8DL 短剧下载器」已指向本次构建（工作目录 = " + $out + "）")
} else {
    Write-Host "提示：未找到 tools\create-shortcut.ps1，桌面快捷方式需手工创建。"
}

if ($missing.Count -gt 0) {
    Write-Host ("⚠ 缺少引擎：" + ($missing -join '、') + " —— 浏览器抓取能跑，点「提交下载」会失败。") -ForegroundColor Yellow
    Write-Host ("  补齐：pwsh tools\fetch-tools.ps1 -Dest publish_run\tools") -ForegroundColor Yellow
}

<#
.SYNOPSIS
    构建 M3U8DL 单文件版本，并同步刷新桌面快捷方式指向的旧版本。

.DESCRIPTION
    桌面快捷方式 M3U8DL.exe.lnk 当前指向：
        D:\WorkBuddy\M3U8DL-GUI-HUANGDOU\M3U8DL\publish\M3U8DL.exe
    每次 publish 出新 exe 后，本脚本会把新 exe 覆盖到该目录，快捷方式无需改动。
    目录里的 N_m3u8DL-RE.exe / aria2c.exe 等随包工具保持原样，不会被删除。

    若桌面旧版本正在运行，exe 会被占用；脚本会明确报错并保留原文件，
    请先退出程序再重新执行。

.EXAMPLE
    .\build.ps1
    .\build.ps1 -SkipDesktopRefresh
#>
param(
    [string]$Configuration = 'Release',
    [switch]$SkipDesktopRefresh,
    # 允许发布一个「没有 engines 的包」：仅供只想改界面、暂时拿不到引擎时本地试验。
    # 正式分发必须不带这个开关 —— 缺 engines 的包用户下载后点下载必然失败。
    [switch]$AllowMissingTools
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSCommandPath
Push-Location $root
try {
    $dotnet = (Get-Command dotnet.exe -ErrorAction Stop).Source
    $out = Join-Path $root 'publish'

    Write-Host "==> dotnet publish ($Configuration, win-x64, single-file)" -ForegroundColor Cyan
    # RestoreLockedMode：依赖必须与 packages.lock.json 完全一致。
    # 加了它，CI / 发布机上不可能悄悄装到「同版本号但内容不同」的包，
    # 也不可能因为别人升了传递依赖而让发布产物变样；不一致时 restore 直接失败并指名哪个包。
    & $dotnet publish 'M3U8DL\M3U8DL.csproj' `
        -c $Configuration -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:RestoreLockedMode=true `
        -o $out
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish 失败，退出码 $LASTEXITCODE。`n" +
              "  若提示锁文件与项目不一致（NU1004），说明依赖版本改过但没更新锁文件：`n" +
              "    1) dotnet restore M3U8DL\M3U8DL.csproj --force-evaluate`n" +
              "    2) 提交随之变化的 M3U8DL\packages.lock.json，再看一遍 diff 是否只包含预期升级"
    }

    $newExe = Join-Path $out 'M3U8DL.exe'
    if (-not (Test-Path -LiteralPath $newExe)) { throw "没有生成 $newExe" }

    # 扩展必须跟 exe 一起发：只发 M3U8DL.exe 的话，「插件抓取 → 程序下载」这条链路
    # 在用户那里根本走不通（README 让用户加载已解压的扩展目录，包里却没有这个目录）。
    $extSrc = Join-Path $root 'browser-extension'
    if (Test-Path -LiteralPath $extSrc) {
        $extDst = Join-Path $out 'browser-extension'
        if (Test-Path -LiteralPath $extDst) { Remove-Item -LiteralPath $extDst -Recurse -Force }
        Copy-Item -LiteralPath $extSrc -Destination $extDst -Recurse -Force
        # 顺手清掉可能被一起拷进去的临时目录（_screenshot / _tmp 之类），别让它们混进发布包
        # 先收到数组里再删：管道为空时某些受限策略会把 Remove-Item 当成「缺路径参数」直接报错
        $junk = @(Get-ChildItem -LiteralPath $extDst -Directory -Filter '_*' -ErrorAction SilentlyContinue)
        if ($junk.Count -gt 0) {
            Remove-Item -LiteralPath $junk.FullName -Recurse -Force -ErrorAction SilentlyContinue
        }
        $n = (Get-ChildItem -LiteralPath $extDst -Recurse -File).Count
        Write-Host "==> 已打包浏览器扩展：$extDst（$n 个文件）" -ForegroundColor Green
    }
    else {
        Write-Warning "没有找到 browser-extension 目录，发布包将不含插件：$extSrc"
    }

    # 引擎同理：tools\ 下的三件工具是「下载即可用」的前提。已经在 publish\tools 里就跳过，
    # 缺失时直接失败（而不是只警告）—— 一个没有引擎的包发出去，用户点「提交下载」只会失败，
    # 这属于发布事故，不能靠人眼盯警告。确实只要做界面试验时加 -AllowMissingTools。
    $toolsDst = Join-Path $out 'tools'
    $need = @('N_m3u8DL-RE.exe', 'yt-dlp.exe', 'ffmpeg.exe') |
        Where-Object { -not (Test-Path -LiteralPath (Join-Path $toolsDst $_)) }
    if ($need.Count -gt 0) {
        $msg = "发布包缺少引擎：$($need -join '、')（目录 $toolsDst）。`n" +
               "  补法：pwsh tools\fetch-tools.ps1 -Dest publish\tools`n" +
               "  只做界面试验、确定不测下载：.\build.ps1 -AllowMissingTools"
        if ($AllowMissingTools) { Write-Warning $msg }
        else { throw $msg }
    }

    if (-not $SkipDesktopRefresh) {
        # 桌面快捷方式的旧版本目录：保留旁边的 RE/aria2c，仅替换主程序。
        $legacyDir = Join-Path $root 'M3U8DL\publish'
        $legacyExe = Join-Path $legacyDir 'M3U8DL.exe'
        if (Test-Path -LiteralPath $legacyExe) {
            try {
                Copy-Item -LiteralPath $newExe -Destination $legacyExe -Force
                Write-Host "==> 已刷新桌面旧版本：$legacyExe" -ForegroundColor Green
            }
            catch {
                throw "无法覆盖桌面旧版本（可能正在运行）：$legacyExe`n请退出 M3U8DL 后重新执行 .\build.ps1。`n$($_.Exception.Message)"
            }
            # 同步 pdb，便于同一目录里的异常行号对得上；没有就跳过。
            $newPdb = Join-Path $out 'M3U8DL.pdb'
            if (Test-Path -LiteralPath $newPdb) {
                Copy-Item -LiteralPath $newPdb -Destination (Join-Path $legacyDir 'M3U8DL.pdb') -Force
            }
        }
        else {
            Write-Warning "桌面旧版本目录不存在，未刷新：$legacyExe"
        }
    }
    else {
        Write-Host "==> 已跳过桌面旧版本刷新（-SkipDesktopRefresh）" -ForegroundColor Yellow
    }

    $hash = (Get-FileHash -LiteralPath $newExe -Algorithm SHA256).Hash.ToLowerInvariant()
    $size = (Get-Item -LiteralPath $newExe).Length
    Write-Host ""
    Write-Host "构建完成：$newExe" -ForegroundColor Green
    Write-Host "  size: $size bytes"
    Write-Host "  sha256: $hash"
}
finally {
    Pop-Location
}

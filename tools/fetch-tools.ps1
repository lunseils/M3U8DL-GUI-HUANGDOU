#Requires -Version 7.0
<#
.SYNOPSIS
    把发布包所需的第三方引擎下载到 tools\，并记录版本与 SHA256。

.DESCRIPTION
    源码仓库不保存二进制（见 .gitignore），但 Release 包必须「下载即可用」：
    CI 与本地打包都跑这个脚本，把下面三件工具放到 M3U8DL.exe 同级的 tools\ 下，
    程序启动时由 BundledTools 自动识别（PATH → 程序目录 → tools\ → bin\）。

      tools\N_m3u8DL-RE.exe   RE 引擎（必需）
      tools\yt-dlp.exe        yt-dlp 引擎（默认引擎，必需）
      tools\ffmpeg.exe        合并 / 转封装（默认合并方式必需）
      tools\tools.lock.json   版本、来源 URL、SHA256、大小

    已存在且 SHA256 与 lock 一致的文件默认复用，不会重复下载；-Force 强制重下。

.PARAMETER Dest
    输出目录，默认是本脚本所在的 tools\。

.PARAMETER ReTag
    N_m3u8DL-RE 的 Release 标签，默认 v0.6.0-beta。
    注意：官方 Release 停在 2026-06，之后 master 上还有一批下载相关修复没有发版
    （HTTP/2 协商回退、超时语义、并发临时目录竞态等）。想拿这些修复用 -ReSource。

.PARAMETER ReSource
    改为直接从源码构建 N_m3u8DL-RE，值是分支名或 commit（如 main / 739eb85）。
    AOT 编译需要 MSVC 链接器 + Windows SDK；缺环境时会自动回退到 -ReTag 的 Release。

.PARAMETER YtDlpTag
    yt-dlp 的 Release 标签；latest 表示取最新正式版。

.PARAMETER FfmpegUrl
    FFmpeg 压缩包地址，默认 gyan.dev 的 release essentials（体积小于 full，够合并用）。

.EXAMPLE
    pwsh tools\fetch-tools.ps1

.EXAMPLE
    pwsh tools\fetch-tools.ps1 -SkipFfmpeg -Force

.EXAMPLE
    # CI 里只取工具、不重复下载已缓存的版本
    pwsh tools\fetch-tools.ps1 -Dest dist\tools
.EXAMPLE
    # 想要 master 上尚未发版的下载修复：直接源码构建
    pwsh tools\fetch-tools.ps1 -ReSource main -SkipYtDlp -SkipFfmpeg
#>
[CmdletBinding()]
param(
    [string]$Dest = $PSScriptRoot,
    [string]$ReTag = 'v0.6.0-beta',
    [string]$ReSource = '',
    [string]$YtDlpTag = 'latest',
    [string]$FfmpegUrl = 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip',
    [switch]$SkipRe,
    [switch]$SkipYtDlp,
    [switch]$SkipFfmpeg,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$ProgressPreference = 'SilentlyContinue'

New-Item -ItemType Directory -Force -Path $Dest | Out-Null
$Dest = (Resolve-Path -LiteralPath $Dest).Path
$lockPath = Join-Path $Dest 'tools.lock.json'
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('m3u8dl-tools-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force -Path $tmp | Out-Null

# 认证：CI 用 GITHUB_TOKEN / GH_TOKEN，本地退到 gh CLI 的已登录凭据。
# 未认证的 REST API 只有 60 次/小时，一个 IP 上跑几次就会撞限流（CI 里表现为 403 rate limit）。
$token = if ($env:GITHUB_TOKEN) { $env:GITHUB_TOKEN }
         elseif ($env:GH_TOKEN) { $env:GH_TOKEN }
         else {
             try { (& gh auth token 2>$null | Select-Object -First 1) } catch { $null }
         }
$headers = @{
    'User-Agent' = 'M3U8DL-GUI-HUANGDOU-build'
    'Accept'     = 'application/vnd.github+json'
}
if ($token) { $headers['Authorization'] = "Bearer $token" }

# 旧的 lock：用于「文件已在且没被改过就复用」与版本漂移提示
$previous = if (Test-Path -LiteralPath $lockPath)
{
    try { Get-Content -LiteralPath $lockPath -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $null }
}
else { $null }

$records = @()

function Save-File([string]$Url, [string]$Path)
{
    for ($i = 1; $i -le 3; $i++)
    {
        try
        {
            Write-Host "  ↓ $Url"
            Invoke-WebRequest -Uri $Url -OutFile $Path -Headers $headers -TimeoutSec 900
            return
        }
        catch
        {
            if ($i -eq 3) { throw "下载失败（已重试 3 次）：$Url`n$($_.Exception.Message)" }
            Write-Warning "第 $i 次下载失败，2 秒后重试：$($_.Exception.Message)"
            Start-Sleep -Seconds (2 * $i)
        }
    }
}

function Get-AssetUrl([string]$Repo, [string]$Tag, [scriptblock]$Filter)
{
    $url = if ($Tag -eq 'latest') { "https://api.github.com/repos/$Repo/releases/latest" }
           else { "https://api.github.com/repos/$Repo/releases/tags/$Tag" }
    $rel = Invoke-RestMethod -Uri $url -Headers $headers -TimeoutSec 60
    $asset = $rel.assets | Where-Object $Filter | Select-Object -First 1
    if (-not $asset) { throw "在 $Repo 的 $($rel.tag_name) 里找不到匹配资源" }
    [pscustomobject]@{
        Url     = $asset.browser_download_url
        Tag     = $rel.tag_name
        Name    = $asset.name
        Size    = $asset.size
    }
}

function Get-PreviousHash([string]$FileName)
{
    if (-not $previous) { return $null }
    $hit = $previous | Where-Object { $_.name -eq $FileName } | Select-Object -First 1
    if ($hit) { return [string]$hit.sha256 }
    return $null
}

function Test-Reuse([string]$FileName, [string]$Version, [string]$Url)
{
    $path = Join-Path $Dest $FileName
    if ($Force -or -not (Test-Path -LiteralPath $path)) { return $null }
    $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
    $old = Get-PreviousHash $FileName
    if ($old -and $old -ne $hash)
    {
        Write-Warning "$FileName 与上次记录的 SHA256 不一致（可能被替换），将重新下载"
        return $null
    }
    Write-Host "  = 复用已有 $FileName（$([math]::Round((Get-Item $path).Length / 1MB, 1)) MB）"
    [pscustomobject]@{
        name    = $FileName
        version = $Version
        source  = $Url
        sha256  = $hash
        size    = (Get-Item $path).Length
    }
}

function Add-Record([string]$FileName, [string]$Version, [string]$Url, [string]$SourcePath)
{
    $target = Join-Path $Dest $FileName
    Copy-Item -LiteralPath $SourcePath -Destination $target -Force
    $item = Get-Item -LiteralPath $target
    $hash = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant()
    $old = Get-PreviousHash $FileName
    if ($old -and $old -ne $hash)
    {
        Write-Warning "$FileName 版本内容与上次构建不同（$($Version)）：$old → $hash"
    }
    $script:records += [pscustomobject]@{
        name    = $FileName
        version = $Version
        source  = $Url
        sha256  = $hash
        size    = $item.Length
    }
}

function Initialize-MsvcEnv
{
    if ($env:LIB -and $env:INCLUDE) { return $true }

    # vswhere 找不到时再扫常见安装位置（BuildTools 也可能装在非默认盘）
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $candidates = @('C:\tools\vsbuildtools\VC\Tools\MSVC',
                    (Join-Path $env:ProgramFiles 'Microsoft Visual Studio\2022\BuildTools\VC\Tools\MSVC'))
    if (Test-Path -LiteralPath $vswhere)
    {
        $vsPath = & $vswhere -latest -products * -property installationPath 2>$null
        if ($vsPath) { $candidates = @(Join-Path $vsPath 'VC\Tools\MSVC') + $candidates }
    }

    $msvc = $null
    foreach ($dir in $candidates)
    {
        if ($dir -and (Test-Path -LiteralPath $dir))
        {
            $msvc = Get-ChildItem -LiteralPath $dir -Directory | Sort-Object Name -Descending | Select-Object -First 1
            if ($msvc) { break }
        }
    }
    if (-not $msvc) { return $false }

    $sdkLibRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\Lib'
    $sdkIncRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\Include'
    if (-not (Test-Path -LiteralPath $sdkLibRoot)) { return $false }
    $sdk = Get-ChildItem -LiteralPath $sdkLibRoot -Directory | Sort-Object Name -Descending | Select-Object -First 1

    $env:LIB = (@((Join-Path $msvc.FullName 'lib\x64'),
                  (Join-Path $sdk.FullName 'ucrt\x64'),
                  (Join-Path $sdk.FullName 'um\x64')) -join ';')
    $env:INCLUDE = (@((Join-Path $msvc.FullName 'include'),
                      (Join-Path $sdkIncRoot "$($sdk.Name)\ucrt"),
                      (Join-Path $sdkIncRoot "$($sdk.Name)\um"),
                      (Join-Path $sdkIncRoot "$($sdk.Name)\shared")) -join ';')
    Write-Host "  ⚙ MSVC：$($msvc.Name) / SDK：$($sdk.Name)"
    return $true
}

function Build-ReFromSource([string]$Ref)
{
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw '找不到 dotnet SDK' }
    # 项目开了 NativeAOT，缺链接器会死在 advapi32.lib 上，这里先明确拦下
    if (-not (Initialize-MsvcEnv)) { throw '缺少 MSVC 链接器或 Windows SDK（NativeAOT 所需）' }

    $zip = Join-Path $tmp ('re-src-' + ($Ref -replace '[^\w.-]', '_') + '.zip')
    Save-File "https://codeload.github.com/nilaoda/N_m3u8DL-RE/zip/refs/heads/$Ref" $zip

    $src = Join-Path $tmp 're-src'
    if (Test-Path -LiteralPath $src) { Remove-Item -LiteralPath $src -Recurse -Force }
    # 用 ZipFile 而不是 Expand-Archive：后者在 Windows PowerShell 5.1 下会刷满进度条
    Add-Type -AssemblyName System.IO.Compression.FileSystem -ErrorAction SilentlyContinue
    [System.IO.Compression.ZipFile]::ExtractToDirectory($zip, $src)

    $proj = Get-ChildItem -LiteralPath $src -Recurse -Filter 'N_m3u8DL-RE.csproj' -File |
            Where-Object { $_.Directory.Name -eq 'N_m3u8DL-RE' } | Select-Object -First 1
    if (-not $proj) { throw '源码包里找不到 N_m3u8DL-RE.csproj' }

    $outDir = Join-Path $tmp 're-out'
    if (Test-Path -LiteralPath $outDir) { Remove-Item -LiteralPath $outDir -Recurse -Force }

    Write-Host '  ⚙ AOT 编译中（首次约 1~3 分钟）...'
    $log = Join-Path $tmp 're-build.log'
    & dotnet publish $proj.FullName -c Release -r win-x64 -o $outDir --nologo *> $log
    $exe = Join-Path $outDir 'N_m3u8DL-RE.exe'
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $exe))
    {
        Get-Content -LiteralPath $log -Tail 20 | ForEach-Object { Write-Host "    $_" }
        throw "源码构建失败（退出码 $LASTEXITCODE）"
    }
    return $exe
}

try
{
    Write-Host "随包工具 → $Dest"

    # ---------------- N_m3u8DL-RE ----------------
    if (-not $SkipRe)
    {
        Write-Host '[1/3] N_m3u8DL-RE'
        $done = $false

        # 走源码构建：官方 Release 停在 2026-06，master 上还有一批下载相关修复
        if ($ReSource)
        {
            try
            {
                $srcUrl = "https://codeload.github.com/nilaoda/N_m3u8DL-RE/zip/refs/heads/$ReSource"
                # 版本标识优先用 commit，拿不到 API 就退回压缩包的 ETag（两者都随内容变）
                $sha = try
                {
                    $c = Invoke-RestMethod -Uri "https://api.github.com/repos/nilaoda/N_m3u8DL-RE/commits/$ReSource" `
                                           -Headers $headers -TimeoutSec 60
                    $c.sha.Substring(0, 8)
                }
                catch
                {
                    try
                    {
                        $head = Invoke-WebRequest -Uri $srcUrl -Method Head -Headers $headers -UseBasicParsing -TimeoutSec 60
                        # ETag 形如 W/"d962f1a…"：直接 Trim('"') 会留下 W/" 前缀，必须按十六进制串提取
                        $etag = [string]$head.Headers['ETag']
                        if ($etag -match '([0-9a-fA-F]{8,})') { $Matches[1].Substring(0, 8) } else { 'unknown' }
                    }
                    catch { 'unknown' }
                }

                $version = "$ReSource@$sha"
                # 只有 commit 变了才重建，否则复用上次的产物
                $lockVer = ($previous.tools | Where-Object { $_.name -eq 'N_m3u8DL-RE.exe' }).version
                $reuse = $null
                if (-not $Force -and $lockVer -eq $version)
                {
                    $reuse = Test-Reuse 'N_m3u8DL-RE.exe' $version $srcUrl
                }
                if ($reuse) { $script:records += $reuse }
                else
                {
                    $exe = Build-ReFromSource $ReSource
                    Add-Record 'N_m3u8DL-RE.exe' $version $srcUrl $exe
                    Write-Host "  ✓ 源码构建完成：$version"
                }
                $done = $true
            }
            catch
            {
                Write-Warning "源码构建失败，回退到 Release $ReTag：$($_.Exception.Message)"
            }
        }

        if (-not $done)
        {
            $asset = Get-AssetUrl 'nilaoda/N_m3u8DL-RE' $ReTag {
                $_.name -match 'win-x64' -and $_.name -match '\.zip$'
            }
            $reuse = Test-Reuse 'N_m3u8DL-RE.exe' $asset.Tag $asset.Url
            if ($reuse) { $script:records += $reuse }
            else
            {
                $zip = Join-Path $tmp $asset.Name
                Save-File $asset.Url $zip
                $out = Join-Path $tmp 're'
                Expand-Archive -LiteralPath $zip -DestinationPath $out -Force
                $exe = Get-ChildItem -LiteralPath $out -Filter 'N_m3u8DL-RE.exe' -Recurse -File |
                       Select-Object -First 1
                if (-not $exe) { throw "压缩包里没有 N_m3u8DL-RE.exe：$($asset.Name)" }
                Add-Record 'N_m3u8DL-RE.exe' $asset.Tag $asset.Url $exe.FullName
            }
        }
    }

    # ---------------- yt-dlp ----------------
    if (-not $SkipYtDlp)
    {
        Write-Host '[2/3] yt-dlp'
        $asset = Get-AssetUrl 'yt-dlp/yt-dlp' $YtDlpTag { $_.name -eq 'yt-dlp.exe' }
        $reuse = Test-Reuse 'yt-dlp.exe' $asset.Tag $asset.Url
        if ($reuse) { $script:records += $reuse }
        else
        {
            $file = Join-Path $tmp 'yt-dlp.exe'
            Save-File $asset.Url $file
            Add-Record 'yt-dlp.exe' $asset.Tag $asset.Url $file
        }
    }

    # ---------------- FFmpeg ----------------
    if (-not $SkipFfmpeg)
    {
        Write-Host '[3/3] FFmpeg'
        $version = 'gyan-release-essentials'
        $reuse = Test-Reuse 'ffmpeg.exe' $version $FfmpegUrl
        if ($reuse) { $script:records += $reuse }
        else
        {
            $zip = Join-Path $tmp 'ffmpeg.zip'
            Save-File $FfmpegUrl $zip
            $out = Join-Path $tmp 'ffmpeg'
            Expand-Archive -LiteralPath $zip -DestinationPath $out -Force
            $exe = Get-ChildItem -LiteralPath $out -Filter 'ffmpeg.exe' -Recurse -File |
                   Select-Object -First 1
            if (-not $exe) { throw 'FFmpeg 压缩包里没有 ffmpeg.exe' }
            # 用解压目录名当版本号（gyan 的包名形如 ffmpeg-7.1.1-essentials_build）
            $dirName = Split-Path (Split-Path $exe.FullName -Parent) -Parent | Split-Path -Leaf
            if ($dirName -match '^ffmpeg-') { $version = $dirName }
            Add-Record 'ffmpeg.exe' $version $FfmpegUrl $exe.FullName
        }
    }

    # ---------------- 记录与自检 ----------------
    [pscustomobject]@{ generatedAt = (Get-Date).ToUniversalTime().ToString('o'); tools = $records } |
        ConvertTo-Json -Depth 4 |
        Set-Content -LiteralPath $lockPath -Encoding utf8

    Write-Host ''
    Write-Host '随包工具清单：'
    $records | ForEach-Object {
        '{0,-18} {1,-32} {2,8:N1} MB  {3}' -f $_.name, $_.version, ($_.size / 1MB), $_.sha256
    } | Write-Host

    # 能跑就顺手验一下，跑不起来只告警（例如 CI 里缺 VC 运行库）
    foreach ($r in $records)
    {
        $exe = Join-Path $Dest $r.name
        $arg = if ($r.name -eq 'ffmpeg.exe') { '-version' } else { '--version' }
        try
        {
            $ver = (& $exe $arg 2>&1 | Select-Object -First 1)
            Write-Host ("  ✓ {0}: {1}" -f $r.name, $ver)
        }
        catch
        {
            Write-Warning ("{0} 无法执行（请确认 VC++ 运行库 / 架构匹配）：{1}" -f $r.name, $_.Exception.Message)
        }
    }
}
finally
{
    try { Remove-Item -LiteralPath $tmp -Recurse -Force } catch { }
}

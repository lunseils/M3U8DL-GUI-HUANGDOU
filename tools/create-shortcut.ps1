#requires -Version 5.1
<#
    创建桌面 / 开始菜单快捷方式（幂等：重复执行只覆盖同一份 .lnk）
    用法：
        powershell -ExecutionPolicy Bypass -File .\tools\create-shortcut.ps1
        powershell -ExecutionPolicy Bypass -File .\tools\create-shortcut.ps1 -Scope Both
        powershell -ExecutionPolicy Bypass -File .\tools\create-shortcut.ps1 -Name "短剧下载器" -Target "D:\x\M3U8DL.exe"

    目标优先级：-Target > publish_run\M3U8DL.exe > Release 输出 > Debug 输出
    图标：用 exe 内嵌图标（csproj ApplicationIcon=app.ico），不引外部 ico，工程搬家也不会掉图标
#>
[CmdletBinding()]
param(
    [string]$Name = 'M3U8DL 短剧下载器',
    [string]$Target,
    [ValidateSet('Desktop', 'StartMenu', 'Both')]
    [string]$Scope = 'Desktop'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if (-not $Target) {
    $candidates = @(
        (Join-Path $root 'publish_run\M3U8DL.exe'),
        (Join-Path $root 'M3U8DL\bin\Release\net10.0-windows\M3U8DL.exe'),
        (Join-Path $root 'M3U8DL\bin\Debug\net10.0-windows\M3U8DL.exe')
    )
    $Target = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $Target -or -not (Test-Path $Target)) {
    throw '找不到 M3U8DL.exe，请先运行 .\refresh.ps1 完成发布。'
}
$Target = (Resolve-Path $Target).Path
$workDir = Split-Path -Parent $Target

# 图标直接用 exe 内嵌的那份（csproj 的 ApplicationIcon=app.ico，构建时已嵌进去）
# 不用仓库里的 app.ico 绝对路径：工程目录一搬或改名，快捷方式图标就会掉成白纸
$iconLoc = "$Target,0"

$dirs = @()
switch ($Scope) {
    'Desktop'   { $dirs += [Environment]::GetFolderPath('Desktop') }
    'StartMenu' { $dirs += [Environment]::GetFolderPath('Programs') }
    'Both'      { $dirs += [Environment]::GetFolderPath('Desktop'); $dirs += [Environment]::GetFolderPath('Programs') }
}

$shell = New-Object -ComObject WScript.Shell
foreach ($dir in $dirs) {
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $lnkPath = Join-Path $dir ($Name + '.lnk')

    $lnk = $shell.CreateShortcut($lnkPath)
    $lnk.TargetPath = $Target
    $lnk.WorkingDirectory = $workDir     # 必须指向 exe 所在目录，程序按相对路径读 config/ 与 userscripts/
    $lnk.IconLocation = $iconLoc
    $lnk.Description = 'M3U8DL 短剧下载器 - 一键分析 / 油猴脚本双通道'
    $lnk.WindowStyle = 1
    $lnk.Save()

    if (-not (Test-Path $lnkPath)) { throw ("快捷方式创建失败：{0}" -f $lnkPath) }

    # 回读校验：改完必须验证，不能只看 Save() 没报错
    $chk = $shell.CreateShortcut($lnkPath)
    $okTarget = $chk.TargetPath -eq $Target
    $okWork = $chk.WorkingDirectory -eq $workDir
    if (-not ($okTarget -and $okWork -and (Test-Path $chk.TargetPath) -and (Test-Path $chk.WorkingDirectory))) {
        throw ("快捷方式回读校验失败：target=[{0}] workdir=[{1}]" -f $chk.TargetPath, $chk.WorkingDirectory)
    }

    Write-Output ("OK  " + $lnkPath)
    Write-Output ("    target  = [" + $chk.TargetPath + "]")
    Write-Output ("    workdir = [" + $chk.WorkingDirectory + "]")
    Write-Output ("    icon    = [" + $chk.IconLocation + "]")
}

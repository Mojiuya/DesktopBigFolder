# 构建 DesktopBigFolder：中文注释见各参数说明。
# 默认输出 dist\publish\DesktopBigFolder.exe，并运行无 UI 自测。
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [switch]$NoSelfTest
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'src\DesktopBigFolder\DesktopBigFolder.csproj'
$publishDir = Join-Path $root 'dist\publish'
$icon = Join-Path $root 'src\DesktopBigFolder\Assets\app.ico'
$iconScript = Join-Path $root 'tools\make-icon.ps1'

function Write-Step([string]$text) {
    Write-Host ""
    Write-Host "== $text ==" -ForegroundColor Cyan
}

Write-Step '检查构建环境'
if (-not (Test-Path $icon)) {
    if (-not (Test-Path $iconScript)) { throw '缺少 Assets\app.ico，且找不到 tools\make-icon.ps1。' }
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $iconScript
    if ($LASTEXITCODE -ne 0) { throw '生成应用图标失败。' }
}

# 优先使用仓库内的便携 SDK；否则使用系统 dotnet。
$localDotnet = Join-Path $root 'tools\dotnet8\dotnet.exe'
$dotnet = if (Test-Path $localDotnet) { $localDotnet } else { (Get-Command dotnet -ErrorAction Stop).Source }
Write-Host "dotnet = $dotnet"

# 受限/隔离构建环境使用本地 NuGet 源；普通开发机没有该目录时使用默认配置。
$localPackages = Join-Path $root 'tools\nuget-packages'
$useLocalPackages = Test-Path $localPackages
if ($useLocalPackages) {
    $env:NUGET_PACKAGES = Join-Path $root 'tools\nuget-cache'
    $env:DOTNET_CLI_HOME = Join-Path $root 'tools\dotnet-home'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:DOTNET_NOLOGO = '1'
    # 受限构建环境可能无法读取真实用户目录下的 NuGet.Config；
    # 使用工作区内的临时 AppData 隔离，不影响普通用户配置。
    $workspaceAppData = Join-Path $root 'tools\appdata'
    if (Test-Path $workspaceAppData) {
        $env:APPDATA = Join-Path $workspaceAppData 'Roaming'
        $env:LOCALAPPDATA = Join-Path $workspaceAppData 'Local'
    }
    # 受限账户的系统 %TEMP% 可能不可写，MSBuild/编译器需要可写临时目录。
    $workspaceTemp = Join-Path $root 'tools\temp'
    New-Item -ItemType Directory -Force -Path $workspaceTemp | Out-Null
    $env:TMP = $workspaceTemp
    $env:TEMP = $workspaceTemp
    Write-Host "NuGet 本地源 = $localPackages"
    Write-Host "临时目录 = $workspaceTemp"
}

# 清理旧发布目录，避免安装包夹带上次构建的残留文件。
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }

$publishArgs = @(
    'publish', $project,
    '-c', $Configuration,
    '-r', 'win-x64',
    '--self-contained', 'true',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true',
    '-p:DebugType=None',
    '-p:DebugSymbols=false',
    '-o', $publishDir
)
if ($useLocalPackages) {
    $publishArgs += @('-p:RestoreConfigFile=' + (Join-Path $root 'NuGet.config'))
}

Write-Step '发布 win-x64 自包含单文件'
& $dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败，退出码 $LASTEXITCODE。" }

$exe = Join-Path $publishDir 'DesktopBigFolder.exe'
if (-not (Test-Path $exe)) { throw "未生成 $exe" }
Write-Host ("发布完成：{0} ({1:N1} MiB)" -f $exe, ((Get-Item $exe).Length / 1MB))

if (-not $NoSelfTest) {
    Write-Step '运行无 UI 自测（B1/C4/A3/路径安全）'
    # v1.14.0：自测改用 publish 的输入产物（非单文件 exe）。
    # 单文件 exe 启动时要解压到 %TEMP%\.net\DesktopBigFolder\<id>；用户正开着程序时
    # 同名 bundle 的解压目录被占用，进程会以 exit 160 秒退，而 Start-Process -Wait
    # 可能一直挂着——表现为“自测卡住、打包不动”。非单文件产物不经过解压，代码同源。
    $testExe = Join-Path $root 'src\DesktopBigFolder\bin\Release\net8.0-windows\win-x64\DesktopBigFolder.exe'
    if (-not (Test-Path $testExe)) { $testExe = $exe }
    $testData = Join-Path $root 'build\selftest-data'
    if (Test-Path $testData) { Remove-Item $testData -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $testData | Out-Null
    $oldData = $env:DESKTOPBIGFOLDER_DATA_DIR
    $env:DESKTOPBIGFOLDER_DATA_DIR = $testData
    $selftestLog = Join-Path $root 'selftest.log'
    if (Test-Path $selftestLog) { Remove-Item $selftestLog -Force }

    $proc = Start-Process -FilePath $testExe -ArgumentList '--selftest' -WorkingDirectory $root -PassThru
    # v1.14.1：-Wait 在本机偶发“进程已退出但脚本一直等”的情况（进程句柄被子进程/杀软占用）。
    # 改成带超时的等待：正常 5 秒内结束，180 秒仍未退出就判定失败并结束进程。
    if (-not $proc.WaitForExit(180000)) {
        try { $proc.Kill() } catch { }
        throw '自测进程 180 秒未退出，已强制结束。'
    }
    $env:DESKTOPBIGFOLDER_DATA_DIR = $oldData

    $dataLog = Join-Path $testData 'selftest.log'
    $content = $null
    if (Test-Path $selftestLog) { $content = Get-Content $selftestLog -Raw }
    elseif (Test-Path $dataLog) { $content = Get-Content $dataLog -Raw }
    if ($null -eq $content -or $content -notmatch 'SELFTEST_RESULT=PASS') {
        throw "自测未通过。请查看 $selftestLog 或 $dataLog（退出码 $($proc.ExitCode)）。"
    }
    Write-Host '自测结果：PASS' -ForegroundColor Green
}

$hash = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLowerInvariant()
$hashFile = Join-Path $publishDir 'DesktopBigFolder.exe.sha256'
"$hash  DesktopBigFolder.exe" | Set-Content -Path $hashFile -Encoding ASCII
Write-Host "SHA-256：$hash"
Write-Host "构建完成：$publishDir"

# 生成单个 .exe 安装包（Inno Setup）。
[CmdletBinding()]
param(
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$iss = Join-Path $root 'installer\DesktopBigFolder.iss'

if (-not $SkipBuild) {
    & (Join-Path $root 'build.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'build.ps1 失败。' }
}

Write-Host ''
Write-Host '== 查找 Inno Setup 编译器 ==' -ForegroundColor Cyan
$candidates = @(
    (Join-Path $root 'tools\InnoSetup6\app\ISCC.exe'),
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
)
$iscc = $candidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) {
    $cmd = Get-Command iscc -ErrorAction SilentlyContinue
    if ($cmd) { $iscc = $cmd.Source }
}
if (-not $iscc) {
    throw '找不到 ISCC.exe。请安装 Inno Setup 6.0.5+，或把便携编译器放到 tools\InnoSetup6\app\ISCC.exe。'
}
Write-Host "ISCC = $iscc"

# Inno Setup 6.0.5 的 InfoBeforeFile 对中文路径/文件名兼容性不稳定；
# 复制成 ASCII 文件名的临时说明页，内容仍为简体中文。
$notes = Join-Path $root 'installer\安装说明.txt'
$notesAscii = Join-Path $root 'installer\install-notes.txt'
if (-not (Test-Path $notes)) { throw "缺少安装说明：$notes" }
Copy-Item -LiteralPath $notes -Destination $notesAscii -Force

Write-Host ''
Write-Host '== 编译安装包 ==' -ForegroundColor Cyan
& $iscc $iss
if ($LASTEXITCODE -ne 0) { throw "Inno Setup 编译失败，退出码 $LASTEXITCODE。" }

# 版本号以安装脚本为唯一来源，避免脚本里写死版本与 iss/csproj 不一致。
$versionMatch = Select-String -Path $iss -Pattern '#define\s+MyAppVersion\s+"([^"]+)"' | Select-Object -First 1
if (-not $versionMatch) { throw "无法从 $iss 读取 MyAppVersion。" }
$appVersion = $versionMatch.Matches[0].Groups[1].Value

$setup = Join-Path $root "dist\DesktopBigFolder-Setup-$appVersion.exe"
if (-not (Test-Path $setup)) { throw "未找到安装包：$setup" }

# v1.9.0：把清单从 asInvoker 改成 requireAdministrator。
# Inno 生成的安装包默认不声明管理员权限，靠自身用 runas 二次启动来提权；
# 这条路径一旦被系统（SmartScreen / Smart App Control）或启动方阻断，用户看到的
# 就是「提示无法识别的应用、也不弹 UAC」。改清单后 UAC 由 Windows 在创建进程时弹出。
Write-Host ''
Write-Host '== 修正安装包清单（requireAdministrator）==' -ForegroundColor Cyan
& python (Join-Path $root 'tools\patch-setup-manifest.py') $setup
if ($LASTEXITCODE -ne 0) { throw "安装包清单修正失败，退出码 $LASTEXITCODE。" }
# 复核：文件里必须能找到 requireAdministrator。
$manifestOk = Select-String -Path $setup -Pattern 'requireAdministrator' -SimpleMatch -Quiet -Encoding Default
if (-not $manifestOk) { throw '安装包清单里没有 requireAdministrator，UAC 可能不会弹出。' }

# v1.11.0：可选代码签名。
# SmartScreen 对“未签名 + 带网络标记”的 exe 会弹“未知发布者 / 无法访问 SmartScreen，检查网络”，
# 这是 Windows 的安全机制，代码层面无法绕过。彻底消除需要 Authenticode 签名：
# 设置 DESKTOPBIGFOLDER_SIGN_CERT（PFX 路径）与可选的 DESKTOPBIGFOLDER_SIGN_PASSWORD 即可自动签。
# 没有证书时跳过；对带网络标记的本地文件可运行 tools\unblock-file.ps1 解除。
Write-Host ''
Write-Host '== 代码签名（可选）==' -ForegroundColor Cyan
$signCert = $env:DESKTOPBIGFOLDER_SIGN_CERT
if ($signCert) {
    if (-not (Test-Path $signCert)) { throw "找不到签名证书：$signCert" }

    $signtool = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if (-not $signtool) {
        $kitsRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
        if (Test-Path $kitsRoot) {
            foreach ($k in (Get-ChildItem $kitsRoot -Directory | Sort-Object Name -Descending)) {
                $candidate = Join-Path $k.FullName 'x64\signtool.exe'
                if (Test-Path $candidate) { $signtool = Get-Item $candidate; break }
            }
        }
    }
    if (-not $signtool) { throw '找不到 signtool.exe（需要 Windows SDK）。' }

    $targets = @($setup, (Join-Path $root 'dist\publish\DesktopBigFolder.exe')) | Where-Object { Test-Path $_ }
    foreach ($target in $targets) {
        $signArgs = @('sign', '/fd', 'SHA256', '/f', $signCert)
        if ($env:DESKTOPBIGFOLDER_SIGN_PASSWORD) {
            $signArgs += @('/p', $env:DESKTOPBIGFOLDER_SIGN_PASSWORD)
        }
        $signArgs += @('/tr', 'http://timestamp.digicert.com', '/td', 'SHA256', $target)
        & $signtool.Source @signArgs
        if ($LASTEXITCODE -ne 0) { throw "签名失败：$target" }
        Write-Host "已签名：$target" -ForegroundColor Green
    }
} else {
    Write-Host '未提供 DESKTOPBIGFOLDER_SIGN_CERT，跳过签名。' -ForegroundColor Yellow
    Write-Host '未签名安装包从网络下载后会被 SmartScreen 拦截；可运行 tools\unblock-file.ps1 解除网络标记，' -ForegroundColor Yellow
    Write-Host '或准备好代码签名证书后设置该环境变量再执行本脚本。' -ForegroundColor Yellow
}

# v1.9.0：同时产出一份免安装 ZIP。
# 用途有两个：① 解压即用的便携版；② 从网上下载的 exe 带“Mark of the Web”，
# SmartScreen 可能拦住它；压缩包解压后的文件不带这个标记，可以绕开“无法识别的应用”。
Write-Host ''
Write-Host '== 生成免安装 ZIP ==' -ForegroundColor Cyan
$publish = Join-Path $root 'dist\publish'
$zip = Join-Path $root "dist\DesktopBigFolder-$appVersion-portable.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $publish 'DesktopBigFolder.exe'), (Join-Path $root 'README.md'), (Join-Path $root 'LICENSE') -DestinationPath $zip -CompressionLevel Optimal
$zipHash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()

$hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
$hashFile = "$setup.sha256"
"$hash  DesktopBigFolder-Setup-$appVersion.exe" | Set-Content -Path $hashFile -Encoding ASCII
"$zipHash  DesktopBigFolder-$appVersion-portable.zip" | Set-Content -Path "$zip.sha256" -Encoding ASCII

Write-Host ''
Write-Host ("安装包：{0} ({1:N1} MiB)" -f $setup, ((Get-Item $setup).Length / 1MB)) -ForegroundColor Green
Write-Host "SHA-256：$hash"
Write-Host ("免安装包：{0} ({1:N1} MiB)  SHA-256：{2}" -f $zip, ((Get-Item $zip).Length / 1MB), $zipHash)
Write-Host "校验文件：$hashFile"

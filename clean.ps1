# 清理构建产物；不删除源码、文档和交付的安装包。
[CmdletBinding()]
param([switch]$All)
$root = $PSScriptRoot
$targets = @(
    (Join-Path $root 'src\DesktopBigFolder\bin'),
    (Join-Path $root 'src\DesktopBigFolder\obj'),
    (Join-Path $root 'build')
)
if ($All) {
    $targets += (Join-Path $root 'dist\publish')
    $targets += (Join-Path $root 'testdata')
}
foreach ($target in $targets) {
    if (Test-Path $target) {
        Remove-Item $target -Recurse -Force
        Write-Host "已删除 $target"
    }
}

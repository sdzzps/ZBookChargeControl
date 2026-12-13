#requires -Version 7.2
#requires -RunAsAdministrator
[CmdletBinding()]
param([switch]$Apply)

. "$PSScriptRoot\ChargeControl.ps1"
$lock = Enter-HpChargeControl
try {
    if ($Apply) {
        Write-Output '实验限充已启动。接电达到 80% 暂停，降至 78% 或断开电源恢复。请用 Ctrl+C 退出。'
        Watch-HpCharge -Apply -Samples 0
    } else {
        Write-Output '只读预览。最后一列为建议操作，不会写入。'
        Watch-HpCharge
    }
} finally {
    $lock.Dispose()
}

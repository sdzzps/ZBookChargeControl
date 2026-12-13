#requires -Version 7.2
#requires -RunAsAdministrator
[CmdletBinding()]
param([switch]$TestPause, [switch]$RestoreAuto)

. "$PSScriptRoot\ChargeControl.ps1"
if ($TestPause -eq $RestoreAuto) { throw 'Choose exactly one of -TestPause and -RestoreAuto.' }
$lock = Enter-HpChargeControl
try {
    if ($RestoreAuto) {
        Restore-HpAutomaticCharge
        Get-HpLiveState
        return
    }
    $before = Get-HpBatterySample
    if ($before.Mode -ne 'Maximize my battery duration' -or $before.Control -ne 0 -or
        !$before.Online -or !$before.Charging -or $before.Discharging -or
        $before.ChargeRate_mW -le 0 -or $before.ChargeRate_mW -gt 250000 -or
        $before.HpPercent -lt 30 -or $before.HpPercent -gt 98 -or
        [math]::Abs([double]$before.WindowsFull_mWh - $before.Full_mWh) -gt 20) {
        throw 'Test preconditions not met. No write.'
    }
    $before
    try {
        Set-HpChargePause $true
        $watch = [Diagnostics.Stopwatch]::StartNew()
        foreach ($second in 1, 5, 10, 15, 19) {
            Start-Sleep -Milliseconds ([math]::Max(0, $second * 1000 - [int]$watch.ElapsedMilliseconds))
            $sample = Get-HpLiveState
            $sample
            if ($sample.Control -ne 4 -or !$sample.Online -or $sample.Discharging -or
                $sample.Mode -ne $before.Mode -or $sample.Tag -ne $before.Tag -or
                $sample.WindowsFull_mWh -ne $before.WindowsFull_mWh -or
                ($second -ge 5 -and ($sample.Charging -or $sample.ChargeRate_mW -ne 0))) {
                throw 'Unexpected state. Ending the pause early.'
            }
        }
    } finally {
        Restore-HpAutomaticCharge
    }
    Start-Sleep -Seconds 8
    Get-HpLiveState
} finally {
    $lock.Dispose()
}

#requires -Version 7.2
. "$PSScriptRoot\Read-HpBattery.ps1"

function Enter-HpChargeControl {
    Assert-HpFirmware
    $created = $false
    $mutex = [Threading.Mutex]::new($false, 'Global\ZBookChargeControl.Hp844F', [ref]$created)
    if (!$created) {
        $mutex.Dispose()
        throw 'Another HP charge experiment is running.'
    }
    return $mutex
}

function Set-HpChargePause {
    param([Parameter(Mandatory)][bool]$Pause)
    Assert-HpFirmware
    $target = @(Get-CimInstance -Namespace root/wmi -ClassName hpqBIntM -OperationTimeoutSec 5)
    if ($target.Count -ne 1 -or !$target[0].Active) { throw 'Expected one active HP WMI interface.' }
    # 844F SBTC accepts battery index 0 followed by 5 (inhibit) or 0 (automatic).
    $data = [byte[]]::new(4)
    if ($Pause) { $data[1] = 5 }
    $request = New-CimInstance -Namespace root/wmi -ClassName hpqBDataIn -ClientOnly -Property @{
        Sign = [Text.Encoding]::ASCII.GetBytes('SECU')
        Command = [uint32]2
        CommandType = [uint32]0x2b
        Size = [uint32]4
        hpqBData = $data
    }
    $reply = Invoke-CimMethod -InputObject $target[0] -MethodName hpqBIOSInt0 -Arguments @{InData=$request} -OperationTimeoutSec 5
    $code = $reply.OutData.rwReturnCode
    if ($code -ne 0) { throw "HP rejected the charge control request (code $code)." }
}

function Restore-HpAutomaticCharge {
    for ($i = 0; $i -lt 3; $i++) {
        try {
            $current = (Get-HpBatteryPacket Control)[0]
            if ($current -eq 0) { return }
            if ($current -ne 4) { throw "Unexpected charge control state $current. No write." }
            Set-HpChargePause $false
            Start-Sleep -Milliseconds 400
            if ((Get-HpBatteryPacket Control)[0] -eq 0) { return }
        } catch { if ($i -eq 2) { throw } }
    }
    throw 'HP automatic charge was not confirmed. Retry -RestoreAuto.'
}

function Get-HpChargeAction {
    param($Sample, $Baseline, [bool]$OwnPause)
    if ($Sample.Mode -ne 'Maximize my battery duration' -or
        !$Baseline.Full_mWh -or $Baseline.Full_mWh -gt 200000 -or
        [math]::Abs([double]$Sample.WindowsFull_mWh - $Baseline.Full_mWh) -gt 20 -or
        $Sample.Tag -ne $Baseline.Tag -or !$Sample.Tag -or
        $null -eq $Sample.WindowsRemaining_mWh -or $Sample.WindowsRemaining_mWh -lt 0 -or
        $Sample.WindowsRemaining_mWh -gt $Sample.WindowsFull_mWh -or $null -eq $Sample.Online) {
        throw 'Battery, mode or capacity scale changed. Check the HP and Windows readings.'
    }
    if ($Sample.Control -ne ($OwnPause ? 4 : 0)) {
        throw "Unexpected controller state $($Sample.Control). Check for another charge policy."
    }
    $energy = 100L * $Sample.WindowsRemaining_mWh
    if ($OwnPause) {
        if (!$Sample.Online -or $energy -le 78L * $Sample.WindowsFull_mWh) { return 'Resume' }
        if ($Sample.Charging -or $Sample.Discharging -or $Sample.ChargeRate_mW -ne 0) {
            throw 'Pause readback disagrees with Windows power flow.'
        }
    } elseif ($Sample.Online -and !$Sample.Discharging -and $energy -ge 80L * $Sample.WindowsFull_mWh) {
        return 'Pause'
    }
    return 'Hold'
}

function Watch-HpCharge {
    param([switch]$Apply, [int]$Samples = 1)
    $owned = $false
    try {
        $baseline = Get-HpBatterySample
        $state = $baseline
        for ($i = 1; ; $i++) {
            $action = Get-HpChargeAction $state $baseline $owned
            $percent = [math]::Round(100 * $state.WindowsRemaining_mWh / $state.WindowsFull_mWh, 2)
            Write-Output "$($state.Time)  $percent%  AC=$($state.Online)  HP=$($state.Control)  $($state.ChargeRate_mW) mW  $action"
            if ($Apply -and $action -eq 'Pause') {
                # A timed-out method may still have reached the controller.
                $owned = $true
                Set-HpChargePause $true
                Start-Sleep -Milliseconds 1000
                if ((Get-HpBatteryPacket Control)[0] -ne 4) { throw 'HP did not confirm pause.' }
                Write-Output 'HP 已回读暂停。下一次采样核对功率。'
            } elseif ($Apply -and $action -eq 'Resume') {
                Restore-HpAutomaticCharge
                $owned = $false
                Write-Output 'HP 已回读自动充电。'
            }
            if ($Samples -gt 0 -and $i -ge $Samples) { break }
            Start-Sleep -Seconds 10
            $state = Get-HpLiveState
        }
    } finally {
        if ($owned) {
            Restore-HpAutomaticCharge
            Write-Output '退出前已确认 HP 恢复自动充电。'
        }
    }
}

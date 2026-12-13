#requires -Version 7.2
#requires -RunAsAdministrator
[CmdletBinding()]
param([switch]$ManualTransitions, [switch]$SleepReplug)

. "$PSScriptRoot\ChargeControl.ps1"
if ($ManualTransitions -and $SleepReplug) { throw 'Choose only one test sequence.' }
$lock = Enter-HpChargeControl
$trace = Join-Path $PSScriptRoot ("retention-{0:yyyyMMdd-HHmmss}-{1}.jsonl" -f (Get-Date), $PID)
$owned = $false

function Write-Trace {
    param($Event, $Data)
    $row = [ordered]@{At=(Get-Date).ToString('o'); Observer=$PID; Event=$Event; Data=$Data}
    $row | ConvertTo-Json -Depth 4 -Compress | Add-Content -LiteralPath $trace
}

function Read-State {
    param($Stage)
    $sample = Get-HpLiveState
    Write-Trace $Stage $sample
    if ($sample.Mode -ne 'Maximize my battery duration' -or
        $sample.WindowsFull_mWh -ne $before.WindowsFull_mWh -or
        $sample.Control -notin 0,4 -or $sample.WindowsPercent -notin (30..99)) {
        throw 'Unexpected power or firmware state.'
    }
    return $sample
}

function Send-OnePause {
    $state = Read-State 'BeforeWrite'
    if (!$state.Online -or !$state.Charging -or $state.Discharging -or $state.Control -ne 0 -or
        $state.ChargeRate_mW -le 0 -or $state.ChargeRate_mW -gt 250000) {
        throw 'Expected active AC charging with automatic control.'
    }
    # The observer never refreshes a pause. This short-lived child sends it exactly once.
    $script:owned = $true
    $worker = Start-Process -FilePath "$PSHOME\pwsh.exe" -WindowStyle Hidden -PassThru -Wait -WorkingDirectory $PSScriptRoot -ArgumentList @(
        '-NoProfile','-NonInteractive','-Command',
        '". .\ChargeControl.ps1; Set-HpChargePause $true"'
    )
    Write-Trace 'WriterExited' @{Writer=$worker.Id; ExitCode=$worker.ExitCode}
    if ($worker.ExitCode -ne 0) { throw 'Pause request failed.' }
    Start-Sleep -Seconds 2
    $paused = Read-State 'AfterExit'
    if (!$paused.Online -or $paused.Control -ne 4) { throw 'Pause not confirmed.' }
}

function Test-ManualTransitions {
    Write-Trace 'UnplugNow' $null
    $until = [DateTime]::UtcNow.AddMinutes(3)
    $seenDC = $false
    $plugged = $false
    while ([DateTime]::UtcNow -lt $until) {
        Start-Sleep -Seconds 2
        $state = Read-State 'PlugTest'
        if (!$state.Online) { $seenDC = $true }
        elseif ($seenDC) { $plugged = $true; break }
    }
    if (!$plugged) { throw 'Unplug and reconnect not observed.' }
    foreach ($i in 1..4) {
        Start-Sleep -Seconds 3
        $state = Read-State 'Reconnected'
        if (!$state.Online) { throw 'AC disconnected again.' }
    }
    if ($state.Control -eq 0) {
        # Record a fresh baseline if reconnecting cleared the original pause.
        Write-Trace 'ResetOnReconnect' $null
        Send-OnePause
        Start-Sleep -Seconds 5
        $state = Read-State 'Rearmed'
    }
    if ($state.Control -ne 4 -or $state.Charging -or $state.Discharging -or $state.ChargeRate_mW -ne 0) {
        throw 'Not paused before sleep.'
    }
    Test-SleepCycle
}

function Test-SleepCycle {
    $start = Get-Date
    Write-Trace 'SleepNow' $null
    $resumed = $false
    while ((Get-Date) -lt $start.AddMinutes(4)) {
        Start-Sleep -Seconds 3
        $events = @(Get-WinEvent -FilterHashtable @{
            LogName='System'; ProviderName='Microsoft-Windows-Kernel-Power'
            Id=42,107; StartTime=$start
        } -ErrorAction SilentlyContinue)
        if ($events.Count -gt 0 -and 107 -in $events.Id) {
            Write-Trace 'SleepEvents' @($events | Select-Object Id,TimeCreated,RecordId)
            try { Write-Trace 'FirstWakeControl' ([int](Get-HpBatteryPacket Control)[0]) }
            catch { Write-Trace 'WakeReadError' $_.Exception.Message }
            $resumed = $true
            break
        }
        $state = Read-State 'AwaitSleep'
        if (!$state.Online -or $state.Control -ne 4) {
            # A resume can race the preceding event-log query. Check again before
            # attributing a change to an awake unplug.
            Start-Sleep -Seconds 2
            $resume = Get-WinEvent -FilterHashtable @{
                LogName='System'; ProviderName='Microsoft-Windows-Kernel-Power'
                Id=107; StartTime=$start
            } -MaxEvents 1 -ErrorAction SilentlyContinue
            if (!$resume) { throw 'Power changed without a confirmed sleep cycle.' }
        }
    }
    if (!$resumed) { Write-Trace 'UnconfirmedSleep' $null }
    foreach ($i in 1..6) {
        $null = Read-State 'WakeCheck'
        Start-Sleep -Seconds 3
    }
}

try {
    Write-Output $trace
    $before = Get-HpBatterySample
    Write-Trace 'Baseline' $before
    if ($before.Control -ne 0 -or $before.HpPercent -lt 30 -or $before.HpPercent -gt 98 -or
        [math]::Abs([double]$before.WindowsFull_mWh - $before.Full_mWh) -gt 20) {
        throw 'Invalid baseline. No change.'
    }
    try {
        Send-OnePause
        $checks = $SleepReplug ? 2 : 6
        foreach ($i in 1..$checks) {
            Start-Sleep -Seconds 5
            $state = Read-State 'ExitTest'
            if (!$state.Online -or $state.Control -ne 4 -or $state.Charging -or $state.Discharging -or
                $state.ChargeRate_mW -ne 0) { throw 'Pause lost after writer exit.' }
        }
        if ($ManualTransitions) { Test-ManualTransitions }
        if ($SleepReplug) {
            Write-Trace 'SleepReplugRequested' $null
            Test-SleepCycle
        }
    } finally {
        if ($owned) {
            Restore-HpAutomaticCharge
            Write-Trace 'AutoConfirmed' $null
            foreach ($i in 1..4) {
                Start-Sleep -Seconds 4
                Write-Trace 'Recovery' (Get-HpLiveState)
            }
        }
    }
    Write-Trace 'Done' $null
} catch {
    Write-Trace 'Error' $_.Exception.Message
    throw
} finally {
    $lock.Dispose()
}

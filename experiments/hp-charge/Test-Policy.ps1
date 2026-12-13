#requires -Version 7.2
# No administrator rights, WMI calls or live battery access. All providers below are local doubles.
. "$PSScriptRoot\ChargeControl.ps1"
function Assert-HpFirmware {}
function Start-Sleep { param($Seconds, $Milliseconds) }
function New-CimInstance { param($Namespace, $ClassName, [switch]$ClientOnly, $Property) $Property }
function Get-CimInstance {
    param($Namespace, $ClassName, $OperationTimeoutSec, $Filter)
    switch ($ClassName) {
        hpqBIntM { @{Active=$true} }
        HP_BIOSEnumeration { @{CurrentValue='Maximize my battery duration'} }
        BatteryFullChargedCapacity { @{Active=$true; Tag=1; InstanceName='BAT0'; FullChargedCapacity=$script:full} }
        BatteryStatus {
            $script:index++
            $value = $script:sequence[$script:index]
            if ($value -eq 'failure') { throw 'simulated provider failure' }
            $charging = $script:control -eq 0 -or $script:stuck
            @{ Active=$true; Tag=1; InstanceName='BAT0'; PowerOnline=$value -ne 'offline'
               Charging=$charging; Discharging=$false; ChargeRate=($charging ? 10000 : 0)
               RemainingCapacity=($value -eq 'offline' ? 75000 : $value) }
        }
        Win32_Battery { @{EstimatedChargeRemaining=80} }
        default { throw "Unexpected CIM read $ClassName" }
    }
}
function Invoke-CimMethod {
    param($InputObject, $MethodName, $Arguments, $OperationTimeoutSec)
    $request = $Arguments.InData
    $payload = [Convert]::ToHexString($request.hpqBData)
    $packet = "$MethodName/$($request.Command)/$($request.CommandType)/$($request.Size)/$payload"
    switch ($packet) {
        'hpqBIOSInt128/1/7/1/00' {
            $bytes = [byte[]]::new(128)
            $bytes[0] = 118; $bytes[1] = 32
            $bytes[2] = 64; $bytes[3] = 31 # 8000 mAh
            $bytes[4] = 0; $bytes[5] = 25
            $bytes[16] = 30; $bytes[17] = 45 # 11550 mV
        }
        'hpqBIOSInt4/1/43/0/' { $bytes = [byte[]]@($script:control,0,0,0) }
        'hpqBIOSInt0/2/43/4/00050000' {
            $script:writes += 'P'
            $script:control = 4
            if ($script:timeout) { throw 'simulated timeout after pause' }
            $bytes = @()
        }
        'hpqBIOSInt0/2/43/4/00000000' {
            $script:writes += 'R'
            if (!$script:restoreFails) { $script:control = 0 }
            $bytes = @()
        }
        default { throw "Unexpected packet $packet" }
    }
    @{OutData=@{rwReturnCode=0;Data=$bytes}}
}
function Test-Scenario {
    param($Name, [object[]]$Values, [string]$Expected, [string]$ErrorText='',
        [switch]$Preview, [int]$Initial=0, [int]$Capacity=92400,
        [switch]$TimeoutAfterWrite, [switch]$StuckCharging, [switch]$NoRestore)
    $script:sequence = $Values
    $script:index = -1
    $script:control = $Initial
    $script:writes = ''
    $script:full = $Capacity
    $script:timeout = $TimeoutAfterWrite
    $script:stuck = $StuckCharging
    $script:restoreFails = $NoRestore
    $problem = ''
    try { Watch-HpCharge -Apply:(!$Preview) -Samples $Values.Count | Out-Null }
    catch { $problem = $_.Exception.Message }
    if ($script:writes -ne $Expected -or ($ErrorText -eq '' -and $problem) -or
        ($ErrorText -and !$problem.Contains($ErrorText))) {
        throw "$Name failed. Writes=$script:writes error=$problem"
    }
    "PASS $Name"
}
Test-Scenario Preview @(75000) '' -Preview
Test-Scenario Below @(73919) ''
Test-Scenario BoundaryAndExit @(73920,73920,72073) 'PR'
Test-Scenario Hysteresis @(73920,72072,72073,73919,73920) 'PRPR'
Test-Scenario Unplug @(75000,'offline',73000) 'PR'
Test-Scenario ExistingPause @(75000) '' 'Unexpected controller' -Initial 4
Test-Scenario OtherPolicy @(75000) '' 'Unexpected controller' -Initial 2
Test-Scenario ReducedCapacity @(73000) '' 'capacity scale' -Capacity 73920
Test-Scenario UnknownRemaining @(4294967295) '' 'capacity scale'
Test-Scenario LostProvider @(75000,'failure') 'PR' 'simulated provider failure'
Test-Scenario AmbiguousWrite @(75000) 'PR' 'simulated timeout' -TimeoutAfterWrite
Test-Scenario VerifyPower @(75000,75000) 'PR' 'power flow' -StuckCharging
Test-Scenario RecoveryFailure @(75000) 'PRRR' 'not confirmed' -NoRestore

# Cancel a running PowerShell pipeline while it is holding a simulated pause.
$signal = [Threading.ManualResetEventSlim]::new()
$record = [hashtable]::Synchronized(@{Control=0; Restored=$false})
$runner = [PowerShell]::Create()
try {
    $null = $runner.AddScript({
        param($Path, $Signal, $Record)
        . $Path
        function Get-HpBatterySample {
            @{Mode='Maximize my battery duration'; Tag=1; Online=$true; Control=0
              Full_mWh=92400; WindowsFull_mWh=92400; WindowsRemaining_mWh=75000
              Discharging=$false; ChargeRate_mW=10000; Time='mock'}
        }
        function Set-HpChargePause {
            param($Pause)
            $Record.Control = $Pause ? 4 : 0
            $Record.Restored = !$Pause
        }
        function Get-HpBatteryPacket { return ,([byte[]]@($Record.Control,0,0,0)) }
        function Get-HpLiveState { throw 'Unexpected second sample' }
        function Start-Sleep {
            param($Seconds,$Milliseconds)
            if ($Seconds -eq 10) { $Signal.Set(); Microsoft.PowerShell.Utility\Start-Sleep -Seconds 20 }
        }
        Watch-HpCharge -Apply -Samples 0
    }).AddArgument("$PSScriptRoot\ChargeControl.ps1").AddArgument($signal).AddArgument($record)
    $pending = $runner.BeginInvoke()
    if (!$signal.Wait(5000) -or $record.Control -ne 4) { throw "Pause missing. $($runner.Streams.Error)" }
    $runner.Stop()
    if (!$record.Restored -or $record.Control -ne 0) { throw 'Cancellation did not restore automatic charge.' }
    'PASS PipelineCancellation'
} finally {
    $runner.Dispose()
    $signal.Dispose()
}

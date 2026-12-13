#requires -Version 7.2
# Read-only probe for the 844F / Q71 firmware analyzed in docs/DEVELOPMENT.md.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Assert-HpFirmware {
    $key = Get-Item -LiteralPath 'HKLM:\HARDWARE\ACPI\DSDT\HPQOEM\844F____\00000000'
    $table = $key.GetValue('00000000')
    $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($table))
    if ($digest -ne '18AC626F81CF84CC49F6F7EB17DF865E12EBB85620BB693655D47720B68D385C') {
        throw 'Unverified DSDT. Check the actual firmware before using these queries.'
    }
}

function Get-HpBatteryPacket {
    param([ValidateSet('Capacity', 'Control')][string]$Query)
    Assert-HpFirmware
    $target = @(Get-CimInstance -Namespace root/wmi -ClassName hpqBIntM -OperationTimeoutSec 5)
    if ($target.Count -ne 1 -or !$target[0].Active) { throw 'Expected one active HP WMI interface.' }
    $capacity = $Query -eq 'Capacity'
    $size = $capacity ? 1 : 0
    $request = New-CimInstance -Namespace root/wmi -ClassName hpqBDataIn -ClientOnly -Property @{
        Sign = [Text.Encoding]::ASCII.GetBytes('SECU')
        Command = [uint32]1
        CommandType = [uint32]($capacity ? 7 : 0x2b)
        Size = [uint32]$size
        hpqBData = [byte[]]::new($size)
    }
    $method = $capacity ? 'hpqBIOSInt128' : 'hpqBIOSInt4'
    $reply = Invoke-CimMethod -InputObject $target[0] -MethodName $method -Arguments @{InData=$request} -OperationTimeoutSec ($capacity ? 20 : 5)
    if ($reply.OutData.rwReturnCode -ne 0) { throw "$method returned HP error $($reply.OutData.rwReturnCode)" }
    [byte[]]$bytes = $reply.OutData.Data
    if ($bytes.Length -ne ($capacity ? 128 : 4)) { throw "Unexpected $method output length." }
    return ,$bytes
}

function Get-HpLiveState {
    $mode = (Get-CimInstance -Namespace root/HP/InstrumentedBIOS -ClassName HP_BIOSEnumeration -Filter "Name='Battery Health Manager'" -OperationTimeoutSec 5).CurrentValue
    $control = Get-HpBatteryPacket Control
    $status = @(Get-CimInstance -Namespace root/wmi -ClassName BatteryStatus -OperationTimeoutSec 5)
    $fcc = @(Get-CimInstance -Namespace root/wmi -ClassName BatteryFullChargedCapacity -OperationTimeoutSec 5)
    if ($status.Count -ne 1 -or $fcc.Count -ne 1 -or !$status[0].Active -or !$fcc[0].Active -or
        $status[0].InstanceName -ne $fcc[0].InstanceName -or $status[0].Tag -ne $fcc[0].Tag) {
        throw 'Expected one matching battery and tag.'
    }
    $status = $status[0]
    [pscustomobject]@{
        Time = (Get-Date).ToString('o')
        Mode = $mode
        Control = [int]$control[0]
        Tag = $status.Tag
        Online = $status.PowerOnline
        Charging = $status.Charging
        Discharging = $status.Discharging
        ChargeRate_mW = $status.ChargeRate
        WindowsFull_mWh = $fcc[0].FullChargedCapacity
        WindowsRemaining_mWh = $status.RemainingCapacity
        WindowsPercent = (Get-CimInstance -ClassName Win32_Battery -OperationTimeoutSec 5).EstimatedChargeRemaining
    }
}

function Get-HpBatterySample {
    $info = Get-HpBatteryPacket Capacity
    $live = Get-HpLiveState
    $design = [BitConverter]::ToUInt16($info, 0)
    $full = [BitConverter]::ToUInt16($info, 2)
    $remaining = [BitConverter]::ToUInt16($info, 4)
    $mv = [BitConverter]::ToUInt16($info, 16)
    if (!$design -or $design -eq 65535 -or !$full -or $full -eq 65535 -or $remaining -eq 65535 -or !$mv -or $mv -eq 65535) {
        throw 'Invalid HP capacity data.'
    }
    $live | Add-Member -PassThru -NotePropertyMembers @{
        Design_mAh = $design
        Full_mAh = $full
        Remaining_mAh = $remaining
        Design_mV = $mv
        Full_mWh = [math]::Round($full * $mv / 1000)
        Remaining_mWh = [math]::Round($remaining * $mv / 1000)
        HpPercent = [math]::Round(100 * $remaining / $full, 2)
    }
}

if ($MyInvocation.InvocationName -ne '.') { Get-HpBatterySample }

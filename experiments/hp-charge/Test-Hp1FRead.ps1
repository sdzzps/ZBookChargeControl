#requires -Version 7.2
#requires -RunAsAdministrator
# Compare two HP read requests on this firmware only. No setting is written.
. "$PSScriptRoot\Read-HpBattery.ps1"
Assert-HpFirmware
$target = @(Get-CimInstance -Namespace root/wmi -ClassName hpqBIntM -OperationTimeoutSec 5)
if ($target.Count -ne 1 -or !$target[0].Active) { throw 'Expected one active HP WMI interface.' }

foreach ($test in @(@(0x2b,0), @(0x1f,0), @(0x1f,4), @(0x2b,0))) {
    $type, $length = $test
    $request = New-CimInstance -Namespace root/wmi -ClassName hpqBDataIn -ClientOnly -Property @{
        Sign = [Text.Encoding]::ASCII.GetBytes('SECU')
        Command = [uint32]1
        CommandType = [uint32]$type
        Size = [uint32]$length
        hpqBData = [byte[]]::new($length)
    }
    $reply = Invoke-CimMethod -InputObject $target[0] -MethodName hpqBIOSInt4 -Arguments @{InData=$request} -OperationTimeoutSec 10
    $code = $reply.OutData.rwReturnCode
    if ($null -eq $code) { throw 'Missing HP return code.' }
    [pscustomobject]@{
        Time = (Get-Date).ToString('o')
        Query = '0x{0:X2}' -f $type
        InputBytes = $length
        HpReturn = $code
        Response = $code -eq 0 ? [Convert]::ToHexString($reply.OutData.Data) : $null
    }
}

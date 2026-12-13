#requires -Version 7.2
#requires -RunAsAdministrator
$ErrorActionPreference="Stop"
. "$PSScriptRoot\..\experiments\hp-charge\Read-HpBattery.ps1"
$report="$PSScriptRoot\..\bin\obj\power-check.txt"
try {
    $mode=(Get-CimInstance -Namespace root/HP/InstrumentedBIOS -ClassName HP_BIOSEnumeration -Filter "Name='Battery Health Manager'").CurrentValue
    Set-Content -LiteralPath $report -Value "BIOS $mode"
    foreach($i in 1..4){
        $w=Get-CimInstance -Namespace root/wmi -ClassName BatteryStatus
        $b=Get-HpBatteryPacket Capacity
        $mv=[BitConverter]::ToUInt16($b,12)
        $ma=[BitConverter]::ToInt16($b,14)
        Add-Content -LiteralPath $report -Value "$(Get-Date -Format HH:mm:ss) AC=$($w.PowerOnline) WMI=$($w.DischargeRate) HP mV=$mv mA=$ma W=$($mv*$ma/1000000)"
        if($i -lt 4){ Start-Sleep -Seconds 2 }
    }
} catch { Add-Content -LiteralPath $report -Value $_.Exception.Message; throw }

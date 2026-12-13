#requires -Version 7.2
#requires -RunAsAdministrator
# Run only with the QA build and the previously verified ACPI table on the test machine.
$ErrorActionPreference='Stop'
. "$PSScriptRoot\..\experiments\hp-charge\ChargeControl.ps1"
Assert-HpFirmware
$exe=Join-Path $PSScriptRoot '..\bin\Release\net10.0-windows10.0.19041.0\win-x64\ZBookChargeControl.exe'
$report=Join-Path (Split-Path $exe) 'qa.txt'
if((Get-Item -LiteralPath $exe).VersionInfo.ProductName -ne 'ZBookChargeControl QA'){throw 'Build with -p:QA=true first.'}
if((Get-HpBatteryPacket Control)[0] -ne 0){throw 'Expected automatic charging before test.'}
if(Get-Process -Name ZBookChargeControl -ErrorAction SilentlyContinue){throw 'An instance is already active.'}
$proc=Start-Process -FilePath $exe -WindowStyle Hidden -ArgumentList '--hardware --exit-test --log' -PassThru
if(!$proc.WaitForExit(25000)){throw 'Inspect the running test.'}
$state=(Get-HpBatteryPacket Control)[0]
Add-Content -LiteralPath $report -Value "Exit code $($proc.ExitCode) independent HP read=$state"
if($state -eq 4){Restore-HpAutomaticCharge}
if($state -ne 0){throw 'Exit did not restore charging.'}

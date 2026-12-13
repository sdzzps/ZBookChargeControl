#requires -Version 7.2
[CmdletBinding()]
param([switch]$NoRestore)
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
$original=@{}
foreach($name in 'PATH','DOTNET_CLI_HOME','NUGET_PACKAGES','DOTNET_ROOT','DOTNET_CLI_TELEMETRY_OPTOUT'){
    $original[$name]=[Environment]::GetEnvironmentVariable($name)
}
try {
    if(Test-Path -LiteralPath '.\bin\obj\sdk10\dotnet.exe'){
        $env:DOTNET_ROOT="$PSScriptRoot\bin\obj\sdk10"
        $env:PATH="$env:DOTNET_ROOT;$env:PATH"
        $env:DOTNET_CLI_HOME="$PSScriptRoot\bin\obj\cli"
        $env:NUGET_PACKAGES="$PSScriptRoot\bin\obj\packages"
    }
    $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
    if([int]((dotnet --version).Split('.')[0]) -lt 10){throw 'Install .NET SDK 10 x64.'}
    $icons=New-Item -ItemType Directory -Path '.\bin\obj\icons' -Force
    & .\tools\Build-Icons.ps1 -OutputDirectory $icons.FullName
    $stage="$PSScriptRoot\bin\obj\publish-winui"
    $flags=@()
    if($NoRestore){$flags+='--no-restore'}
    dotnet publish .\ZBookChargeControl.csproj -c Release -o $stage -p:QA=false @flags
    if($LASTEXITCODE -ne 0){throw 'Publish failed.'}
    $exe='ZBookChargeControl.exe'
    Copy-Item -LiteralPath "$stage\$exe" -Destination ".\bin\$exe" -Force
    Get-Item -LiteralPath ".\bin\$exe"
} finally {
    foreach($name in $original.Keys){[Environment]::SetEnvironmentVariable($name,$original[$name])}
    Pop-Location
}

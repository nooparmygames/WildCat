#requires -Version 7.3
# Prepare the sample bindings and start the local Crafting host.
[CmdletBinding()]
param(
    [string] $SchemaExecutable = $(if ($env:WILDCAT_SCHEMA) { $env:WILDCAT_SCHEMA } else { 'schema' }),
    [switch] $PrepareOnly
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$schema = (Get-Command -Name $SchemaExecutable -CommandType Application -ErrorAction Stop).Source
$python = (Get-Command -Name python3, python -CommandType Application -ErrorAction SilentlyContinue |
    Select-Object -First 1).Source
if (!$python) {
    throw 'Install Python 3.10 or later and put it on PATH.'
}

Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    & $python tools/generate-wire.py --schema $schema
    dotnet run --project tools/WildCat.ModuleGen -- $schema `
        contracts/crafting/Crafting.schema contracts/crafting/operations.json `
        samples/Crafting/Generated/Shared samples/Crafting/Generated/Server samples/Crafting/Generated/Unreal
    & "$PSScriptRoot/sync-protocol.ps1"

    if ($PrepareOnly) {
        dotnet build samples/Crafting/Host/Crafting.Host.csproj
    } else {
        dotnet run --project samples/Crafting/Host/Crafting.Host.csproj --launch-profile Crafting
    }
} finally {
    Pop-Location
}

param(
    [Parameter(Mandatory)]
    [string]$EngineRoot,
    [int]$HostPort = 5021,
    [int]$RejectorPort = 5022,
    [int]$SiloPort = 11121,
    [int]$GatewayPort = 30021
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$engine = (Resolve-Path (Join-Path $EngineRoot 'Engine')).Path
$build = Join-Path $engine 'Build/BatchFiles/Build.bat'
$editor = Join-Path $engine 'Binaries/Win64/UnrealEditor-Cmd.exe'
if (!(Test-Path -LiteralPath $build) -or !(Test-Path -LiteralPath $editor)) {
    throw 'Supply the Unreal installation directory containing the Engine folder.'
}
$dotnet = (Get-Command dotnet).Source

$ports = @($HostPort, $RejectorPort, $SiloPort, $GatewayPort)
if (@($ports | Sort-Object -Unique).Count -ne $ports.Count -or ($ports | Where-Object { $_ -lt 1 -or $_ -gt 65535 })) {
    throw 'The smoke test requires four distinct TCP ports between 1 and 65535.'
}
if (Get-NetTCPConnection -LocalPort $ports -State Listen -ErrorAction SilentlyContinue) {
    throw 'A smoke test port is in use. Choose free ports with the script arguments.'
}

$run = Join-Path $repo ".tmp/unreal-smoke-$([Guid]::NewGuid().ToString('N').Substring(0, 8))"
New-Item -ItemType Directory -Path $run | Out-Null
$projectFolder = Join-Path $run 'Project'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Project') -Destination $projectFolder -Recurse
$project = Join-Path $projectFolder 'WildCatSmoke.uproject'
$plugin = Join-Path $projectFolder 'Plugins/WildCat'
New-Item -ItemType Directory -Path $plugin | Out-Null
Copy-Item -LiteralPath "$repo/unreal-sdk/WildCat.uplugin", "$repo/unreal-sdk/Source" -Destination $plugin -Recurse
$testSources = Join-Path $projectFolder 'Plugins/WildCatSmokeTest/Source/WildCatSmokeTest/Private'
Copy-Item -Path "$repo/samples/Crafting/Generated/Unreal/*.h" -Destination $testSources
Copy-Item -LiteralPath "$repo/samples/Crafting/Unreal/CraftingExample.h" -Destination $testSources

function Build-Host([string]$ProjectFile, [string]$Artifacts) {
    & $dotnet build $ProjectFile -c Debug --artifacts-path $Artifacts --nologo -verbosity quiet
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to build $ProjectFile."
    }
}

function Start-Host([string]$Assembly, [int]$Port, [string]$Directory, [string]$Name) {
    $arguments = @(('"' + $Assembly + '"'), '--urls', "http://127.0.0.1:$Port")
    Start-Process -FilePath $dotnet -ArgumentList $arguments -WorkingDirectory $Directory -WindowStyle Hidden -PassThru `
        -RedirectStandardOutput "$run/$Name.log" -RedirectStandardError "$run/$Name-errors.log"
}

function Wait-Host([System.Diagnostics.Process]$Process, [int]$Port) {
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    while ([DateTime]::UtcNow -lt $deadline -and !$Process.HasExited) {
        $probe = [System.Net.Sockets.TcpClient]::new()
        try {
            $probe.Connect('127.0.0.1', $Port)
            return
        } catch [System.Net.Sockets.SocketException] {
            Start-Sleep -Milliseconds 100
        } finally {
            $probe.Dispose()
        }
    }
    throw "The smoke test server did not start on port $Port. See $run."
}

Write-Host "Smoke test work directory $run"
$craftingHost = Join-Path $repo 'samples/Crafting/Host'
$rejector = Join-Path $PSScriptRoot 'SchemaRejector'
$craftingArtifacts = Join-Path $run 'CraftingArtifacts'
$rejectorArtifacts = Join-Path $run 'RejectorArtifacts'
Build-Host "$craftingHost/Crafting.Host.csproj" $craftingArtifacts
Build-Host "$rejector/SchemaRejector.csproj" $rejectorArtifacts

$buildLog = Join-Path $run 'UnrealBuild.log'
& $build UnrealEditor Win64 Development "-Project=$project" -WaitMutex -NoHotReload "-log=$run/UnrealBuildTool.log" *> $buildLog
if ($LASTEXITCODE -ne 0) {
    throw "Unreal build failed. See $buildLog."
}

$environment = @{
    ASPNETCORE_ENVIRONMENT = 'Development'
    WildCat__Orleans__SiloPort = [string]$SiloPort
    WildCat__Orleans__GatewayPort = [string]$GatewayPort
    WildCat__DevelopmentDiagnostics__Enabled = 'false'
    Logging__LogLevel__Default = 'Warning'
}
$previous = @{}
$processes = @()
try {
    foreach ($entry in $environment.GetEnumerator()) {
        $previous[$entry.Key] = [Environment]::GetEnvironmentVariable($entry.Key, 'Process')
        [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value, 'Process')
    }
    $craftingProcess = Start-Host "$craftingArtifacts/bin/Crafting.Host/debug/Crafting.Host.dll" $HostPort $craftingHost 'CraftingHost'
    $processes += $craftingProcess
    $rejectorProcess = Start-Host "$rejectorArtifacts/bin/SchemaRejector/debug/SchemaRejector.dll" $RejectorPort $rejector 'SchemaRejector'
    $processes += $rejectorProcess
    Wait-Host $craftingProcess $HostPort
    Wait-Host $rejectorProcess $RejectorPort

    $log = Join-Path $run 'UnrealSmoke.log'
    & $editor $project -run=WildCatSmoke -unattended -NoSplash -NullRHI -NoSound `
        "-Endpoint=ws://127.0.0.1:$HostPort/ws/v2" "-MismatchEndpoint=ws://127.0.0.1:$RejectorPort/ws/v2" `
        "-abslog=$log" *> "$run/UnrealOutput.log"
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $log) -or
        !(Select-String -LiteralPath $log -Pattern 'WILDCAT_UNREAL_SMOKE_PASSED' -Quiet)) {
        throw "Unreal smoke test failed. See $log."
    }
    Select-String -LiteralPath $log -Pattern 'WildCat smoke passed' | ForEach-Object { $_.Line }
    Write-Host "WILDCAT_UNREAL_SMOKE_PASSED. Log $log"
} finally {
    foreach ($process in $processes) {
        if (!$process.HasExited) {
            $process.Kill($true)
            $process.WaitForExit(5000) | Out-Null
        }
        $process.Dispose()
    }
    foreach ($key in $previous.Keys) {
        [Environment]::SetEnvironmentVariable($key, $previous[$key], 'Process')
    }
}

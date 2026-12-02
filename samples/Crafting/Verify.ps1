[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

function Get-AvailablePorts {
    $listeners = 1..3 | ForEach-Object { [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0) }
    try {
        foreach ($listener in $listeners) {
            $listener.Start()
        }
        return $listeners.LocalEndpoint.Port
    } finally {
        foreach ($listener in $listeners) {
            $listener.Stop()
        }
    }
}

$hostDirectory = Join-Path $PSScriptRoot 'Host'
$hostAssembly = Join-Path $hostDirectory "bin/$Configuration/net10.0/Crafting.Host.dll"
$clientAssembly = Join-Path $PSScriptRoot "Client/bin/$Configuration/net10.0/Crafting.Client.dll"
if (!(Test-Path -LiteralPath $hostAssembly) -or !(Test-Path -LiteralPath $clientAssembly)) {
    throw "Build the Crafting host and client in $Configuration before running this check."
}

$httpPort, $siloPort, $gatewayPort = Get-AvailablePorts
$stdout = New-TemporaryFile
$stderr = New-TemporaryFile
$hostProcess = $null
try {
    $arguments = @{
        FilePath = 'dotnet'
        ArgumentList = ('"{0}"' -f $hostAssembly)
        WorkingDirectory = $hostDirectory
        RedirectStandardOutput = $stdout.FullName
        RedirectStandardError = $stderr.FullName
        Environment = @{
            ASPNETCORE_URLS = "http://127.0.0.1:$httpPort"
            ASPNETCORE_ENVIRONMENT = 'Development'
            DOTNET_ENVIRONMENT = 'Development'
            WildCat__Orleans__Provider = 'Memory'
            WildCat__Orleans__SiloPort = "$siloPort"
            WildCat__Orleans__GatewayPort = "$gatewayPort"
            WildCat__DevelopmentDiagnostics__Enabled = 'false'
            Logging__LogLevel__Default = 'Warning'
        }
        PassThru = $true
    }
    if ($IsWindows) {
        $arguments.WindowStyle = 'Hidden'
    }
    $hostProcess = Start-Process @arguments

    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    $ready = $false
    while (!$ready -and !$hostProcess.HasExited -and [DateTime]::UtcNow -lt $deadline) {
        $probe = [Net.Sockets.TcpClient]::new()
        try {
            $probe.Connect('127.0.0.1', $httpPort)
            $ready = $true
        } catch [Net.Sockets.SocketException] {
            Start-Sleep -Milliseconds 200
        } finally {
            $probe.Dispose()
        }
    }
    if (!$ready) {
        throw 'The Crafting host did not start.'
    }

    dotnet $clientAssembly "ws://127.0.0.1:$httpPort/ws/v2"
} catch {
    Get-Content -LiteralPath $stderr.FullName,$stdout.FullName -Tail 50
    throw
} finally {
    if ($null -ne $hostProcess) {
        if (!$hostProcess.HasExited) {
            $hostProcess.Kill()
            [void] $hostProcess.WaitForExit(5000)
        }
        $hostProcess.Dispose()
    }
    Remove-Item -LiteralPath $stderr.FullName,$stdout.FullName -Force
}

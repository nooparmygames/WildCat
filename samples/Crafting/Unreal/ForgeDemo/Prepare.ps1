$ErrorActionPreference = 'Stop'
$sdk = (Resolve-Path (Join-Path $PSScriptRoot '../../../../unreal-sdk')).Path
$plugin = Join-Path $PSScriptRoot 'Plugins/WildCat'
New-Item -ItemType Directory -Force -Path $plugin | Out-Null
Copy-Item -LiteralPath "$sdk/WildCat.uplugin", "$sdk/Source" -Destination $plugin -Recurse -Force

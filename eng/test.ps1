. (Join-Path $PSScriptRoot 'common.ps1')
& (Join-Path $PSScriptRoot 'build.ps1')
Invoke-RelayTool 'dotnet' 'test YueLingRelay.slnx -c Release --no-build'

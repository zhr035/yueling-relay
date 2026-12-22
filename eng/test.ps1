param([ValidateSet('Debug', 'Release')][string]$Configuration = 'Release')
. (Join-Path $PSScriptRoot 'common.ps1')
& (Join-Path $PSScriptRoot 'build.ps1') -Configuration $Configuration
Invoke-RelayTool 'pnpm' 'run test:preview' (Join-Path $repoRoot 'web')
Invoke-RelayTool 'dotnet' "test YueLingRelay.slnx -c $Configuration --no-build"

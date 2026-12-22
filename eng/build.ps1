param([ValidateSet('Debug', 'Release')][string]$Configuration = 'Release')
. (Join-Path $PSScriptRoot 'common.ps1')
$web = Join-Path $repoRoot 'web'
Invoke-RelayTool 'pnpm' 'install --frozen-lockfile' $web
Invoke-RelayTool 'pnpm' 'build' $web
Invoke-RelayTool 'dotnet' "build YueLingRelay.slnx -c $Configuration -warnaserror"

. (Join-Path $PSScriptRoot 'common.ps1')
Add-Type -AssemblyName System.IO.Compression.FileSystem
$name = 'YueLingRelay-v1.0.0-win-x64'
$release = Join-Path $repoRoot 'artifacts\release'
$stage = Join-Path $release "staging\$name"
$zip = Join-Path $release "$name-portable.zip"
Invoke-RelayTool 'pnpm' 'install --frozen-lockfile' (Join-Path $repoRoot 'web')
Invoke-RelayTool 'pnpm' 'build' (Join-Path $repoRoot 'web')
foreach ($part in @('artifacts','artifacts\release','artifacts\release\staging',"artifacts\release\staging\$name")) {
    $path = Join-Path $repoRoot $part
    if ((Test-Path -LiteralPath $path) -and ((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Unexpected link in release path'
    }
}
if (Test-Path -LiteralPath $stage) {
    $resolved = (Resolve-Path -LiteralPath $stage).ProviderPath
    if ($resolved -ne [IO.Path]::GetFullPath($stage)) { throw 'Unexpected staging directory' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
Invoke-RelayTool 'dotnet' ('publish src\YueLingRelay.Desktop\YueLingRelay.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:PublishTrimmed=false -p:DebugType=None -p:DebugSymbols=false -warnaserror --artifacts-path artifacts\publish-build -o "artifacts\release\staging\' + $name + '"') $repoRoot 600
foreach ($file in @('LICENSE','THIRD-PARTY-NOTICES.md','licenses')) {
    Copy-Item -LiteralPath (Join-Path $repoRoot $file) -Destination $stage -Recurse -Force
}
foreach ($item in @('YueLingRelay.Desktop.exe','coreclr.dll','wwwroot\index.html','wwwroot\yueling-mascot.png','licenses\webview2.LICENSE.txt','WebView2Loader.dll')) {
    if (!(Test-Path -LiteralPath (Join-Path $stage $item))) { throw "Missing $item" }
}
$app = Get-Item -LiteralPath (Join-Path $stage 'YueLingRelay.Desktop.exe')
if ($app.VersionInfo.ProductVersion -ne '1.0.0') { throw 'Unexpected product version' }
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
$sum = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash.ToLowerInvariant()
"$sum  $name-portable.zip" | Set-Content -Encoding Ascii -LiteralPath (Join-Path $release 'SHA256SUMS.txt')
Write-Host "$zip $sum"

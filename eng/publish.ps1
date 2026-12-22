param([switch]$RequireInstaller, [switch]$SkipInstaller)

. (Join-Path $PSScriptRoot 'common.ps1')
if ($RequireInstaller -and $SkipInstaller) { throw 'Choose either -RequireInstaller or -SkipInstaller.' }
$iscc = $null
if (!$SkipInstaller) {
    $compiler = Get-Command iscc -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($compiler) { $iscc = $compiler.Source }
    else {
        foreach ($base in @(${env:ProgramFiles(x86)}, $env:ProgramFiles)) {
            if (!$base) { continue }
            $candidate = Join-Path $base 'Inno Setup 6\ISCC.exe'
            if (Test-Path -LiteralPath $candidate -PathType Leaf) { $iscc = $candidate; break }
        }
    }
    if (!$iscc -and $RequireInstaller) { throw 'Inno Setup 6 (ISCC.exe) is required to build the installer.' }
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$version = ([xml](Get-Content -Raw -LiteralPath (Join-Path $repoRoot 'Directory.Build.props'))).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid release version' }
$name = "YueLingRelay-v$version-win-x64"
$release = Join-Path $repoRoot 'artifacts\release'
$stage = Join-Path $release "staging\$name"
$zip = Join-Path $release "$name-portable.zip"
$setup = Join-Path $release "$name-Setup.exe"
$manifest = Join-Path $release 'SHA256SUMS.txt'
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
# Use the shipped runtimepack versions and this restore's ordered NuGet roots.
$assets = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $repoRoot 'artifacts\publish-build\obj\YueLingRelay.Desktop\project.assets.json') | ConvertFrom-Json
$deps = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $stage 'YueLingRelay.Desktop.deps.json') | ConvertFrom-Json
function Resolve-RuntimePack([string]$Id) {
    $prefix = "runtimepack.$Id/"
    $packs = @($deps.libraries.PSObject.Properties.Name | Where-Object { $_ -like "$prefix*" })
    if ($packs.Count -ne 1 -or $packs[0].Substring($prefix.Length) -notmatch '^10\.\d+\.\d+$') {
        throw "Missing or unexpected .NET 10 runtime pack: $Id"
    }
    $version = $packs[0].Substring($prefix.Length)
    foreach ($folder in $assets.packageFolders.PSObject.Properties.Name) {
        $path = Join-Path $folder "$($Id.ToLowerInvariant())\$version"
        if (Test-Path -LiteralPath $path -PathType Container) { return $path }
    }
    throw "Restored package not found: $Id/$version"
}
$runtime = Resolve-RuntimePack 'Microsoft.NETCore.App.Runtime.win-x64'
$desktop = Resolve-RuntimePack 'Microsoft.WindowsDesktop.App.Runtime.win-x64'
$licenses = Join-Path $stage 'licenses\dotnet'
[IO.Directory]::CreateDirectory($licenses) | Out-Null
Copy-Item -LiteralPath (Join-Path $runtime 'LICENSE.TXT') -Destination (Join-Path $licenses 'dotnet-runtime.LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $runtime 'THIRD-PARTY-NOTICES.TXT') -Destination (Join-Path $licenses 'dotnet-runtime.THIRD-PARTY-NOTICES.txt')
Copy-Item -LiteralPath (Join-Path $desktop 'LICENSE') -Destination (Join-Path $licenses 'windowsdesktop-runtime.LICENSE.txt')
foreach ($item in @(
    'YueLingRelay.Desktop.exe','coreclr.dll','wwwroot\index.html','wwwroot\yueling-mascot.png',
    'licenses\webview2.LICENSE.txt','WebView2Loader.dll',
    'licenses\dotnet\dotnet-runtime.LICENSE.txt',
    'licenses\dotnet\dotnet-runtime.THIRD-PARTY-NOTICES.txt',
    'licenses\dotnet\windowsdesktop-runtime.LICENSE.txt'
)) {
    $path = Join-Path $stage $item
    if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) {
        throw "Missing or empty: $item"
    }
}
$app = Get-Item -LiteralPath (Join-Path $stage 'YueLingRelay.Desktop.exe')
if ($app.VersionInfo.ProductVersion -ne $version) { throw 'Unexpected product version' }
foreach ($output in @($manifest, $setup, $zip)) {
    if (Test-Path -LiteralPath $output) {
        $old = Get-Item -LiteralPath $output -Force
        if ($old.PSIsContainer -or ($old.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Unexpected release output path'
        }
        Remove-Item -LiteralPath $output
    }
}
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
$zipSum = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash.ToLowerInvariant()
$lines = @()
if ($iscc) {
    $arguments = '/Q "/DMyAppVersion={0}" "/DSourceDir={1}" "/DOutputDir={2}" "installer\YueLingRelay.iss"' -f $version, $stage, $release
    Invoke-RelayTool $iscc $arguments $repoRoot 600
    $installer = Get-Item -LiteralPath $setup
    # Inno Setup 6 pads the text resource with spaces. Also verify the numeric resource.
    $info = $installer.VersionInfo
    $numeric = [version]::new($info.ProductMajorPart, $info.ProductMinorPart, $info.ProductBuildPart, $info.ProductPrivatePart)
    if ($installer.PSIsContainer -or $installer.Length -le 0 -or $installer.Length -gt 200MB -or
        $info.ProductVersion.TrimEnd(' ') -cne $version -or $numeric -ne [version]"$version.0") {
        throw 'Invalid installer size or product version'
    }
    $setupSum = (Get-FileHash -Algorithm SHA256 -LiteralPath $setup).Hash.ToLowerInvariant()
    $lines += "$setupSum  $name-Setup.exe"
}
elseif ($SkipInstaller) { Write-Host 'Installer skipped by request. Building portable ZIP only.' }
else { Write-Warning 'Inno Setup 6 (ISCC.exe) not found. Building portable ZIP only.' }
$lines += "$zipSum  $name-portable.zip"
$lines | Set-Content -Encoding Ascii -LiteralPath $manifest
$lines | ForEach-Object { Write-Host $_ }

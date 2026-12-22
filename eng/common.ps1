Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot

function Invoke-RelayTool {
    param(
        [string]$Tool,
        [string]$Arguments,
        [string]$Directory = $repoRoot,
        [int]$Seconds = 300
    )
    $binary = (Get-Command $Tool -CommandType Application | Select-Object -First 1).Source
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.WorkingDirectory = $Directory
    $info.FileName = $binary
    $info.Arguments = $Arguments
    if ($binary -match '\.cmd$') {
        $info.FileName = $env:ComSpec
        $info.Arguments = '/d /s /c ""' + $binary + '" ' + $Arguments + '"'
    }
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $info.StandardErrorEncoding = [System.Text.Encoding]::UTF8
    $info.EnvironmentVariables['DOTNET_CLI_UI_LANGUAGE'] = 'en-US'
    Write-Host "> $Tool $Arguments"
    $process = [System.Diagnostics.Process]::Start($info)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit($Seconds * 1000)) {
            $process.Kill()
            throw "$Tool timed out after $Seconds seconds"
        }
        if (-not [System.Threading.Tasks.Task]::WaitAll([System.Threading.Tasks.Task[]]@($stdout, $stderr), 15000)) {
            throw "$Tool output timed out"
        }
        Write-Host $stdout.Result
        if ($stderr.Result) { Write-Host $stderr.Result }
        if ($process.ExitCode -ne 0) { throw "$Tool failed with exit code $($process.ExitCode)" }
    }
    finally { $process.Dispose() }
}

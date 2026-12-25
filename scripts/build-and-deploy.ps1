<#
.SYNOPSIS
    Reproducible build, test, and safe deployment script for EdgeGrip.

.DESCRIPTION
    Builds EdgeGrip.sln, runs `dotnet test`, publishes EdgeGrip.App into an isolated staging directory,
    and optionally deploys to TargetDir (default: %LOCALAPPDATA%\Programs\EdgeGrip) with a timestamped
    backup. Refuses to disturb a live running EdgeGrip process unless -StopRunning is explicitly supplied.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [string]$TargetDir = (Join-Path $env:LOCALAPPDATA 'Programs\EdgeGrip'),

    [string]$StagingDir = '',

    [switch]$BuildOnly,

    [switch]$SkipTests,

    [switch]$SelfContained,

    [switch]$StopRunning
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$slnPath = Join-Path $repoRoot 'EdgeGrip.sln'
$appProj = Join-Path $repoRoot 'src\EdgeGrip.App\EdgeGrip.App.csproj'

if (-not (Test-Path -LiteralPath $slnPath)) {
    throw "EdgeGrip.sln not found at $slnPath"
}

$TargetDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($TargetDir)
$action = if ($BuildOnly) { "Build and verify EdgeGrip" }
          elseif ($StopRunning) { "Build, stop the target executable if running, and deploy EdgeGrip" }
          else { "Build and deploy EdgeGrip" }
if (-not $PSCmdlet.ShouldProcess($TargetDir, $action)) { return }

function Get-DeploymentPath([string]$Path) {
    $full = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
    $dir = [IO.DirectoryInfo]::new($full)
    if (-not $dir.Parent) { throw "A volume root cannot be a deployment or staging directory: $full" }
    for ($parent = $dir; $null -ne $parent; $parent = $parent.Parent) {
        if ($parent.Exists -and ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Refusing a reparse point in the deployment path: $($parent.FullName)"
        }
    }
    return $dir.FullName.TrimEnd('\')
}

function Assert-NoLinkedEntries([string]$Directory) {
    foreach ($entry in (Get-ChildItem -LiteralPath $Directory -Force)) {
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Refusing to copy a linked deployment entry: $($entry.FullName)"
        }
        if ($entry.PSIsContainer) { Assert-NoLinkedEntries $entry.FullName }
    }
}

$TargetDir = Get-DeploymentPath $TargetDir
if (-not [string]::IsNullOrWhiteSpace($StagingDir)) {
    $StagingDir = Get-DeploymentPath $StagingDir
    $compare = [StringComparison]::OrdinalIgnoreCase
    if (($TargetDir + '\').StartsWith($StagingDir + '\', $compare) -or
        ($StagingDir + '\').StartsWith($TargetDir + '\', $compare)) {
        throw "StagingDir and TargetDir must be separate directories."
    }
    if (-not $BuildOnly -and (Test-Path -LiteralPath $StagingDir) -and
        (Get-ChildItem -LiteralPath $StagingDir -Force | Select-Object -First 1)) {
        throw "Deployment requires an empty staging directory."
    }
}

if (-not $SkipTests) {
    Write-Host "[EdgeGrip] Running dotnet test ($Configuration)..."
    & dotnet test $slnPath -c $Configuration
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet test failed with exit code $LASTEXITCODE"
    }
}

$cleanupStage = $false
if ([string]::IsNullOrWhiteSpace($StagingDir)) {
    $StagingDir = Join-Path ([System.IO.Path]::GetTempPath()) ("edgegrip-stage-" + [Guid]::NewGuid().ToString('N'))
    $cleanupStage = $true
}

try {
    New-Item -ItemType Directory -Force -Path $StagingDir | Out-Null

    $publishArgs = @(
        'publish', $appProj,
        '-c', $Configuration,
        '-o', $StagingDir,
        '--nologo'
    )
    if ($SelfContained) {
        $publishArgs += @('-r', 'win-x64', '--self-contained', 'true')
    }

    Write-Host "[EdgeGrip] Publishing EdgeGrip.App to staging: $StagingDir"
    & dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE"
    }

    $stagedExe = Join-Path $StagingDir 'EdgeGrip.exe'
    if (-not (Test-Path -LiteralPath $stagedExe)) {
        throw "Expected publish output missing: $stagedExe"
    }

    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $stagedExe).Hash
    Write-Host "[EdgeGrip] Verified staged EdgeGrip.exe SHA-256: $hash"

    if ($BuildOnly) {
        Write-Host "[EdgeGrip] -BuildOnly specified; skipping deployment."
        return
    }

    $targetExe = Join-Path $TargetDir 'EdgeGrip.exe'
    $running = @(Get-Process -Name 'EdgeGrip' -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and [string]::Equals($_.Path, $targetExe, [StringComparison]::OrdinalIgnoreCase) })
    if ($running.Count -gt 0 -and -not $StopRunning) {
        throw "The target EdgeGrip executable is running. Use -StopRunning or -BuildOnly."
    }

    $parentDir = Split-Path -Parent $TargetDir
    [IO.Directory]::CreateDirectory($parentDir) | Out-Null
    $id = [Guid]::NewGuid().ToString('N')
    $candidate = "$TargetDir.staged-$id"
    $backup = $null
    try {
        Assert-NoLinkedEntries $StagingDir
        if ([IO.Directory]::Exists($TargetDir)) {
            Assert-NoLinkedEntries $TargetDir
            Copy-Item -LiteralPath $TargetDir -Destination $candidate -Recurse -Force
        } else {
            [IO.Directory]::CreateDirectory($candidate) | Out-Null
        }
        foreach ($entry in (Get-ChildItem -LiteralPath $StagingDir -Force)) {
            Copy-Item -LiteralPath $entry.FullName -Destination $candidate -Recurse -Force
        }
        $prefix = ([IO.Path]::GetFullPath($StagingDir)).TrimEnd('\') + '\'
        foreach ($file in (Get-ChildItem -LiteralPath $StagingDir -File -Recurse -Force)) {
            $relative = $file.FullName.Substring($prefix.Length)
            $expected = (Get-FileHash -Algorithm SHA256 -LiteralPath $file.FullName).Hash
            $actual = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $candidate $relative)).Hash
            if ($actual -ne $expected) { throw "Staged file SHA-256 mismatch: $relative" }
        }

        foreach ($process in $running) {
            if (-not $process.HasExited) {
                $process | Stop-Process -ErrorAction Stop
                if (-not $process.WaitForExit(5000)) { throw "Timed out waiting for the target executable." }
            }
        }
        if ([IO.Directory]::Exists($TargetDir)) {
            $backup = "$TargetDir.backup-$(Get-Date -Format 'yyyyMMdd-HHmmss')-$id"
            [IO.Directory]::Move($TargetDir, $backup)
        }
        try {
            [IO.Directory]::Move($candidate, $TargetDir)
        } catch {
            if ($backup -and -not [IO.Directory]::Exists($TargetDir)) {
                [IO.Directory]::Move($backup, $TargetDir)
            }
            throw
        }
        if ($backup) { Write-Host "[EdgeGrip] Previous installation: $backup" }
        Write-Host "[EdgeGrip] Deployed to $TargetDir (EdgeGrip.exe SHA-256: $hash)"
    }
    finally {
        if ([IO.Directory]::Exists($candidate)) {
            Remove-Item -LiteralPath $candidate -Recurse -Force
        }
    }
}
finally {
    if ($cleanupStage -and (Test-Path -LiteralPath $StagingDir)) {
        Remove-Item -LiteralPath $StagingDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

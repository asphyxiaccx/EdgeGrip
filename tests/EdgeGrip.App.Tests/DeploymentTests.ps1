$ErrorActionPreference = 'Stop'
Import-Module Microsoft.PowerShell.Utility
Set-StrictMode -Version Latest
$deploy = Join-Path $PSScriptRoot '..\..\scripts\build-and-deploy.ps1'
$root = Join-Path ([IO.Path]::GetTempPath()) ("edgegrip-test-" + [Guid]::NewGuid().ToString('N'))
$target = Join-Path $root 'install'
$stage = Join-Path $root 'stage'
$fixture = @{ calls = 0; processPath = (Join-Path $root 'other\EdgeGrip.exe'); badHash = $false }

# Only stub artifacts and process descriptions belong to this fixture.
function dotnet {
    $fixture.calls++
    if ($args[0] -ne 'publish') { throw "Unexpected dotnet invocation." }
    $dir = $args[[Array]::IndexOf($args, '-o') + 1]
    [IO.File]::WriteAllText((Join-Path $dir 'EdgeGrip.exe'), 'new')
    [IO.Directory]::CreateDirectory((Join-Path $dir 'lib')) | Out-Null
    [IO.File]::WriteAllText((Join-Path $dir 'lib\fixture.dll'), 'fixture assembly')
    $global:LASTEXITCODE = 0
}
function Get-Process { [PSCustomObject]@{ Path = $fixture.processPath; HasExited = $false } }
function Stop-Process { throw "Attempted to stop a fixture process." }
function Get-FileHash([string]$Algorithm, [string]$LiteralPath) {
    if ($fixture.badHash -and $LiteralPath.Contains('.staged-') -and $LiteralPath.EndsWith('.dll')) { return @{ Hash = 'MISMATCH' } }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return @{ Hash = [BitConverter]::ToString($sha.ComputeHash([IO.File]::ReadAllBytes($LiteralPath))) } }
    finally { $sha.Dispose() }
}
function Expect-Failure([scriptblock]$Action, [string]$Pattern) {
    try { & $Action } catch {
        if ($_.Exception.Message -like $Pattern) { return }
        throw
    }
    throw "Expected failure matching $Pattern"
}

try {
    [IO.Directory]::CreateDirectory($target) | Out-Null
    $exe = Join-Path $target 'EdgeGrip.exe'
    [IO.File]::WriteAllText($exe, 'old')
    [IO.File]::WriteAllText((Join-Path $target 'keep.txt'), 'keep')
    & $deploy -TargetDir $target -StagingDir $stage -WhatIf
    if ($fixture.calls -or (Test-Path -LiteralPath $stage)) { throw 'WhatIf wrote to staging.' }
    Expect-Failure { & $deploy -TargetDir $target -StagingDir (Join-Path $target 'stage') } '*separate*'
    if ($fixture.calls) { throw 'Overlapping paths reached publish.' }

    $fixture.processPath = $exe
    Expect-Failure { & $deploy -TargetDir $target -SkipTests } '*target EdgeGrip executable is running*'
    $fixture.processPath = Join-Path $root 'other\EdgeGrip.exe'
    $fixture.badHash = $true
    Expect-Failure { & $deploy -TargetDir $target -SkipTests } '*SHA-256 mismatch*'
    if ([IO.File]::ReadAllText($exe) -ne 'old') { throw 'Verification failure changed the target.' }

    $fixture.badHash = $false
    & $deploy -TargetDir $target -SkipTests -StopRunning
    & $deploy -TargetDir $target -SkipTests
    $backups = @(Get-ChildItem -LiteralPath $root -Directory -Filter 'install.backup-*')
    $contents = @($backups | ForEach-Object { [IO.File]::ReadAllText((Join-Path $_.FullName 'EdgeGrip.exe')) })
    if ($backups.Count -ne 2 -or 'old' -notin $contents -or 'new' -notin $contents) { throw 'Backup collision.' }
    if ([IO.File]::ReadAllText($exe) -ne 'new' -or
        [IO.File]::ReadAllText((Join-Path $target 'keep.txt')) -ne 'keep') { throw 'Invalid deployment.' }
}
finally {
    if ([IO.Directory]::Exists($root)) { [IO.Directory]::Delete($root, $true) }
}

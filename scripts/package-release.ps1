[CmdletBinding()]
param(
    [ValidatePattern('^10\.0\.\d+$')]
    [string]$RuntimePatch = '10.0.15',
    [switch]$IncludeFrameworkDependent = $true,
    [switch]$LiteOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$appProj = Join-Path $repoRoot 'src\EdgeGrip.App\EdgeGrip.App.csproj'
$releaseDir = Join-Path $repoRoot 'release'
$docsDir = Join-Path $PSScriptRoot 'release-docs'
$version = ([xml](Get-Content -LiteralPath $appProj -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$docNames = @('README-EN.txt', 'README-ZH.txt', 'CHANGELOG-EN.txt', 'LICENSE-EULA.txt')
$lock = [Threading.Mutex]::new($false, 'Local\EdgeGrip_PackageRelease')
$hasLock = $false
$stage = $null

function Test-BundledExecutable([string]$Exe, [string]$ExpectedVersion, [string]$ExtractDir, [bool]$Bundled) {
    $start = [Diagnostics.ProcessStartInfo]::new($Exe, '--version')
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.CreateNoWindow = $true
    $start.WorkingDirectory = Split-Path -Parent $Exe
    if ($Bundled) {
        $start.EnvironmentVariables['PATH'] = "$env:SystemRoot\System32"
        $start.EnvironmentVariables['DOTNET_ROOT'] = Join-Path $ExtractDir 'no-global-runtime'
        $start.EnvironmentVariables['DOTNET_ROOT_X64'] = $start.EnvironmentVariables['DOTNET_ROOT']
        $start.EnvironmentVariables['DOTNET_MULTILEVEL_LOOKUP'] = '0'
        $start.EnvironmentVariables['DOTNET_BUNDLE_EXTRACT_BASE_DIR'] = $ExtractDir
    }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $output = $process.StandardOutput.ReadToEndAsync()
        $errors = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(60000)) {
            $process.Kill()
            $process.WaitForExit()
            throw "Timed out starting bundled executable: $Exe"
        }
        $actual = $output.GetAwaiter().GetResult().Trim()
        if ($process.ExitCode -ne 0 -or $actual -notmatch $ExpectedVersion) {
            throw "Unexpected executable version or exit code: $actual ($($process.ExitCode)). $($errors.GetAwaiter().GetResult())"
        }
        Write-Host "[EdgeGrip] Verified bundled startup: $actual"
    }
    finally {
        $process.Dispose()
    }
}

function Publish-Artifacts([string[]]$Names, [string]$Stage, [string]$Destination) {
    $committed = [Collections.Generic.List[string]]::new()
    try {
        foreach ($name in $Names) {
            $source = Join-Path $Stage $name
            $target = Join-Path $Destination $name
            if ([IO.File]::Exists($target)) {
                [IO.File]::Replace($source, $target, "$source.previous")
            }
            else {
                [IO.File]::Move($source, $target)
            }
            $committed.Add($name)
        }
    }
    catch {
        foreach ($name in $committed) {
            $target = Join-Path $Destination $name
            $previous = Join-Path $Stage "$name.previous"
            if ([IO.File]::Exists($previous)) {
                [IO.File]::Replace($previous, $target, "$previous.rollback")
            }
            else {
                [IO.File]::Delete($target)
            }
        }
        throw
    }
}

try {
    try {
        $hasLock = $lock.WaitOne(0)
    }
    catch [Threading.AbandonedMutexException] {
        $hasLock = $true
    }
    if (-not $hasLock) {
        throw 'Another EdgeGrip release build is already running.'
    }

    Push-Location -LiteralPath $repoRoot
    try {
        & dotnet test EdgeGrip.sln -c Release
        if ($LASTEXITCODE -ne 0) {
            throw "Release tests failed with exit code $LASTEXITCODE."
        }
    }
    finally {
        Pop-Location
    }

    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $properties = & dotnet msbuild $appProj -nologo -getProperty:NuGetPackageRoot,MSBuildSDKsPath
    if ($LASTEXITCODE -ne 0) {
        throw 'Could not resolve .NET license locations.'
    }
    $sdk = ($properties -join [Environment]::NewLine | ConvertFrom-Json).Properties
    $runtimePack = Join-Path $sdk.NuGetPackageRoot "microsoft.netcore.app.runtime.win-x64\$RuntimePatch"
    $desktopSdk = Join-Path $sdk.MSBuildSDKsPath 'Microsoft.NET.Sdk.WindowsDesktop'

    [IO.Directory]::CreateDirectory($releaseDir) | Out-Null
    $stage = Join-Path $releaseDir ('.package-' + [Guid]::NewGuid().ToString('N'))
    [IO.Directory]::CreateDirectory($stage) | Out-Null
    $archives = [Collections.Generic.List[string]]::new()
    $checksums = [Collections.Generic.List[string]]::new()

    $variants = @('Lite')
    if (-not $LiteOnly) { $variants += 'Pro' }
    if ($IncludeFrameworkDependent) { $variants += 'Lite-fd' }
    foreach ($variant in $variants) {
        $bundled = $variant -ne 'Lite-fd'
        $edition = if ($bundled) { $variant } else { 'Lite' }
        $format = if ($bundled) { 'portable' } else { 'fd' }
        $publishDir = Join-Path $stage $variant
        $buildDir = Join-Path $stage "build-$variant"
        $publishArgs = @(
            'publish', $appProj, '-c', 'Release', '-r', 'win-x64', '--self-contained', $bundled.ToString().ToLowerInvariant(),
            '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
            '-p:DebugType=None', '-p:DebugSymbols=false', '-p:PublishTrimmed=false',
            "-p:EdgeGripEdition=$edition",
            '--artifacts-path', $buildDir, '-o', $publishDir
        )
        if ($bundled) { $publishArgs += "-p:RuntimeFrameworkVersion=$RuntimePatch" }
        & dotnet @publishArgs
        if ($LASTEXITCODE -ne 0) {
            throw "Publishing $edition failed with exit code $LASTEXITCODE."
        }

        $exe = Join-Path $publishDir 'EdgeGrip.exe'
        $published = @(Get-ChildItem -LiteralPath $publishDir -Force)
        if ($published.Count -ne 1 -or -not [IO.File]::Exists($exe)) {
            throw "Expected exactly one published executable for $edition."
        }
        $prefix = [regex]::Escape("EdgeGrip $edition $version (.NET ")
        $runtimePattern = if ($bundled) { [regex]::Escape($RuntimePatch) } else { '10\.0\.\d+' }
        Test-BundledExecutable $exe ('^' + $prefix + $runtimePattern + '\)$') (Join-Path $stage "runtime-$variant") $bundled

        foreach ($name in $docNames) {
            Copy-Item -LiteralPath (Join-Path $docsDir $name) -Destination $publishDir
        }
        Copy-Item -LiteralPath (Join-Path $runtimePack 'LICENSE.TXT') -Destination (Join-Path $publishDir 'DOTNET-LICENSE.txt')
        Copy-Item -LiteralPath (Join-Path $runtimePack 'THIRD-PARTY-NOTICES.TXT') -Destination (Join-Path $publishDir 'DOTNET-THIRD-PARTY-NOTICES.txt')
        Copy-Item -LiteralPath (Join-Path $desktopSdk 'LICENSE.TXT') -Destination (Join-Path $publishDir 'WINDOWS-DESKTOP-LICENSE.txt')
        Copy-Item -LiteralPath (Join-Path $desktopSdk 'THIRD-PARTY-NOTICES.TXT') -Destination (Join-Path $publishDir 'WINDOWS-DESKTOP-THIRD-PARTY-NOTICES.txt')

        $zipName = "EdgeGrip-$edition-v$version-win-x64-$format.zip"
        $zipPath = Join-Path $stage $zipName
        [IO.Compression.ZipFile]::CreateFromDirectory($publishDir, $zipPath, [IO.Compression.CompressionLevel]::Optimal, $false)

        $exeHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $exe).Hash
        $archive = [IO.Compression.ZipFile]::OpenRead($zipPath)
        try {
            $entry = $archive.GetEntry('EdgeGrip.exe')
            $stream = $entry.Open()
            try {
                $bundledHash = (Get-FileHash -Algorithm SHA256 -InputStream $stream).Hash
                if ($bundledHash -ne $exeHash) {
                    throw "Executable SHA-256 changed in $zipName."
                }
            }
            finally {
                $stream.Dispose()
            }
        }
        finally {
            $archive.Dispose()
        }

        $zipHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zipPath).Hash
        $checksums.Add("$zipHash  $zipName")
        $checksums.Add("$exeHash  $zipName/EdgeGrip.exe")
        $archives.Add($zipName)
    }

    $checksumName = 'CHECKSUMS-SHA256.txt'
    Set-Content -LiteralPath (Join-Path $stage $checksumName) -Value $checksums -Encoding ASCII
    Publish-Artifacts ($archives.ToArray() + $checksumName) $stage $releaseDir

    foreach ($name in $archives) {
        $file = Get-Item -LiteralPath (Join-Path $releaseDir $name)
        $size = [string]::Format([CultureInfo]::InvariantCulture, '{0:F2}', $file.Length / 1000000.0)
        Write-Host "[EdgeGrip] $($file.FullName) ($size MB, $($file.Length) bytes)"
    }
    Write-Host "[EdgeGrip] SHA-256 ($releaseDir\$checksumName)"
    foreach ($line in $checksums) {
        Write-Host $line
    }
}
finally {
    try {
        if ($stage -and [IO.Directory]::Exists($stage)) {
            [IO.Directory]::Delete($stage, $true)
        }
    }
    finally {
        if ($hasLock) {
            $lock.ReleaseMutex()
        }
        $lock.Dispose()
    }
}

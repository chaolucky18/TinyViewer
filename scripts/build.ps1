$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/TinyViewer/TinyViewer.csproj'
$localDotnet = Join-Path $root '.tools/dotnet/dotnet.exe'
$dotnet = if (Test-Path -LiteralPath $localDotnet) { $localDotnet } else { 'dotnet' }
$packagePath = Join-Path $root 'artifacts/TinyViewer'
$packageFiles = @('TinyViewer.exe', 'TinyViewer.exe.config', 'TinyViewer.Plugins.dll')
$buildEnvironment = @{
    DOTNET_CLI_HOME = Join-Path $root '.tools/cli'
    NUGET_PACKAGES = Join-Path $root '.tools/nuget'
    NUGET_HTTP_CACHE_PATH = Join-Path $root '.tools/nuget-http'
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    DOTNET_NOLOGO = '1'
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
}
$previousEnvironment = @{}

Push-Location -LiteralPath $root
try {
    foreach ($entry in $buildEnvironment.GetEnumerator()) {
        $previousEnvironment[$entry.Key] = [Environment]::GetEnvironmentVariable($entry.Key, 'Process')
        [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value, 'Process')
    }

    & $dotnet restore $project --configfile (Join-Path $root 'NuGet.Config')
    if ($LASTEXITCODE -ne 0) {
        throw "Restore failed with exit code $LASTEXITCODE."
    }
    & $dotnet build $project --configuration Release --no-restore
    if ($LASTEXITCODE -ne 0) {
        throw "Build failed with exit code $LASTEXITCODE."
    }

    $buildOutput = Join-Path (Split-Path -Parent $project) 'bin/Release/net48'
    $unpackaged = Get-ChildItem -LiteralPath $buildOutput -Force |
        Where-Object { $_.PSIsContainer -or ($_.Extension -ne '.pdb' -and $_.Name -ne 'settings.json' -and $_.Name -notin $packageFiles) }
    if ($unpackaged) {
        throw "Review the portable package file list before shipping these build outputs: $($unpackaged.Name -join ', ')."
    }

    New-Item -ItemType Directory -Path $packagePath -Force | Out-Null
    $unexpected = Get-ChildItem -LiteralPath $packagePath -Force |
        Where-Object { $_.PSIsContainer -or ($_.Name -notin $packageFiles -and $_.Name -ne 'settings.json') }
    if ($unexpected) {
        throw "Unexpected files in $packagePath."
    }

    foreach ($file in $packageFiles) {
        Copy-Item -LiteralPath (Join-Path $buildOutput $file) -Destination $packagePath -Force
    }

    $bytes = (Get-ChildItem -LiteralPath $packagePath -File -Force |
        Measure-Object -Property Length -Sum).Sum
    if ($bytes -gt 10000000) {
        throw "Portable build exceeds 10 MB ($bytes bytes)."
    }
    Write-Output "Portable build: $packagePath ($bytes bytes)"
} finally {
    foreach ($entry in $previousEnvironment.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value, 'Process')
    }
    Pop-Location
}

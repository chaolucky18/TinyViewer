param([switch]$IncludeExtra)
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

    $plugins = @('Histogram','CanvasTools','WicExtraDecoders','Palette')
    if ($IncludeExtra) { $plugins += @('ExtraDecoders','QrScanner') }
    $projects = @($project)
    foreach ($name in $plugins) {
        $projects += Join-Path $root "src/Plugins/TinyViewer.Plugin.$name/TinyViewer.Plugin.$name.csproj"
    }
    foreach ($target in $projects) {
        & $dotnet build $target -c Release -warnaserror -p:NuGetAudit=false --configfile (Join-Path $root 'NuGet.Config')
        if ($LASTEXITCODE) { throw "Build failed: $target" }
    }
    $buildOutput = Join-Path (Split-Path -Parent $project) 'bin/Release/net48'
    $files = @{}
    foreach ($file in $packageFiles) { $files[$file] = Join-Path $buildOutput $file }
    foreach ($name in 'Histogram','CanvasTools','WicExtraDecoders','SystemCommands','Palette') {
        $dir = Join-Path $root "src/Plugins/TinyViewer.Plugin.$name"
        $manifest = Join-Path $dir 'plugin.json'
        $info = Get-Content $manifest -Encoding UTF8 -Raw | ConvertFrom-Json
        if ($info.id -notmatch '^tinyviewer\.[a-z-]+$') { throw "Invalid id $name" }
        $folder = "plugins\$($info.id)"
        $files["$folder\plugin.json"] = $manifest
        if ($name -ne 'SystemCommands') {
            $dll = "TinyViewer.Plugin.$name.dll"
            if ($info.entryAssembly -ne $dll) { throw "Invalid entry $name" }
            $files["$folder\$dll"] = Join-Path $dir "bin/Release/net48/$dll"
        }
    }
    if (Test-Path $packagePath) {
        foreach ($item in Get-ChildItem $packagePath -File -Force -Recurse) {
            if ($item.FullName -eq (Join-Path $packagePath "settings.json")) { continue }
            if (!$files.ContainsKey($item.FullName.Substring($packagePath.Length+1))) {
                throw "Move unexpected file before building: $($item.FullName)"
            }
        }
    }
    foreach ($entry in $files.GetEnumerator()) {
        $dest = Join-Path $packagePath $entry.Key
        New-Item -ItemType Directory -Path (Split-Path $dest) -Force | Out-Null
        Copy-Item -LiteralPath $entry.Value -Destination $dest -Force
    }
    $bytes = (Get-ChildItem -LiteralPath $packagePath -File -Force -Recurse |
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

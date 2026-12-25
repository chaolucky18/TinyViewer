$ErrorActionPreference = 'Stop'
& "$PSScriptRoot/build.ps1" -IncludeExtra
$root = Split-Path $PSScriptRoot
$out = Join-Path $root 'artifacts/release'
New-Item -Type Directory -Path $out -Force | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Write-ReleaseArchive($name, $files, $limit) {
    $path = Join-Path $out $name
    $temp = "$path.$([guid]::NewGuid()).tmp"
    try {
        $zip = [IO.Compression.ZipFile]::Open($temp, 'Create')
        try {
            foreach ($key in ($files.Keys | Sort-Object)) {
                $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$files[$key],$key)
            }
        } finally { $zip.Dispose() }
        $zip = [IO.Compression.ZipFile]::OpenRead($temp)
        try {
            $size = ($zip.Entries | Measure-Object Length -Sum).Sum
            if ($size -gt $limit -or $zip.Entries.Count -ne $files.Count) { throw "Invalid $name ($size)" }
            foreach ($item in $zip.Entries) {
                if (!$item.Length -or !$files.ContainsKey($item.FullName)) { throw "Invalid entry $item" }
            }
        } finally { $zip.Dispose() }
        Move-Item -LiteralPath $temp -Destination $path -Force
        Write-Host "$name expanded: $size bytes"
        "$((Get-FileHash $path -Algorithm SHA256).Hash.ToLowerInvariant())  $name"
    } finally {
        if (Test-Path $temp) { Remove-Item -LiteralPath $temp }
    }
}

$core = @{}
$base = Join-Path $root 'artifacts/TinyViewer'
foreach ($file in Get-ChildItem $base -File -Recurse -Force) {
    if ($file.Name -eq 'settings.json' -or $file.Extension -eq '.pdb') { continue }
    $core[$file.FullName.Substring($base.Length+1).Replace('\','/')] = $file.FullName
}
$license = Join-Path $root 'LICENSE'
if (Test-Path $license -PathType Leaf) { $core['LICENSE'] = $license }
$extra = @{}
$dir = Join-Path $root 'src/Plugins/TinyViewer.Plugin.ExtraDecoders/bin/Release/net48'
foreach ($file in 'plugin.json','TinyViewer.Plugin.ExtraDecoders.dll','THIRD-PARTY-NOTICES.txt',
                  '安装说明.txt','Magick.NET.Core.dll','Magick.NET-Q8-x64.dll','native/Magick.Native-Q8-x64.dll') {
    $extra["plugins/tinyviewer.extra-decoders/$file"] = Join-Path $dir $file
}
$extra['安装说明.txt'] = Join-Path $dir '安装说明.txt'
$qr = @{}
$qrDir = Join-Path $root 'src/Plugins/TinyViewer.Plugin.QrScanner/bin/Release/net48'
foreach ($file in 'plugin.json','TinyViewer.Plugin.QrScanner.dll','zxing.dll','THIRD-PARTY-NOTICES.txt','安装说明.txt') {
    $qr["plugins/tinyviewer.qr-scanner/$file"] = Join-Path $qrDir $file
}
$qr['安装说明.txt'] = Join-Path $qrDir '安装说明.txt'
$lines = @(
    Write-ReleaseArchive 'TinyViewer-v2.0.0-win-x64.zip' $core 10000000
    Write-ReleaseArchive 'TinyViewer-ExtraDecoders-v2.0.0-win-x64.zip' $extra ([long]::MaxValue)
    Write-ReleaseArchive 'TinyViewer-QrScanner-v2.0.0-win-x64.zip' $qr ([long]::MaxValue)
)
[IO.File]::WriteAllLines((Join-Path $out 'SHA256SUMS.txt'),[string[]]$lines,[Text.UTF8Encoding]::new($false))

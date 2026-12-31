param(
    [string]$Version = '1.0.35',
    [string]$PluginAssembly = '',
    [string]$CoreAssembly = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$manifest = Join-Path $root 'dist\CadTranslate\PackageContents.xml'
$pluginAssemblyPath = if ([string]::IsNullOrWhiteSpace($PluginAssembly)) {
    Join-Path $root 'CadTranslate.Acad\bin\Release\CadTranslate.dll'
} else {
    [IO.Path]::GetFullPath($PluginAssembly)
}
$coreAssemblyPath = if ([string]::IsNullOrWhiteSpace($CoreAssembly)) {
    Join-Path $root 'CadTranslate.Core\bin\Release\CadTranslate.Core.dll'
} else {
    [IO.Path]::GetFullPath($CoreAssembly)
}
[xml]$xml = [IO.File]::ReadAllText($manifest)
if ($xml.ApplicationPackage.AppVersion -ne $Version) { throw 'Manifest and package versions differ' }
# Explicit allowlist: never package user settings, service/model data, caches, or CAD files.
$payload = @(
    @{ Source = $pluginAssemblyPath; Name = 'CadTranslate.dll' },
    @{ Source = $coreAssemblyPath; Name = 'CadTranslate.Core.dll' },
    @{ Source = 'dist\CadTranslate\CadTranslate.lsp'; Name = 'CadTranslate.lsp' },
    @{ Source = 'dist\CadTranslate\PackageContents.xml'; Name = 'PackageContents.xml' }
)
foreach ($file in $payload) {
    if (-not (Test-Path -LiteralPath $file.Source -PathType Leaf)) {
        throw ('Missing package input: ' + $file.Source)
    }
}
$archivePath = Join-Path $root ('dist\CadTranslate-v' + $Version + '.zip')
if (Test-Path -LiteralPath $archivePath) { throw 'Package already exists; inspect it before replacing it' }
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::Open($archivePath, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in $payload) {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $archive, $file.Source, ('CadTranslate/' + $file.Name),
            [IO.Compression.CompressionLevel]::Optimal
        ) | Out-Null
    }
} finally { $archive.Dispose() }
$archive = [IO.Compression.ZipFile]::OpenRead($archivePath)
try {
    $expected = @($payload | ForEach-Object { 'CadTranslate/' + $_.Name } | Sort-Object)
    $actual = @($archive.Entries | ForEach-Object { $_.FullName } | Sort-Object)
    if (@(Compare-Object $expected $actual).Count -ne 0) { throw 'Unexpected installation package contents' }
    foreach ($entry in $archive.Entries) { Write-Output ($entry.FullName + ' (' + $entry.Length + ' bytes)') }
} finally { $archive.Dispose() }
Write-Output ('Package SHA256: ' + (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash)
Write-Output ('Package: ' + $archivePath)

param(
    [Parameter(Mandatory = $true)][string]$MSBuild,
    [string]$Configuration = 'Release',
    [string]$AcadDir = 'C:\Program Files\Autodesk\AutoCAD 2023',
    [string]$OutputDirectory = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$csc = Join-Path (Split-Path $MSBuild -Parent) 'Roslyn\csc.exe'
$out = if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { Join-Path $PSScriptRoot 'bin' } else { [IO.Path]::GetFullPath($OutputDirectory) }
New-Item -ItemType Directory -Force -Path $out | Out-Null
& $MSBuild (Join-Path $root 'CadTranslate.Acad\CadTranslate.Acad.csproj') /nologo /verbosity:minimal "/p:Configuration=$Configuration" "/p:AcadDir=$AcadDir"
if ($LASTEXITCODE -ne 0) { throw 'Plugin build failed' }
$core = Join-Path $root "CadTranslate.Core\bin\$Configuration\CadTranslate.Core.dll"
Copy-Item $core $out -Force
$acad = Join-Path $root "CadTranslate.Acad\bin\$Configuration\CadTranslate.dll"
$acadDir = $AcadDir
if (-not (Test-Path (Join-Path $acadDir 'acmgd.dll'))) { throw "AutoCAD managed assemblies not found in $acadDir" }
function Compile-And-Run([string]$Name, [string[]]$Sources, [string[]]$References = @()) {
    $exe = Join-Path $out "$Name.exe"
    & $csc /nologo /target:exe "/out:$exe" "/reference:$core" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.Runtime.Serialization.dll /reference:System.Net.Http.dll $References $Sources
    if ($LASTEXITCODE -ne 0) { throw "$Name compilation failed" }
    Push-Location $out
    try {
        & $exe
        if ($LASTEXITCODE -ne 0) { throw "$Name failed with exit code $LASTEXITCODE" }
    }
    finally { Pop-Location }
}
Compile-And-Run 'CoreTests' @((Join-Path $PSScriptRoot 'CoreTests\Program.cs'))
Copy-Item $acad $out -Force
foreach ($assembly in @('AcMgd.dll', 'AcCoreMgd.dll', 'AcDbMgd.dll', 'AdWindows.dll')) { Copy-Item (Join-Path $acadDir $assembly) $out -Force }
$uiReferences = @("/reference:$acad", "/reference:$acadDir\AcMgd.dll", "/reference:$acadDir\AcCoreMgd.dll", "/reference:$acadDir\AcDbMgd.dll", "/reference:$acadDir\AdWindows.dll")
Compile-And-Run 'UiTests' @((Join-Path $PSScriptRoot 'UiTest.cs')) $uiReferences
Compile-And-Run 'MultiTests' @((Join-Path $PSScriptRoot 'MultiTest\Program.cs')) $uiReferences
& (Join-Path $PSScriptRoot 'run-cad-tests.ps1') -MSBuild $MSBuild -AcadDir $AcadDir -OutputDirectory $out -CoreAssembly $core -PluginAssembly $acad

param(
    [Parameter(Mandatory = $true)][string]$MSBuild,
    [string]$AcadDir = 'C:\Program Files\Autodesk\AutoCAD 2023',
    [string]$OutputDirectory = '',
    [string]$CoreAssembly = '',
    [string]$PluginAssembly = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { Join-Path $PSScriptRoot 'bin' } else { [IO.Path]::GetFullPath($OutputDirectory) }
$csc = Join-Path (Split-Path $MSBuild -Parent) 'Roslyn\csc.exe'
$core = if ([string]::IsNullOrWhiteSpace($CoreAssembly)) { Join-Path $root 'CadTranslate.Core\bin\Release\CadTranslate.Core.dll' } else { [IO.Path]::GetFullPath($CoreAssembly) }
$plugin = if ([string]::IsNullOrWhiteSpace($PluginAssembly)) { Join-Path $root 'CadTranslate.Acad\bin\Release\CadTranslate.dll' } else { [IO.Path]::GetFullPath($PluginAssembly) }
$console = Join-Path $AcadDir 'accoreconsole.exe'
# Each run uses its own folder; the production plugin never includes test commands.
$run = Join-Path $out ('cad-layout-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
New-Item -ItemType Directory -Force $run | Out-Null
try {
$stdout = $null
$stderr = $null
Copy-Item $core,$plugin $run
$testDll = Join-Path $run 'CadLayoutTests.dll'
& $csc /nologo /target:library "/out:$testDll" "/reference:$core" "/reference:$plugin" "/reference:$AcadDir\AcMgd.dll" "/reference:$AcadDir\AcCoreMgd.dll" "/reference:$AcadDir\AcDbMgd.dll" (Join-Path $PSScriptRoot 'CadLayoutTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'CAD layout test compilation failed' }
$runDll = $testDll.Replace('\','/')
$runPlugin = (Join-Path $run 'CadTranslate.dll').Replace('\','/')
$fixture = Join-Path $run 'fixture.dwg'
Copy-Item -LiteralPath (Join-Path $AcadDir 'Support\chroma.dwg') -Destination $fixture
$script = Join-Path $run 'run.scr'
[IO.File]::WriteAllLines($script, @('_.NETLOAD', ('"' + $runPlugin + '"'), '_.NETLOAD', ('"' + $runDll + '"'), 'CADTRANSLATE_PREPARE_TRANS', '_TRANS', 'CADTRANSLATE_PREPARE_MULTI_API', '_TRANS', 'CADTRANSLATE_PREPARE_FULL_DRAWING', '_TRANSFULL', 'Yes', 'CADTRANSLATE_LAYOUT_TESTS', '_.QUIT', '_Y'), [Text.Encoding]::ASCII)
$profile = Join-Path $run 'profile'
$stdout = Join-Path $run 'stdout.log'
$stderr = Join-Path $run 'stderr.log'
$arguments = '/i "' + $fixture + '" /s "' + $script + '" /l en-US /isolate CadTranslateLayoutTests "' + $profile + '"'
$process = Start-Process -FilePath $console -ArgumentList $arguments -WorkingDirectory $run -WindowStyle Hidden -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
if (-not $process.WaitForExit(90000)) {
    Stop-Process -Id $process.Id -ErrorAction SilentlyContinue
    throw "AutoCAD console timed out; stdout: $stdout; stderr: $stderr"
}
$result = Join-Path $run 'cad-layout-results.txt'
if (-not (Test-Path $result)) { throw "AutoCAD did not produce CAD layout results; stdout: $stdout; stderr: $stderr" }
$lines = [IO.File]::ReadAllLines($result)
$lines | ForEach-Object { Write-Output $_ }
if ($lines -notcontains 'CAD layout failures=0' -or
    $lines -notcontains 'PASS trans-command-translates-preselected-text' -or
    $lines -notcontains 'PASS trans-command-translates-multiple-preselected-texts' -or
    $lines -notcontains 'PASS single-service-translates-first-preselected-text-via-mock-api' -or
    $lines -notcontains 'PASS single-service-translates-second-preselected-text-via-mock-api' -or
    $lines -notcontains 'PASS full-drawing-keeps-first-original' -or
    $lines -notcontains 'PASS full-drawing-keeps-second-original' -or
    $lines -notcontains 'PASS full-drawing-adds-first-translation-in-original-color' -or
    $lines -notcontains 'PASS full-drawing-adds-second-translation-in-original-color' -or
    $lines -notcontains 'PASS full-drawing-includes-paper-space-with-original-color' -or
    $lines -notcontains 'PASS trans-command-keeps-unselected-text') { throw 'CAD layout or multi-selection command tests failed' }
Copy-Item $result (Join-Path $out 'cad-layout-results.txt') -Force
} catch {
    if (-not [string]::IsNullOrWhiteSpace($stdout) -and (Test-Path -LiteralPath $stdout)) { Copy-Item -LiteralPath $stdout -Destination (Join-Path $out 'cad-layout-failure.stdout.log') -Force }
    if (-not [string]::IsNullOrWhiteSpace($stderr) -and (Test-Path -LiteralPath $stderr)) { Copy-Item -LiteralPath $stderr -Destination (Join-Path $out 'cad-layout-failure.stderr.log') -Force }
    throw
} finally {
    Remove-Item -LiteralPath $run -Recurse -Force -ErrorAction SilentlyContinue
}

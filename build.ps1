param([switch]$Test)
$ErrorActionPreference = 'Stop'
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $fx 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw 'The x64 .NET Framework compiler is required.' }
$outDir = Join-Path $PSScriptRoot 'bin'
[void][IO.Directory]::CreateDirectory($outDir)
Push-Location (Join-Path $PSScriptRoot 'src')
try {
    $options = @(
        '/nologo', '/utf8output', '/codepage:65001', '/optimize+', '/platform:x64',
        '/win32icon:LightPick.ico', '/resource:Main.xaml,Main.xaml',
        "/r:$fx\WPF\PresentationCore.dll", "/r:$fx\WPF\PresentationFramework.dll",
        "/r:$fx\WPF\WindowsBase.dll", "/r:$fx\System.Xaml.dll",
        '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll'
    )
    $sources = @('App.cs','Albums.cs','Board.cs','Viewer.cs','Library.cs','Phone.cs','Movie.cs','Clips.cs','Gpu.cs','AssemblyInfo.cs')
    if ($Test) {
        $options += @('/target:exe', '/main:Checks', "/out:$outDir\Checks.exe")
        $sources += '..\tests\Checks.cs'
    } else {
        $options += @('/target:winexe', "/out:$outDir\LightPick.exe")
    }
    & $compiler @options @sources
    if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }
    if ($Test) {
        & (Join-Path $outDir 'Checks.exe')
        if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
    }
} finally {
    Pop-Location
}

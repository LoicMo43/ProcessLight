# Compile ProcessLight avec le compilateur C# livré avec Windows : rien à installer.
#   .\build.ps1               compile puis met à jour dist\ProcessLight.exe
#   .\build.ps1 -Test         lance les tests avant de mettre à jour dist
#   .\build.ps1 -SansLivrer   compile seulement dans obj
param([switch]$Test, [switch]$SansLivrer)
$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$fw = "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319"
$dist = Join-Path $root 'dist'
$obj = Join-Path $root 'obj'
New-Item -ItemType Directory -Force $dist, $obj | Out-Null

# Icône : trois barres de cœurs, dont une éteinte.
$ico = Join-Path $obj 'processlight.ico'
if (-not (Test-Path $ico)) {
    Add-Type -AssemblyName System.Drawing
    $frames = foreach ($s in 16, 20, 24, 32, 48, 256) {
        $bmp = New-Object Drawing.Bitmap $s, $s
        $g = [Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = 'AntiAlias'
        $r = [single]($s * 0.22); $d = $r * 2; $e = [single]($s - $d)
        $path = New-Object Drawing.Drawing2D.GraphicsPath
        $path.AddArc(0, 0, $d, $d, 180, 90); $path.AddArc($e, 0, $d, $d, 270, 90)
        $path.AddArc($e, $e, $d, $d, 0, 90); $path.AddArc(0, $e, $d, $d, 90, 90); $path.CloseFigure()
        $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(28, 31, 37))), $path)
        $on = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(242, 181, 68))
        $off = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(96, 102, 116))
        $w = [single]($s * 0.16); $top = [single]($s * 0.24); $h = [single]($s * 0.52)
        $g.FillRectangle($off, [single]($s * 0.18), $top, $w, $h)
        $g.FillRectangle($on, [single]($s * 0.42), $top, $w, $h)
        $g.FillRectangle($on, [single]($s * 0.66), $top, $w, $h)
        $g.Dispose()
        $ms = New-Object IO.MemoryStream
        $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
        [pscustomobject]@{ Size = $s; Data = $ms.ToArray() }
    }
    $out = New-Object IO.MemoryStream
    $bw = New-Object IO.BinaryWriter $out
    $bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$frames.Count)
    $offset = 6 + 16 * $frames.Count
    foreach ($f in $frames) {
        $dim = [byte]($f.Size % 256)
        $bw.Write($dim); $bw.Write($dim); $bw.Write([byte]0); $bw.Write([byte]0)
        $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$f.Data.Length); $bw.Write([uint32]$offset)
        $offset += $f.Data.Length
    }
    foreach ($f in $frames) { $bw.Write([byte[]]$f.Data) }
    [IO.File]::WriteAllBytes($ico, $out.ToArray())
}

$refs = 'System.dll', 'System.Core.dll', 'System.Xml.dll', 'Microsoft.CSharp.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Web.Extensions.dll', 'System.Xaml.dll',
        'WPF\WindowsBase.dll', 'WPF\PresentationCore.dll', 'WPF\PresentationFramework.dll', 'WPF\UIAutomationTypes.dll' | ForEach-Object { "/r:$fw\$_" }
# Le verrou des cœurs est un programme à part, rangé dans ProcessLight.exe. Il porte le même numéro de version, écrit dans src\App.cs.
$lock = Join-Path $obj 'ProcessLight.Verrou.exe'
$version = [regex]::Matches([IO.File]::ReadAllText("$root\src\App.cs"), '(?m)^\[assembly: Assembly(File)?Version\("[\d.]+"\)\]') | ForEach-Object Value
if (@($version).Count -ne 2) { throw 'Le numéro de version est introuvable dans src\App.cs.' }
[IO.File]::WriteAllLines("$obj\Verrou.version.cs", [string[]](@('using System.Reflection;') + $version))
& "$fw\csc.exe" /nologo /noconfig /platform:x64 /optimize+ /warnaserror+ /codepage:65001 /target:exe "/r:$fw\System.dll" "/out:$lock" "$root\src\verrou\Verrou.cs" "$obj\Verrou.version.cs"
if ($LASTEXITCODE -ne 0) { throw 'La compilation du verrou a échoué.' }

$common = @('/nologo', '/noconfig', '/platform:x64', '/optimize+', '/warnaserror+', '/codepage:65001',
            "/resource:$root\src\MainWindow.xaml,MainWindow.xaml", "/resource:$ico,processlight.ico", "/resource:$lock,ProcessLight.Verrou.exe", "/resource:$root\src\ProcessLight.pow,ProcessLight.pow") + $refs
$src = @((Get-ChildItem "$root\src\*.cs").FullName)

& "$fw\csc.exe" @common /target:winexe "/win32icon:$ico" "/win32manifest:$root\src\app.manifest" "/out:$obj\ProcessLight.exe" @src
if ($LASTEXITCODE -ne 0) { throw 'La compilation a échoué.' }

if ($Test -or $SansLivrer) {
    $tests = @((Get-ChildItem "$root\tests\*.cs").FullName)
    & "$fw\csc.exe" @common /target:exe /main:ProcessLight.Tests.TestProgram "/out:$obj\ProcessLightTests.exe" @src @tests
    if ($LASTEXITCODE -ne 0) { throw 'La compilation des tests a échoué.' }
}
if ($Test) {
    # Une règle de ProcessLight sur le programme qui ouvre ce terminal lui retire des cœurs : les tests échoueraient à tort.
    (Get-Process -Id $PID).ProcessorAffinity = [IntPtr][long]([math]::Pow(2, [Environment]::ProcessorCount) - 1)
    & "$obj\ProcessLightTests.exe"
    if ($LASTEXITCODE -ne 0) { throw 'Des tests ont échoué.' }
}
if (-not $SansLivrer) {
    try { Copy-Item "$obj\ProcessLight.exe" "$dist\ProcessLight.exe" -Force -ErrorAction Stop }
    catch [IO.IOException] {
        # Windows permet de déplacer un programme ouvert : l'ancien finit sa vie dans obj, le nouveau prend sa place.
        Move-Item "$dist\ProcessLight.exe" "$obj\ProcessLight-ancien-$(Get-Date -Format yyyyMMdd-HHmmss).exe"
        Copy-Item "$obj\ProcessLight.exe" "$dist\ProcessLight.exe"
        "ProcessLight est ouvert : quitte-le depuis l'icône près de l'horloge, puis rouvre-le pour passer à la nouvelle version."
    }
    "OK  $dist\ProcessLight.exe  ($([math]::Round((Get-Item "$dist\ProcessLight.exe").Length / 1KB)) Ko)"
}

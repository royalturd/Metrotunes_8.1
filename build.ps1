# Builds MetroTunes for Windows Phone 8.1 with the 8.1 SDK and Roslyn only (no Visual Studio 2013).
# -Test adds Script.cs, which lets the PC drive the app. Do not hand out a test build.
param([switch]$Test)
$ErrorActionPreference = 'Stop'; Set-Location $PSScriptRoot
$pf = ${env:ProgramFiles(x86)}; $kit = "$pf\Windows Kits\8.1\bin\x86"
$csc = & "$pf\Microsoft Visual Studio\Installer\vswhere.exe" -latest -find 'MSBuild\**\Bin\Roslyn\csc.exe' | select -First 1
$exp = "$pf\Microsoft SDKs\Windows\v10.0A\bin\NETFX 4.8 Tools\WinMDExp.exe"
$refs = @(Get-ChildItem "$pf\Reference Assemblies\Microsoft\Framework\WindowsPhoneApp\v8.1\*.dll" | % FullName) + "$pf\Windows Phone Kits\8.1\References\CommonConfiguration\Neutral\Windows.winmd"
function Assert-Tool($name) { if ($LASTEXITCODE -ne 0) { throw "$name failed ($LASTEXITCODE)" } }
New-Item obj -ItemType Directory -Force | Out-Null
$out = if ($Test) { 'MetroTunes81-test.appx' } else { 'MetroTunes81.appx' }
$common = @('/nologo','/noconfig','/nostdlib+','/optimize+','/langversion:5','/platform:anycpu') + ($refs | % { "/reference:$_" })
$define = if ($Test) { @('/define:TEST') } else { @() }
& $csc $common /define:TASK /target:winmdobj /out:obj\MetroTunes.Audio.winmdobj AudioTask.cs Shared.cs; Assert-Tool csc
& $exp ($refs | % { "/reference:$_" }) /out:pkg\MetroTunes.Audio.winmd obj\MetroTunes.Audio.winmdobj; Assert-Tool winmdexp
& $csc $common $define /target:appcontainerexe '/resource:Main.xaml,Main.xaml' /out:pkg\MetroTunes81.exe App.cs Search.cs Shared.cs Script.cs; Assert-Tool csc
Remove-Item pkg\resources.pri -ErrorAction SilentlyContinue
& "$kit\makepri.exe" createconfig /cf obj\pri.xml /dq en-US /o | Out-Null; Assert-Tool makepri
& "$kit\makepri.exe" new /pr pkg /cf obj\pri.xml /mn pkg\AppxManifest.xml /of pkg\resources.pri /o | Out-Null; Assert-Tool makepri
& "$kit\makeappx.exe" pack /l /o /h SHA256 /d pkg /p $out | Out-Null; Assert-Tool makeappx
"built $out"

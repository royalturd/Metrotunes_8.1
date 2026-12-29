# Builds MetroTunes for Windows Phone 8.1 with the 8.1 SDK and Roslyn only (no Visual Studio 2013).
# -Test adds Script.cs, which lets the PC drive the app. Do not hand out a test build.
# Core\GoogleClient.local.cs (not in git) is a Google client for sign-in; -Public leaves it out.
param([switch]$Test, [switch]$Public)
$ErrorActionPreference = 'Stop'; Set-Location $PSScriptRoot
$pf = ${env:ProgramFiles(x86)}; $kit = "$pf\Windows Kits\8.1\bin\x86"
$csc = & "$pf\Microsoft Visual Studio\Installer\vswhere.exe" -latest -find 'MSBuild\**\Bin\Roslyn\csc.exe' | select -First 1
$exp = "$pf\Microsoft SDKs\Windows\v10.0A\bin\NETFX 4.8 Tools\WinMDExp.exe"
$refs = @(Get-ChildItem "$pf\Reference Assemblies\Microsoft\Framework\WindowsPhoneApp\v8.1\*.dll" | % FullName) + "$pf\Windows Phone Kits\8.1\References\CommonConfiguration\Neutral\Windows.winmd"
function Assert-Tool($name) { if ($LASTEXITCODE -ne 0) { throw "$name failed ($LASTEXITCODE)" } }
New-Item obj -ItemType Directory -Force | Out-Null
$out = if ($Test) { 'MetroTunes81-test.appx' } else { 'MetroTunes81.appx' }
$common = @('/nologo','/noconfig','/nostdlib+','/optimize+','/langversion:7.3','/platform:anycpu') + ($refs | % { "/reference:$_" })
$sources = @(Get-ChildItem *.cs | ? Name -notin 'AudioTask.cs','Joined.cs','Listen.cs' | % Name) + @(Get-ChildItem Core\*.cs | ? { -not ($Public -and $_.Name -like '*.local.cs') } | % { "Core\$($_.Name)" })
$define = if ($Test) { @('/define:TEST') } else { @() }
& $csc $common /define:TASK /target:winmdobj $define /out:obj\MetroTunes.Audio.winmdobj AudioTask.cs Joined.cs Listen.cs Shared.cs; Assert-Tool csc
& $exp ($refs | % { "/reference:$_" }) /out:pkg\MetroTunes.Audio.winmd obj\MetroTunes.Audio.winmdobj; Assert-Tool winmdexp
& $csc $common $define /target:appcontainerexe (Get-ChildItem Pages\*.xaml | % { "/resource:Pages\$($_.Name),$($_.Name)" }) /out:pkg\MetroTunes81.exe $sources; Assert-Tool csc
Remove-Item pkg\resources.pri -ErrorAction SilentlyContinue
& "$kit\makepri.exe" createconfig /cf obj\pri.xml /dq en-US /o | Out-Null; Assert-Tool makepri
& "$kit\makepri.exe" new /pr pkg /cf obj\pri.xml /mn pkg\AppxManifest.xml /of pkg\resources.pri /o | Out-Null; Assert-Tool makepri
# The phone only updates to a higher version, so builds that aren't for sharing get the days since 1 December 2026 and the minute of the day.
$manifest = "$PWD\pkg\AppxManifest.xml"; $kept = [IO.File]::ReadAllText($manifest)
try {
    if (-not $Public) { $now = Get-Date; [IO.File]::WriteAllText($manifest, ($kept -replace '(<Identity [^>]*Version="\d+\.\d+\.)\d+\.\d+', ('${1}' + ($now.Date - [datetime]'2026-12-01').Days + '.' + [int][math]::Floor($now.TimeOfDay.TotalMinutes)))) }
    & "$kit\makeappx.exe" pack /l /o /h SHA256 /d pkg /p $out | Out-Null; Assert-Tool makeappx
} finally { [IO.File]::WriteAllText($manifest, $kept) }
"built $out"

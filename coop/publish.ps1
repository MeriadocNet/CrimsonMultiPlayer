#requires -Version 7.3
[CmdletBinding()]
param([switch]$ClientOnly,[switch]$LocalTest)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path -Parent $PSScriptRoot
$build = Join-Path $root '.work\coop-build'
$dist = if ($LocalTest) { Join-Path $root '.work\party-build' } else { Join-Path $root 'dist\Coop' }
$panel = Join-Path $dist 'Client'
$service = if ($LocalTest) { Join-Path $dist 'Server' } else { Join-Path $root 'Client\Coop\Server' }
$dotnet = Join-Path $HOME '.nuget\packages'
if ($env:NUGET_PACKAGES) { $dotnet = $env:NUGET_PACKAGES }
$loader = Join-Path $root 'ServerData\ModClient\bin64\winmm.dll'
$exe = Join-Path $root 'Client\bin64\CrimsonDesert.exe'
if ((Get-FileHash -LiteralPath $exe).Hash -ne '0b51531ccd56e3699c6aee3101171ca3379a506ed5857308c35d35fb7859fe1e') { throw 'Expected project build 4090' }
if ((Get-FileHash -LiteralPath $loader).Hash -ne '031a3e5576d91dce1e438d36b9a3d462c7334ab4791990a8ff1e3ddc0e132daf') { throw 'Expected ASI loader 9.7.4' }
foreach ($folder in $panel,$build) {
    $entry = [IO.DirectoryInfo]::new($folder)
    while ($null -ne $entry -and $entry.FullName -ne $root) {
        if ($entry.LinkTarget) { throw "Unexpected output link $entry" }
        $entry = $entry.Parent
    }
    [void][IO.Directory]::CreateDirectory($folder)
}
Push-Location -LiteralPath $PSScriptRoot
try {
    python -I -B "$root\tools\package_mod_runtime.py"
    if (!$? -or !(Test-Path -LiteralPath "$root\.work\mod-runtime.zip")) { throw 'Failed to build the embedded guest runtime.' }
    cmake -S Native -B $build -G 'Visual Studio 17 2022' -A x64 -DCOOP_CAMP_TRACE=ON
    cmake --build $build --config Release --parallel 4
    ctest --test-dir $build -C Release --output-on-failure
    $options = @('-p:PublishSingleFile=true','-p:EnableCompressionInSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true','-p:PublishTrimmed=false')
    dotnet publish Panel -c Release -r win-x64 --self-contained true --nologo -o $panel @options
    Copy-Item -LiteralPath "$build\Release\CrimsonCoop.asi",$loader -Destination $panel
    $notices = @(
        "$dotnet\microsoft.netcore.app.runtime.win-x64\10.0.16\LICENSE.TXT",
        "$dotnet\microsoft.netcore.app.runtime.win-x64\10.0.16\THIRD-PARTY-NOTICES.TXT",
        "$dotnet\microsoft.windowsdesktop.app.runtime.win-x64\10.0.16\LICENSE",
        "$root\ServerData\ModClient\Ultimate-ASI-Loader-LICENSE.txt")
    $text = foreach ($file in $notices) { [IO.File]::ReadAllText($file) }
    $cdse=Join-Path $root ".work/CDSE-source"
    $text+="CDSE 1cdab71219ef4f41cba3f5887253f49f8054c925 https://github.com/geonuz/crimson-desert-save-editor - Copyright 2026 RicePaddySoftware"
    foreach($item in @("LICENSE","LICENSES.md","CONTRIBUTING.md","licenses/Upstream-MPL-2.0.txt","licenses/K4os-LZ4-MIT.txt","licenses/LZ4-native-BSD-2-Clause.txt","src/CDSE.Core/Saves/SaveContainer.cs","src/CDSE.Core/Saves/ParcLayout.cs")){
        $text+=[IO.File]::ReadAllText((Join-Path $cdse $item))
    }
    Set-Content -LiteralPath "$panel\NOTICES.txt" -Value $text -Encoding utf8NoBOM

    $setup = [IO.File]::ReadAllText("$PSScriptRoot\Install-Mod.ps1")
    $setup = $setup.Replace('__ASI_SHA256__',(Get-FileHash "$panel\CrimsonCoop.asi").Hash)
    $setup = $setup.Replace('__PANEL_SHA256__',(Get-FileHash "$panel\CoopPanel.exe").Hash)
    [IO.File]::WriteAllText("$panel\Install-Mod.ps1",$setup)
    # Distribution allowlist. Never package pair files, server.pfx, SteamCMD, logs or game assets.
    $files = 'CrimsonCoop.asi','CoopPanel.exe','Install-Mod.ps1','winmm.dll','NOTICES.txt' |
        ForEach-Object { Join-Path $panel $_ }
    $zip = Join-Path $dist 'CrimsonCoop-client-win-x64.zip'
    Compress-Archive -LiteralPath $files -DestinationPath $zip -Force -CompressionLevel Fastest
    $digests = foreach ($file in @($zip) + $files) {
        $hash = (Get-FileHash -LiteralPath $file).Hash
        "$hash  $([IO.Path]::GetRelativePath($root,$file))"
    }
    Set-Content -LiteralPath "$dist\SHA256SUMS.txt" -Value $digests -Encoding ascii
    Write-Host "Package $zip"
} finally { Pop-Location }



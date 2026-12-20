param([switch]$LocalTest,[string]$DmmZip,[string]$CceZip)
$ErrorActionPreference='Stop'
$root=Split-Path (Split-Path $PSScriptRoot)
$dist=Join-Path $root 'dist\Coop'
$stage=Join-Path $root '.work\setup-build'
if($LocalTest){$dist=Join-Path $root '.work\party-build'}
if(!$DmmZip){$DmmZip=Join-Path $root 'vendor\DMM.zip'}
if(!$CceZip){$CceZip=Join-Path $root 'vendor\CCE.zip'}
New-Item -ItemType Directory -Path $stage -Force|Out-Null
$compiler="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$opts=@('/nologo','/platform:x64','/optimize+','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Web.Extensions.dll')
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip=[IO.Compression.ZipFile]::OpenRead($DmmZip)
try{
 if($zip.Entries.Count -ne 1 -or $zip.Entries[0].FullName -cne 'DMM.exe'){throw 'Expected DMM 5.6.5'}
 [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.Entries[0],"$stage\DMM.exe",$true)
}finally{$zip.Dispose()}
if((Get-FileHash "$stage\DMM.exe").Hash -ne '1E22366D945311F206CB3F281851F315C0FE6B522F49134DF2B8066F8DEEA807'){throw 'Unexpected DMM binary'}
if((Get-FileHash -LiteralPath $CceZip).Hash -ne 'A52F546FAFA0E7812B4E8635DF91EEFA2F5AE32F996CA7CF74CE4A12B3F61481'){throw 'Expected CCE Barber 9.1.51'}
$opts+="/resource:$stage\DMM.exe,DMM.exe"
$opts+="/resource:$CceZip,CCE.zip"
$hashes=Get-Content "$dist\SHA256SUMS.txt"
$code='static class Release { public static readonly System.Collections.Generic.Dictionary<string,string> Files=new System.Collections.Generic.Dictionary<string,string>{'
foreach($name in 'CrimsonCoop.asi','winmm.dll','NOTICES.txt','Install-Mod.ps1','CoopPanel.exe'){
  $file="$dist\Client\$name"
  $hash=(Get-FileHash -LiteralPath $file).Hash
  $relative=$file.Substring($root.Length+1).Replace('/','\')
  if("$hash  $relative" -notin $hashes){throw "Invalid file: $name"}
  $opts+="/resource:$file,$name"
  $code+='{"'+$name+'","'+$hash+'"},'
}
$code+='};}'
Set-Content -LiteralPath "$stage\Release.cs" -Value $code -Encoding ASCII
$opts+=@("$PSScriptRoot\Setup.cs","$stage\Release.cs")
$name='CrimsonMultiPlayer-4090-DMM-Setup.exe'
& $compiler /target:winexe "/out:$stage\$name" @opts
if($LASTEXITCODE){throw 'Build failed'}
if($env:COOP_SETUP_TEST -eq '1'){
 & $compiler /target:exe /main:Checks "/out:$stage\Checks.exe" @opts "$PSScriptRoot\Checks.cs"
 if($LASTEXITCODE){throw 'Test build failed'}
 & "$stage\Checks.exe"
 if($LASTEXITCODE){throw 'Tests failed'}
}
Copy-Item -LiteralPath "$stage\$name" -Destination "$dist\$name" -Force
$hash=(Get-FileHash -LiteralPath "$dist\$name").Hash
Set-Content -LiteralPath "$dist\$name.sha256" -Value "$hash  $name" -Encoding ascii
Write-Output "$hash  $name"


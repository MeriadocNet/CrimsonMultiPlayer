$ErrorActionPreference='Stop'
$root=Split-Path (Split-Path $PSScriptRoot)
$dist=Join-Path $root 'dist\Coop'
$stage=Join-Path $root '.work\setup-build'
New-Item -ItemType Directory -Path $stage -Force|Out-Null
$compiler="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$opts=@('/nologo','/platform:x64','/optimize+','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Web.Extensions.dll')
$hashes=Get-Content "$dist\SHA256SUMS.txt"
$code='static class Release { public static readonly System.Collections.Generic.Dictionary<string,string> Files=new System.Collections.Generic.Dictionary<string,string>{'
foreach($name in 'CrimsonCoop.asi','winmm.dll','NOTICES.txt','Install-Mod.ps1','CoopPanel.exe'){
  $file="$dist\Client\$name"
  $hash=(Get-FileHash -LiteralPath $file).Hash
  if("$hash  dist\Coop\Client\$name" -notin $hashes){throw "Invalid file: $name"}
  $opts+="/resource:$file,$name"
  $code+='{"'+$name+'","'+$hash+'"},'
}
$code+='};}'
Set-Content -LiteralPath "$stage\Release.cs" -Value $code -Encoding ASCII
$opts+=@("$PSScriptRoot\Setup.cs","$stage\Release.cs")
$name='CrimsonCoop-4090-Setup.exe'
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


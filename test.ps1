[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$exe=Join-Path $PSScriptRoot 'out\DeckControl.exe'
$p=Start-Process -FilePath $exe -ArgumentList '--selftest' -PassThru -WindowStyle Hidden
if(!$p.WaitForExit(60000)){throw 'Self-test timed out'}
if($p.ExitCode -ne 0){throw "Offline test failed ($($p.ExitCode))"}
'Offline profile, display and renderer checks passed.'

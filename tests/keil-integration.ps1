[Console]::OutputEncoding=[Text.Encoding]::UTF8
$ErrorActionPreference='Stop'
$d=Join-Path ([IO.Path]::GetTempPath()) ('Xiaoju Keil QA '+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $d | Out-Null
$s='C:\Keil_v5\C51\Examples\CSAMPLE'
foreach($n in 'CSAMPLE.uvproj','CSAMPLE1.C','CSAMPLE2.C','CSAMPLE3.C','ABSTRACT.TXT'){Copy-Item -LiteralPath (Join-Path $s $n) -Destination $d}
$proj=Join-Path $d 'CSAMPLE.uvproj'; $c=Join-Path $d 'CSAMPLE1.C'
$penc=[Text.Encoding]::GetEncoding(28591); $ptext=$penc.GetString([IO.File]::ReadAllBytes($proj))
if($ptext -match '<RunUserProg[12]>1</RunUserProg[12]>'){throw 'Unexpected hook'}
foreach($n in 'QA Output','QA Listing'){New-Item -ItemType Directory -Path (Join-Path $d $n)|Out-Null}
$ptext=$ptext.Replace('<OutputDirectory>.\</OutputDirectory>','<OutputDirectory>.\QA Output\</OutputDirectory>').Replace('<ListingPath>.\</ListingPath>','<ListingPath>.\QA Listing\</ListingPath>').Replace('<OutputName>CSample</OutputName>','<OutputName>XiaojuCheck.debug</OutputName>')
[IO.File]::WriteAllBytes($proj,$penc.GetBytes($ptext))
$original=[IO.File]::ReadAllBytes($c); $enc=[Text.Encoding]::GetEncoding(28591)
function Build($tag){
 $log=Join-Path $d ($tag+'.txt')
 $p=Start-Process -FilePath 'C:\Keil_v5\UV4\UV4.exe' -ArgumentList ('-r CSAMPLE.uvproj -j0 -o "'+$log+'"') -WorkingDirectory $d -WindowStyle Hidden -PassThru -Wait
 if(!(Test-Path -LiteralPath $log)){throw "No compiler log, exit $($p.ExitCode)"}
 $want=if($tag -eq 'bad'){2}else{0}
 if($p.ExitCode -ne $want){throw "Expected $want, got $($p.ExitCode)"}
 "$tag exit=$($p.ExitCode)"; Get-Content -LiteralPath $log | Select-Object -Last 15
 $ht=Get-ChildItem -LiteralPath (Join-Path $d 'QA Output') -Filter '*.build_log.htm'
 if(!$ht -or $ht[0].Name -ne 'XiaojuCheck.build_log.htm'){throw 'Keil output log was not generated with the expected name'}
 Copy-Item -LiteralPath $ht[0].FullName -Destination (Join-Path $d ($tag+'.htm'))
}
"Fixture: $d"
Build good
$raw=$enc.GetString($original); if(!$raw.Contains('SCON = 0x52;')){throw 'Fixture line not found'}
[IO.File]::WriteAllBytes($c,$enc.GetBytes($raw.Replace('SCON = 0x52;','SCON = ;')))
Build bad
[IO.File]::WriteAllBytes($c,$original)
Build fixed

$env:MIKAN_KEIL_FIXTURE=$d
& "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'check-desktop.ps1')
if($LASTEXITCODE -ne 0){throw 'Desktop tests failed'}
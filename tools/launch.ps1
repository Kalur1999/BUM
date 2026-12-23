# Launch Unturned without BattlEye (modules only load without it). -Dev enables the BUM dev command runner.
param([string]$UnturnedDir = "D:\steamgame\steamapps\common\Unturned", [switch]$Dev, [string]$DevId = "A", [string]$Name = "", [string]$JoinSuffix = "", [int]$Width = 1600, [int]$Height = 900)
$args2 = @("-window", "-screen-width", "$Width", "-screen-height", "$Height")
if ($Dev) { $args2 += "-BumDev"; $args2 += "-BumDevId=$DevId" }
if ($Name) { $args2 += "-BumName=$Name" }
if ($JoinSuffix) { $args2 += "-BumJoinSuffix=$JoinSuffix" }
Start-Process -FilePath (Join-Path $UnturnedDir "Unturned.exe") -ArgumentList $args2 -WorkingDirectory $UnturnedDir

$ErrorActionPreference='Stop'
$dir=Join-Path $env:LOCALAPPDATA 'Programs\PlayBPM'
$exe=Join-Path $dir 'PlayBPM.exe'
if(!(Test-Path $exe)){throw 'Falta PlayBPM.exe'}
$shell=New-Object -ComObject WScript.Shell
foreach($folder in 'Desktop','Programs'){
    $lnk=$shell.CreateShortcut((Join-Path ([Environment]::GetFolderPath($folder)) 'PlayBPM.lnk'))
    $lnk.TargetPath=$exe
    $lnk.WorkingDirectory=$dir
    $lnk.IconLocation="$exe,0"
    $lnk.Description='PlayBPM'
    $lnk.Save()
}

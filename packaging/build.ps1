$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $runtime = '9.0.23'
    $out = Join-Path $pwd 'artifacts'
    $app = Join-Path $out ('publish-' + [guid]::NewGuid().ToString('N'))
    $zip = Join-Path $out 'app.zip'
    $setup = Join-Path $out 'PlayBPM-Setup-x64.exe'
    dotnet publish PlayBPM.csproj -c Release -r win-x64 --self-contained true "-p:RuntimeFrameworkVersion=$runtime" -p:DebugType=None -o $app
    if ($LASTEXITCODE) { throw 'Error en dotnet publish' }
    foreach ($arch in 'win-x86','win-arm64') {
        $other = Join-Path $app "libvlc\$arch"
        if (Test-Path $other) { Remove-Item -Recurse -Force $other }
    }
    foreach ($file in 'PlayBPM.exe','libvlc\win-x64\libvlc.dll','coreclr.dll') {
        if (!(Test-Path (Join-Path $app $file))) { throw "Falta $file" }
    }
    Copy-Item packaging\*.txt $app
    $packages = (Get-Content obj\project.assets.json -Raw | ConvertFrom-Json).packageFolders.PSObject.Properties.Name
    foreach ($package in 'microsoft.netcore.app.runtime.win-x64','microsoft.windowsdesktop.app.runtime.win-x64') {
        foreach ($root in $packages) {
            $folder = Join-Path $root "$package\$runtime"
            if (!(Test-Path $folder)) { continue }
            Get-ChildItem $folder -File | Where-Object Name -Match 'LICENSE|NOTICES' | ForEach-Object {
                Copy-Item $_.FullName (Join-Path $app "$package-$($_.Name)")
            }
            break
        }
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if (Test-Path $zip) { Remove-Item $zip }
    [IO.Compression.ZipFile]::CreateFromDirectory($app,$zip)
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $csc /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /win32icon:play.ico "/out:$setup" "/resource:$zip,app.zip" /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll packaging\Setup.cs
    if ($LASTEXITCODE) { throw 'Error en el instalador' }
    Get-FileHash $setup -Algorithm SHA256
} finally { Pop-Location }

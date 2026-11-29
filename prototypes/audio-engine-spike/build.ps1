# PROTOTYPE (audio engine spike). Windows: fetch deps, patch miniaudio, build native wrapper + C# spike.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$deps = Join-Path $root 'deps'
$out  = Join-Path $root 'out'
New-Item -ItemType Directory -Force $deps, $out | Out-Null

if (-not (Test-Path "$deps/miniaudio.h")) {
    Invoke-WebRequest https://raw.githubusercontent.com/mackron/miniaudio/0.11.26/miniaudio.h -OutFile "$deps/miniaudio.h"
}
$ff = Get-ChildItem $deps -Directory -Filter 'ffmpeg-n9.1*' | Select-Object -First 1
if (-not $ff) {
    Invoke-WebRequest https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-n9.1-latest-win64-gpl-shared-9.1.zip -OutFile "$deps/ff.zip"
    Expand-Archive "$deps/ff.zip" $deps; Remove-Item "$deps/ff.zip"
    $ff = Get-ChildItem $deps -Directory -Filter 'ffmpeg-n9.1*' | Select-Object -First 1
}
python "$root/native/patch_miniaudio.py" "$deps/miniaudio.h" "$deps/miniaudio_patched.h"

$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -property installationPath
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'
cmd /c "`"$vcvars`" >nul && cl /nologo /O2 /LD /I`"$deps`" `"$root\native\kitara_audio.c`" /Fe:`"$out\kitara_audio.dll`" /Fo:`"$out\\`" ole32.lib"
if ($LASTEXITCODE -ne 0) { throw 'native build failed' }

Copy-Item "$($ff.FullName)/bin/*.dll" $out -Force
Copy-Item "$($ff.FullName)/bin/ffmpeg.exe" $out -Force
dotnet build "$root/Spike/Spike.csproj" -c Release -o $out --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'dotnet build failed' }
Write-Host "Built. Run: $out\Spike.exe   (or .\run.ps1)"

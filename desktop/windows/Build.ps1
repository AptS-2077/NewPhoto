param([Parameter(Mandatory)][string]$Python,[Parameter(Mandatory)][string]$Models,[Parameter(Mandatory)][string]$Output)
$ErrorActionPreference='Stop'
$Python=(Resolve-Path $Python).Path
$Models=(Resolve-Path $Models).Path
$Output=[IO.Path]::GetFullPath($Output)
if(Test-Path $Output){throw 'Use a fresh output path'}
$stage=Join-Path $Output 'stage'
New-Item $stage -ItemType Directory -Force|Out-Null
Push-Location $PSScriptRoot
try {
 & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /codepage:65001 /platform:x64 /target:winexe /out:$stage\NewPhoto.exe /r:System.Security.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll *.cs Installer\Updates.cs
 if($LASTEXITCODE){throw 'Compilation failed'}
 & "$stage\NewPhoto.exe" --test | Out-String
 if($LASTEXITCODE){throw 'Desktop regression'}
 & $Python -m PyInstaller --noconfirm --clean --onedir --noupx --name NewPhotoEngine --workpath "$Output\work" --specpath $Output --distpath $Output --collect-binaries onnxruntime --collect-data cv2 --hidden-import portrait_local --paths $PSScriptRoot "$PSScriptRoot\worker.py"
 if($LASTEXITCODE){throw 'Engine build failed'}
 Move-Item "$Output\NewPhotoEngine" "$stage\engine"
 New-Item "$stage\engine\models" -ItemType Directory|Out-Null
 foreach($n in '2d106det.onnx','gfpgan_1.4.onnx','u2netp.onnx'){Copy-Item "$Models\$n" "$stage\engine\models"}
 Copy-Item README.md $stage
 & .\Installer\Build.cmd $stage "$Output\NewPhoto-3.0-Setup.exe"
 if($LASTEXITCODE){throw 'Packaging failed'}
}finally{Pop-Location}

# Genera el instalador de OmniSync con Velopack en dist\.
# Uso:  powershell -File tools\empaquetar.ps1 [-Version 2.0.0-alpha.1]
# Requiere:  dotnet tool install -g vpk --version 1.2.161   (la misma versión que el paquete Velopack)
param([string]$Version = "2.0.0-alpha.1")

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$publish = Join-Path $root "dist\publicado"
$output = Join-Path $root "dist\instalador"

if (-not (Test-Path (Join-Path $root "src\OmniSync.App\omnisync.json"))) {
    throw "Falta src\OmniSync.App\omnisync.json con el identificador de la aplicación de Microsoft."
}

Remove-Item $publish -Recurse -Force -ErrorAction SilentlyContinue
dotnet publish (Join-Path $root "src\OmniSync.App\OmniSync.App.csproj") -c Release -r win-x64 --self-contained -o $publish -p:Version=$Version
if ($LASTEXITCODE -ne 0) { throw "Falló la publicación." }

# El id NO puede ser OmniSync: Velopack instala en %LOCALAPPDATA%\<id> y desinstalar borra esa carpeta,
# y ahí viven los datos de la persona.
vpk pack --packId Whoar.OmniSyncApp --packVersion $Version --packDir $publish --mainExe OmniSync.exe --runtime win-x64 `
    --packTitle OmniSync --packAuthors Whoar --icon (Join-Path $root "src\OmniSync.App\Assets\omnisync.ico") --outputDir $output
if ($LASTEXITCODE -ne 0) { throw "Falló el empaquetado." }
Write-Host "Listo: $output"

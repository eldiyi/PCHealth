<#
.SYNOPSIS
  Publica PCHealth para distribuir:
    artifacts/portable/PCHealth-<versión>-portable.exe y pchealth.exe → un único .exe autocontenido cada uno (sin instalar .NET)
    artifacts/install/                               → app, CLI y servicio en una carpeta (comparten el runtime) para el MSI
    artifacts/PCHealth-<versión>-x64.msi             → instalador que registra el servicio
.PARAMETER Version     Versión (X.Y.Z). Por defecto la de Directory.Build.props.
.PARAMETER Repository  propietario/nombre en GitHub para buscar actualizaciones (vacío: no se buscan).
.PARAMETER NoMsi       No construye el instalador.
.PARAMETER CertificatePath / CertificatePassword  Si se indican, firma los .exe y el .msi con signtool.
#>
param(
    [string]$Version = "",
    [string]$Repository = "",
    [switch]$NoMsi,
    [string]$CertificatePath = $env:PCHEALTH_CERT_PATH,
    [string]$CertificatePassword = $env:PCHEALTH_CERT_PASSWORD
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "artifacts"
$rid = "win-x64"

$common = @("-c", "Release", "-r", $rid, "--self-contained", "true", "-nologo", "-v", "q")
if ($Version) { $common += "-p:Version=$Version" }
if ($Repository) { $common += "-p:PCHealthRepository=$Repository" }

function Invoke-Dotnet([string[]]$arguments) {
    & dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($arguments[0]) ha fallado ($LASTEXITCODE)" }
}

Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue

# 1. Portables: un solo .exe autocontenido.
$single = @("-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true", "-p:EnableCompressionInSingleFile=true",
            "-p:DebugType=none")
Invoke-Dotnet (@("publish", "$root/src/PCHealth.App/PCHealth.App.csproj", "-o", "$out/tmp/app") + $common + $single)
Invoke-Dotnet (@("publish", "$root/src/PCHealth.Cli/PCHealth.Cli.csproj", "-o", "$out/tmp/cli") + $common + $single)
$appVersion = if ($Version) { $Version } else { ([xml](Get-Content "$root/Directory.Build.props")).Project.PropertyGroup.Version.'#text' }
New-Item -ItemType Directory -Force "$out/portable" | Out-Null
# Windows no distingue mayúsculas: «PCHealth.exe» y «pchealth.exe» serían el mismo archivo.
Copy-Item "$out/tmp/app/PCHealth.App.exe" "$out/portable/PCHealth-$appVersion-portable.exe"
Copy-Item "$out/tmp/cli/pchealth.exe" "$out/portable/pchealth.exe"
Remove-Item -Recurse -Force "$out/tmp"

# 2. Carpeta de instalación: los tres programas comparten el mismo runtime.
$folder = @("-p:DebugType=none", "-p:SatelliteResourceLanguages=es%3Ben")
foreach ($p in "PCHealth.App", "PCHealth.Cli", "PCHealth.Service") {
    Invoke-Dotnet (@("publish", "$root/src/$p/$p.csproj", "-o", "$out/install") + $common + $folder)
}

function Invoke-Sign([string[]]$files) {
    if (-not $CertificatePath) { return }
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $signtool) { throw "No encuentro signtool.exe (Windows SDK)." }
    & $signtool.FullName sign /f $CertificatePath /p $CertificatePassword /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $files
    if ($LASTEXITCODE -ne 0) { throw "signtool ha fallado ($LASTEXITCODE)" }
}

Invoke-Sign @("$out/portable/PCHealth-$appVersion-portable.exe", "$out/portable/pchealth.exe",
              "$out/install/PCHealth.App.exe", "$out/install/pchealth.exe", "$out/install/PCHealth.Service.exe")

# 3. Instalador.
if (-not $NoMsi) {
    $msiVersion = $appVersion
    Invoke-Dotnet @("build", "$root/installer/PCHealth.Installer.wixproj", "-c", "Release", "-nologo", "-v", "q",
                    "-p:ProductVersion=$msiVersion", "-p:PublishDir=$out/install/", "-o", "$out/msi")
    $msi = Join-Path $out "PCHealth-$msiVersion-x64.msi"
    Move-Item "$out/msi/PCHealth.Installer.msi" $msi -Force
    Remove-Item -Recurse -Force "$out/msi"
    Invoke-Sign @($msi)
}

Get-ChildItem $out -Recurse -File -Include *.exe, *.msi | Where-Object { $_.DirectoryName -notlike "*install*" -or $_.Name -like "*PCHealth*.exe" } |
    ForEach-Object { "{0,-60} {1,8:N1} MB" -f $_.FullName.Substring($root.Length + 1), ($_.Length / 1MB) }

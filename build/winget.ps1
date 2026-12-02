<#
.SYNOPSIS  Rellena las plantillas de packaging/winget para una versión ya publicada con build/publish.ps1.
.PARAMETER Repository  propietario/nombre en GitHub (donde estará el .msi de la versión).
#>
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Repository
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$msi = Join-Path $root "artifacts/PCHealth-$Version-x64.msi"
if (-not (Test-Path $msi)) { throw "No existe ${msi}: ejecuta antes build/publish.ps1 -Version $Version" }

# ProductCode del MSI (cambia en cada versión).
$installer = New-Object -ComObject WindowsInstaller.Installer
$db = $installer.GetType().InvokeMember("OpenDatabase", "InvokeMethod", $null, $installer, @([string](Resolve-Path $msi).Path, [int]0))
$view = $db.GetType().InvokeMember("OpenView", "InvokeMethod", $null, $db, @("SELECT Value FROM Property WHERE Property='ProductCode'"))
$view.GetType().InvokeMember("Execute", "InvokeMethod", $null, $view, $null) | Out-Null
$record = $view.GetType().InvokeMember("Fetch", "InvokeMethod", $null, $view, $null)
$productCode = $record.GetType().InvokeMember("StringData", "GetProperty", $null, $record, 1)
$view.GetType().InvokeMember("Close", "InvokeMethod", $null, $view, $null) | Out-Null
[System.Runtime.InteropServices.Marshal]::ReleaseComObject($db) | Out-Null

$owner = $Repository.Split("/")[0]
$values = @{
    "{{ID}}" = "$owner.PCHealth"; "{{VERSION}}" = $Version; "{{REPO}}" = $Repository; "{{OWNER}}" = $owner
    "{{SHA256}}" = (Get-FileHash $msi -Algorithm SHA256).Hash; "{{PRODUCTCODE}}" = $productCode
}
$out = Join-Path $root "artifacts/winget/$Version"
New-Item -ItemType Directory -Force $out | Out-Null
foreach ($template in Get-ChildItem "$root/packaging/winget/*.yaml") {
    $text = Get-Content $template.FullName -Raw -Encoding UTF8
    foreach ($k in $values.Keys) { $text = $text.Replace($k, $values[$k]) }
    $name = $template.Name.Replace("PCHealth", "$owner.PCHealth")
    [IO.File]::WriteAllText((Join-Path $out $name), $text, (New-Object Text.UTF8Encoding $false))
}
Write-Output "Manifiestos en $out (ProductCode $productCode)"

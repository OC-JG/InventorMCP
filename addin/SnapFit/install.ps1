# Builds the add-in, copies it beside Inventor's add-in manifests and registers it.
# Close Inventor first (it locks the DLL), then start it again afterwards.
#   powershell -ExecutionPolicy Bypass -File addin\SnapFit\install.ps1
param([string]$InventorVersion = "2027")
$ErrorActionPreference = "Stop"

$out = Join-Path $PSScriptRoot "bin\Release"
dotnet build (Join-Path $PSScriptRoot "SnapFit.csproj") -c Release -o $out "-p:InventorDir=C:\Program Files\Autodesk\Inventor $InventorVersion"
if ($LASTEXITCODE -ne 0) { throw "build failed" }

$addins = Join-Path $env:APPDATA "Autodesk\Inventor $InventorVersion\Addins"
$home_ = Join-Path $addins "SnapFit"
New-Item -ItemType Directory -Force $home_ | Out-Null
try { Copy-Item (Join-Path $out "SnapFit.*") $home_ -Force }
catch { throw "Could not replace SnapFit.dll - close Inventor and run this again. ($_)" }

@"
<?xml version="1.0" encoding="utf-8"?>
<Addin Type="Standard">
  <ClassId>{6B1F3D52-8C0E-4B7A-9E55-2A4D7C31F0A8}</ClassId>
  <ClientId>{6B1F3D52-8C0E-4B7A-9E55-2A4D7C31F0A8}</ClientId>
  <DisplayName>Snap Fit XL</DisplayName>
  <Description>Cantilever, U, L, loop, annular and torsion snap fits with strain and force figures</Description>
  <Assembly>$home_\SnapFit.dll</Assembly>
  <LoadOnStartUp>1</LoadOnStartUp>
  <UserUnloadable>1</UserUnloadable>
  <Hidden>0</Hidden>
</Addin>
"@ | Out-File (Join-Path $addins "SnapFit.Inventor.addin") -Encoding utf8

Write-Host "Installed to $home_. Start Inventor: the Snap Fit XL panel is on the 3D Model tab of a part."

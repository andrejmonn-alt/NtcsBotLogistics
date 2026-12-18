# Builds the Client and Server DLLs and installs the mod into <Barotrauma>/LocalMods/NtcsLogistics.
# Run from the repository folder:  powershell -ExecutionPolicy Bypass -File tools\deploy.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

foreach ($side in 'Client', 'Server') {
    dotnet build "$root\src\NtcsLogistics.$side\NtcsLogistics.$side.csproj" -c Release --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $side" }
}

# Same game folder the build used: src/GameDir.props if present, else the default Steam path.
$gameDir = 'C:\Program Files (x86)\Steam\steamapps\common\Barotrauma'
$props = Join-Path $root 'src\GameDir.props'
if (Test-Path $props) { $gameDir = ([xml](Get-Content $props)).Project.PropertyGroup.GameDir }

$dest = Join-Path $gameDir 'LocalMods\NtcsLogistics'
# Only ever replace a folder that holds this mod.
if ((Test-Path $dest) -and -not (Select-String -Path "$dest\filelist.xml" -Pattern 'name="NTCS Bot Logistics"' -Quiet)) {
    throw "$dest exists and is not NTCS Bot Logistics. Nothing was changed."
}

if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
New-Item -ItemType Directory -Force "$dest\bin\Client", "$dest\bin\Server" | Out-Null
Copy-Item "$root\content\*" $dest -Recurse -Force
foreach ($side in 'Client', 'Server') {
    Copy-Item "$root\build\$side\NtcsLogistics.dll", "$root\build\$side\NtcsLogistics.pdb" "$dest\bin\$side\"
}
Write-Host "Deploy OK: $dest"

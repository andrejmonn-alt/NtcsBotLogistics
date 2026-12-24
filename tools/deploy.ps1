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

# Steam Workshop number the game wrote into the installed filelist.xml on publishing: kept, or the next publish would make a second item.
$workshopId = $null
if (Test-Path "$dest\filelist.xml") {
    $m = Select-String -Path "$dest\filelist.xml" -Pattern 'steamworkshopid="(\d+)"'
    if ($m) { $workshopId = $m.Matches[0].Groups[1].Value }
}
if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
New-Item -ItemType Directory -Force "$dest\bin\Client", "$dest\bin\Server" | Out-Null
Copy-Item "$root\content\*" $dest -Recurse -Force
# RKKF submarines: copied from their own packages in LocalMods (always the latest version you saved in the editor) as
# non-player subs of this mod, so they need not be enabled and multiplayer clients get them with this mod.
# A sub's own name is inside its file: an RKKF copy keeps the name of the player's sub it came from, and the game will not put a second
# sub of the same name on the level (the Komarik never appeared while we sailed the Komarik). Each copy gets " RKKF" (in Cyrillic) added to its name. The script stays ASCII: Windows PowerShell reads a file without BOM in the
# system code page, so the Cyrillic suffix is built from character codes.
function Copy-RkkfSub([string]$src, [string]$dst, [string]$mark) {
    $in = [System.IO.File]::OpenRead($src)
    try {
        $gz = New-Object System.IO.Compression.GZipStream($in, [System.IO.Compression.CompressionMode]::Decompress)
        $xml = (New-Object System.IO.StreamReader($gz, [System.Text.Encoding]::UTF8)).ReadToEnd()
    } finally { $in.Dispose() }
    $re = [regex]'(<Submarine\b[^>]*?\sname=")([^"]*)(")'
    $m = $re.Match($xml)
    if (-not $m.Success) { Copy-Item -LiteralPath $src $dst; return }
    # Not every sub of the list is the RKKF's (the Coalition's patrol, the separatists' capsule): those have a hull number as the third field.
    if ($mark) { $suffix = ' ' + $mark } else { $suffix = ' ' + [string][char]0x0420 + [char]0x041A + [char]0x041A + [char]0x0424 }
    if (-not $m.Groups[2].Value.EndsWith($suffix)) {
        $xml = $xml.Substring(0, $m.Groups[2].Index) + $m.Groups[2].Value + $suffix + $xml.Substring($m.Groups[2].Index + $m.Groups[2].Length)
    }
    $bytes = (New-Object System.Text.UTF8Encoding $false).GetBytes($xml)
    $out = [System.IO.File]::Create($dst)
    try {
        $gzo = New-Object System.IO.Compression.GZipStream($out, [System.IO.Compression.CompressionMode]::Compress)
        $gzo.Write($bytes, 0, $bytes.Length)
        $gzo.Dispose()
    } finally { $out.Dispose() }
}
$subList = Join-Path $root 'content\Rkkf\subs.txt'
$subLines = @()
if (Test-Path $subList) {
    New-Item -ItemType Directory -Force "$dest\Rkkf\Subs" | Out-Null
    foreach ($line in [System.IO.File]::ReadAllLines($subList, [System.Text.Encoding]::UTF8)) {
        if (-not $line.Contains('|')) { continue }
        $folder, $file, $mark = $line.Trim().Split('|')
        $src = Join-Path $gameDir "LocalMods\$folder\$file"
        if (Test-Path -LiteralPath $src) {
            Copy-RkkfSub $src (Join-Path $dest "Rkkf\Subs\$file") $mark
            $subLines += "  <NonPlayerSubmarine file=""%ModDir%/Rkkf/Subs/$file"" />"
            Write-Host "RKKF sub: $file"
        } else {
            Write-Host "RKKF sub not found (skipped): $src"
        }
    }
    $fl = "$dest\filelist.xml"
    $text = [System.IO.File]::ReadAllText($fl, [System.Text.Encoding]::UTF8).Replace('<!--RKKF-SUBS-->', ($subLines -join "`r`n"))
    [System.IO.File]::WriteAllText($fl, $text, (New-Object System.Text.UTF8Encoding $false))
}

# Melodies (recordings of your own, kept local, never committed): content\Rkkf\Music\*.ogg for the bayan (accordion),
# content\Rkkf\Music\Guitar\*.ogg for the guitar. Where there are any, that instrument gets them as extra tunes (one picked at random
# each time someone starts playing; the game's own tunes stay): an override of the game's item is written next to them and listed
# in filelist.xml in place of the marker. No files -> nothing changes.
$musicDir = Join-Path $root 'content\Rkkf\Music'
$musicLine = ''
$items = @()
$bayan = @(); $guitar = @()
if (Test-Path $musicDir) { $bayan = @(Get-ChildItem -LiteralPath $musicDir -Filter *.ogg -File | Sort-Object Name) }
if (Test-Path "$musicDir\Guitar") { $guitar = @(Get-ChildItem -LiteralPath "$musicDir\Guitar" -Filter *.ogg -File | Sort-Object Name) }
if ($bayan.Count -gt 0) {
    $sounds = @('        <sound file="Content/Items/Misc/AccordionLoop.ogg" type="OnUse" range="600" loop="true" />')
    foreach ($t in $bayan) {
        $sounds += "        <sound file=""%ModDir%/Rkkf/Music/$($t.Name)"" type=""OnUse"" range=""900"" loop=""true"" stream=""true"" />"
        Write-Host "Bayan tune: $($t.Name)"
    }
    $items += @"
    <Item name="" identifier="accordion" category="Misc" Tags="smallitem,instrument" scale="0.5" description="" price="300" impactsoundtag="impact_metal_light" isshootable="true">
      <PreferredContainer primary="crewcab" spawnprobability="0.05" notcampaign="true"/>
      <PreferredContainer secondary="wreckcrewcab,abandonedcrewcab,piratecrewcab" spawnprobability="0.1"/>
      <PreferredContainer secondary="outpoststoragecab"/>
      <Price baseprice="50">
        <Price storeidentifier="merchantoutpost" minavailable="1"/>
        <Price storeidentifier="merchantcity" minavailable="1"/>
        <Price storeidentifier="merchantresearch" sold="false" />
        <Price storeidentifier="merchantmilitary" sold="false" />
        <Price storeidentifier="merchantmine" sold="false" />
      </Price>
      <RangedWeapon reload="1" />
      <Upgrade gameversion="0.9.2.0" scale="0.5" />
      <InventoryIcon texture="Content/Items/InventoryIconAtlas.png" sourcerect="576,956,64,64" origin="0.5,0.5" />
      <Sprite texture="Content/Items/Misc/Misc.png" sourcerect="164,5,92,110" depth="0.55" origin="0.5,0.5" />
      <Body width="92" height="110" density="20" />
      <Holdable slots="RightHand+LeftHand,Any" controlpose="true" aimable="false" aimpos="50,-20" handle1="-20,0" handle2="-10,0" swingamount="50,0" swingspeed="0.5" swingwhenusing="true" msg="ItemMsgPickUpSelect">
$($sounds -join "`r`n")
      </Holdable>
    </Item>
"@
}
if ($guitar.Count -gt 0) {
    $sounds = @()
    foreach ($n in 1..3) { $sounds += "          <sound file=""Content/Items/Misc/Guitar$n.ogg"" range=""600"" loop=""true"" />" }
    foreach ($t in $guitar) {
        $sounds += "          <sound file=""%ModDir%/Rkkf/Music/Guitar/$($t.Name)"" range=""900"" loop=""true"" stream=""true"" />"
        Write-Host "Guitar tune: $($t.Name)"
    }
    $items += @"
    <Item name="" identifier="guitar" category="Misc" Tags="bigitem,instrument" scale="0.5" description="" price="300" isshootable="true">
      <Upgrade gameversion="0.9.2.0" scale="0.5"/>
      <Price baseprice="50">
        <Price storeidentifier="merchantoutpost" minavailable="1"/>
        <Price storeidentifier="merchantcity" minavailable="1"/>
        <Price storeidentifier="merchantresearch" sold="false" />
        <Price storeidentifier="merchantmilitary" sold="false" />
        <Price storeidentifier="merchantmine" sold="false" />
      </Price>
      <InventoryIcon texture="Content/Items/InventoryIconAtlas.png" sourcerect="512,256,64,64" origin="0.5,0.5" />
      <Sprite texture="Content/Items/Misc/Misc.png" sourcerect="0,0,97,254" depth="0.6" origin="0.5,0.5" />
      <Body radius="40" height="160" density="12" />
      <RangedWeapon reload="1" />
      <Holdable slots="RightHand+LeftHand" controlpose="true" aimpos="30,-20" handle1="-2,-40" handle2="5,50" swingamount="10,20" swingspeed="1" swingwhenusing="true" msg="ItemMsgPickUpSelect">
        <StatusEffect type="OnUse" target="Character">
          <Conditional HasStatusTag="!equals clown" />
$($sounds -join "`r`n")
        </StatusEffect>
        <StatusEffect type="OnUse" target="Character">
          <Conditional HasStatusTag="clown" />
          <sound file="Content/Items/Misc/GuitarClown.ogg" range="600" loop="true" />
        </StatusEffect>
      </Holdable>
    </Item>
"@
}
if ($items.Count -gt 0) {
    $xml = "<?xml version=""1.0"" encoding=""utf-8""?>`r`n<Items>`r`n  <Override>`r`n" + ($items -join "`r`n") + "`r`n  </Override>`r`n</Items>`r`n"
    New-Item -ItemType Directory -Force "$dest\Rkkf\Music" | Out-Null
    [System.IO.File]::WriteAllText("$dest\Rkkf\Music\instruments.xml", $xml, (New-Object System.Text.UTF8Encoding $false))
    $musicLine = '  <Item file="%ModDir%/Rkkf/Music/instruments.xml" />'
}
$fl = "$dest\filelist.xml"
$text = [System.IO.File]::ReadAllText($fl, [System.Text.Encoding]::UTF8).Replace('<!--RKKF-MUSIC-->', $musicLine)
[System.IO.File]::WriteAllText($fl, $text, (New-Object System.Text.UTF8Encoding $false))

if ($workshopId) {
    $fl = "$dest\filelist.xml"
    $text = [System.IO.File]::ReadAllText($fl, [System.Text.Encoding]::UTF8)
    if ($text -notmatch 'steamworkshopid=') {
        $text = $text.Replace('<contentpackage name="NTCS Bot Logistics"', "<contentpackage name=""NTCS Bot Logistics"" steamworkshopid=""$workshopId""")
        [System.IO.File]::WriteAllText($fl, $text, (New-Object System.Text.UTF8Encoding $false))
    }
    Write-Host "Steam Workshop id kept: $workshopId"
}

foreach ($side in 'Client', 'Server') {
    Copy-Item "$root\build\$side\NtcsLogistics.dll", "$root\build\$side\NtcsLogistics.pdb" "$dest\bin\$side\"
}
Write-Host "Deploy OK: $dest"

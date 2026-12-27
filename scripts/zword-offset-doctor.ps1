<#
.SYNOPSIS
    Data-driven PoE2 native struct offset verifier backed by GameOffsets/*.cs and zword.
.DESCRIPTION
    Reads expected [FieldOffset(...)] / const values directly from GameOffsets/*.cs (single
    source of truth), resolves every anchor dynamically via zword strings/vtables/callers
    (zero hardcoded virtual addresses), and compares live offsets against GameOffsets.
    Exits 0 if all offsets match, 1 if any drifted or failed.
#>
param(
    [string]$ExePath = 'C:\Program Files (x86)\Grinding Gear Games\Path of Exile 2\PathOfExile.exe',
    [string]$RepoRoot = 'E:\Projetos\GameHelper2Fork',
    [switch]$AutoFix,
    [switch]$Rebuild
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path $ExePath)) {
    Write-Error "PathOfExile.exe not found at: $ExePath"
    exit 1
}

if (-not (Get-Command zword -ErrorAction SilentlyContinue)) {
    Write-Error "zword CLI not found in PATH."
    exit 1
}

$results = [System.Collections.Generic.List[object]]::new()
$fileCache = @{}

function Get-GameOffsetExpected {
    param([string]$RelPath, [string]$Field)
    $full = Join-Path $RepoRoot $RelPath
    if (-not $fileCache.ContainsKey($full)) {
        if (-not (Test-Path $full)) {
            throw "GameOffsets file not found: $full"
        }
        $fileCache[$full] = Get-Content $full -Raw
    }
    $text = $fileCache[$full]
    if ($text -match "\[FieldOffset\((0x[0-9a-fA-F]+)\)\]\s+public\s+[^\s;]+\s+$([regex]::Escape($Field))\s*;") {
        return $Matches[1].ToLowerInvariant()
    }
    if ($text -match "(?:public|internal|private)\s+const\s+int\s+$([regex]::Escape($Field))\s*=\s*(0x[0-9a-fA-F]+)\s*;") {
        return $Matches[1].ToLowerInvariant()
    }
    throw "Could not parse offset for '$Field' in $RelPath"
}

function Normalize-Hex {
    param([string]$Val)
    if ([string]::IsNullOrEmpty($Val)) { return '' }
    if ($Val -match '^0x[0-9a-fA-F]+$') {
        return '0x{0:x}' -f [Convert]::ToInt64($Val, 16)
    }
    return $Val.ToLowerInvariant()
}

function Set-GameOffsetInFile {
    param([string]$RelPath, [string]$Field, [string]$NewHex)
    $full = Join-Path $RepoRoot $RelPath
    if (-not (Test-Path $full)) {
        throw "GameOffsets file not found for AutoFix: $full"
    }
    $text = [System.IO.File]::ReadAllText($full)
    $normHex = '0x{0:X}' -f [Convert]::ToInt64($NewHex, 16)

    $fieldPat = "(\[FieldOffset\()0x[0-9a-fA-F]+(\)\]\s+public\s+[^\s;]+\s+$([regex]::Escape($Field))\s*;)"
    $constPat = "((?:public|internal|private)\s+const\s+int\s+$([regex]::Escape($Field))\s*=\s*)0x[0-9a-fA-F]+(\s*;)"

    $updated = $text
    if ($text -match $fieldPat) {
        $updated = [regex]::Replace($text, $fieldPat, "`${1}$normHex`${2}", 1)
    }
    elseif ($text -match $constPat) {
        $updated = [regex]::Replace($text, $constPat, "`${1}$normHex`${2}", 1)
    }
    else {
        throw "Could not patch offset '$Field' in $RelPath"
    }

    if ($updated -ne $text) {
        [System.IO.File]::WriteAllText($full, $updated)
        $fileCache[$full] = $updated
        return $true
    }
    return $false
}

function Add-OffsetCheck {
    param([string]$Group, [string]$Field, [string]$RelPath, [string]$SourceField, [string]$Found)
    $expected = Normalize-Hex (Get-GameOffsetExpected -RelPath $RelPath -Field $SourceField)
    $normFnd = if ([string]::IsNullOrEmpty($Found)) { 'NOT_FOUND' } else { Normalize-Hex $Found }
    $status = if ($expected -eq $normFnd) { 'PASS' } else { 'DRIFTED' }
    $results.Add([pscustomobject]@{
        Group       = $Group
        Field       = $Field
        Expected    = $expected
        Found       = $normFnd
        Status      = $status
        RelPath     = $RelPath
        SourceField = $SourceField
    })
}

function Find-AnchorFunc {
    param([string]$Query, [string]$MustContainText, [int]$Limit = 10)
    $json = zword find-string $ExePath $Query --limit $Limit | ConvertFrom-Json
    foreach ($s in $json.strings) {
        if ($MustContainText -and $s.text -ne $MustContainText) { continue }
        if ($s.functions -and $s.functions.Count -gt 0) {
            return $s.functions
        }
    }
    return @()
}

function Read-PeUInt64AtVa {
    param([uint64]$Va)
    $targetRva = $Va - 0x140000000
    $fs = [System.IO.File]::OpenRead($ExePath)
    try {
        $br = [System.IO.BinaryReader]::new($fs)
        $fs.Position = 0x3c; $peOff = $br.ReadInt32()
        $fs.Position = $peOff + 6; $numSec = $br.ReadUInt16()
        $fs.Position = $peOff + 20; $optSize = $br.ReadUInt16()
        $secOff = $peOff + 24 + $optSize
        $fileOff = -1
        for ($i = 0; $i -lt $numSec; $i++) {
            $fs.Position = $secOff + $i * 40 + 8
            $null = $br.ReadUInt32(); $vaSec = $br.ReadUInt32(); $rsize = $br.ReadUInt32(); $ra = $br.ReadUInt32()
            if ($targetRva -ge $vaSec -and $targetRva -lt ($vaSec + $rsize)) {
                $fileOff = $ra + ($targetRva - $vaSec); break
            }
        }
        if ($fileOff -lt 0) { return [uint64]0 }
        $fs.Position = $fileOff
        return $br.ReadUInt64()
    }
    finally {
        $fs.Close()
    }
}

function Resolve-GealLambdaInner {
    param([string]$ExactName)
    $funcs = Find-AnchorFunc -Query $ExactName -MustContainText $ExactName -Limit 8
    foreach ($fn in $funcs) {
        $code = (zword decompile $ExePath $fn.address --text) -join "`n"
        if ($code -match 'field_0\s*=\s*\(uint64_t\)&g_(14[0-9a-fA-F]+)') {
            $vtVa = [Convert]::ToUInt64($Matches[1], 16)
            $vfunc2 = Read-PeUInt64AtVa -Va ($vtVa + 16)
            if ($vfunc2 -eq 0) { continue }
            $v2Code = (zword decompile $ExePath ('0x{0:x}' -f $vfunc2) --text) -join "`n"
            if ($v2Code -match '\{\s*(sub_14[0-9a-fA-F]+)\(') {
                $inner = $Matches[1] -replace '^sub_', '0x'
                return (zword decompile $ExePath $inner --text) -join "`n"
            }
            return $v2Code
        }
    }
    return ''
}

function Get-FilterTableGetters {
    param([string]$AnchorName = 'FracturedItem')
    $map = @{}
    $json = zword find-string $ExePath $AnchorName --limit 5 | ConvertFrom-Json
    $anchorVa = [uint64]0
    foreach ($s in $json.strings) {
        if ($s.text -ne $AnchorName -or -not $s.data_references) { continue }
        foreach ($dr in $s.data_references) {
            if ($dr.address -match '^0x[0-9a-fA-F]+$') {
                $anchorVa = [Convert]::ToUInt64($dr.address, 16)
                break
            }
        }
        if ($anchorVa -ne 0) { break }
    }
    if ($anchorVa -eq 0) { return $map }

    $fs = [System.IO.File]::OpenRead($ExePath)
    try {
        $br = [System.IO.BinaryReader]::new($fs)
        $fs.Position = 0x3c; $peOff = $br.ReadInt32()
        $fs.Position = $peOff + 6; $numSec = $br.ReadUInt16()
        $fs.Position = $peOff + 20; $optSize = $br.ReadUInt16()
        $secOff = $peOff + 24 + $optSize
        $secs = @()
        for ($i = 0; $i -lt $numSec; $i++) {
            $fs.Position = $secOff + $i * 40 + 8
            $null = $br.ReadUInt32(); $va = $br.ReadUInt32(); $rsize = $br.ReadUInt32(); $ra = $br.ReadUInt32()
            $secs += [pscustomobject]@{ VA = [uint64]0x140000000 + $va; End = [uint64]0x140000000 + $va + $rsize; RA = $ra }
        }
        $vaToOff = {
            param([uint64]$va)
            foreach ($sec in $secs) {
                if ($va -ge $sec.VA -and $va -lt $sec.End) { return $sec.RA + ($va - $sec.VA) }
            }
            return -1
        }
        for ($delta = -0x400; $delta -le 0x400; $delta += 32) {
            $entryVa = [uint64]([int64]$anchorVa + $delta)
            $eo = & $vaToOff $entryVa
            if ($eo -lt 0) { continue }
            $fs.Position = $eo
            $strPtr = $br.ReadUInt64()
            $null = $br.ReadUInt64()
            $fn2 = $br.ReadUInt64()
            if ($strPtr -eq 0 -or $fn2 -eq 0) { continue }
            $so = & $vaToOff $strPtr
            if ($so -lt 0) { continue }
            $fs.Position = $so
            $sb = [System.Text.StringBuilder]::new()
            $valid = $true
            for ($k = 0; $k -lt 64; $k++) {
                $ch = $br.ReadUInt16()
                if ($ch -eq 0) { break }
                if ($ch -lt 32 -or $ch -gt 126) { $valid = $false; break }
                [void]$sb.Append([char]$ch)
            }
            if ($valid -and $sb.Length -gt 0) {
                $map[$sb.ToString()] = ('0x{0:x}' -f $fn2)
            }
        }
    }
    finally {
        $fs.Close()
    }
    return $map
}

function Get-FilterGetterAddr {
    param([string]$Name)
    $json = zword find-string $ExePath $Name --limit 5 | ConvertFrom-Json
    foreach ($s in $json.strings) {
        if ($s.text -ne $Name -or -not $s.data_references) { continue }
        foreach ($dr in $s.data_references) {
            foreach ($f in $dr.record_fields) {
                if ($f.offset -eq 16 -and $f.kind -eq 'code_pointer' -and $f.value) {
                    return $f.value
                }
            }
        }
    }
    return ''
}

Write-Host "Checking PoE2 offsets via zword + GameOffsets/*.cs on: $ExePath" -ForegroundColor Cyan

# 1. DiesAfterTime
$datFuncs = Find-AnchorFunc -Query 'DiesAfterTime' -MustContainText 'DiesAfterTime'
$datElapsed = ''; $datTotal = ''
foreach ($fn in $datFuncs) {
    $code = (zword decompile $ExePath $fn.address --text) -join "`n"
    if ($code -match 'float_bits32_add__xmm0\([^\n]*\+\s*(0x[0-9a-fA-F]+)\)') { $datElapsed = $Matches[1] }
    if ($code -match 'float_bits32_compare_ordered__flags\([^\n]*\+\s*(0x[0-9a-fA-F]+)\)') { $datTotal = $Matches[1] }
    if ($datElapsed -and $datTotal) { break }
}
Add-OffsetCheck 'DiesAfterTime' 'ElapsedTime' 'GameOffsets\Objects\Components\DiesAfterTime.cs' 'ElapsedTime' $datElapsed
Add-OffsetCheck 'DiesAfterTime' 'TotalTime'   'GameOffsets\Objects\Components\DiesAfterTime.cs' 'TotalTime'   $datTotal

# 2. Actor.CurrentAction & ActionWrapper
$actJson = zword find-string $ExePath 'CurrentActionTargetLocation' --limit 5 | ConvertFrom-Json
$bid = $actJson.binary_id
$actFuncs = @()
foreach ($s in $actJson.strings) {
    if ($s.text -like '*CurrentActionTargetLocation*' -and $s.functions) {
        $actFuncs = $s.functions; break
    }
}
$currentActionOff = ''; $targetLocOff = ''; $destLocOff = ''; $actorGetAddr = ''
foreach ($fn in $actFuncs) {
    $startAddr = [Convert]::ToInt64($fn.address, 16)
    for ($off = 0; $off -le 0x200; $off += 0x100) {
        $probeAddr = '0x{0:x}' -f ($startAddr + $off)
        $asmJson = zword instructions-at $bid $probeAddr --count 64 | ConvertFrom-Json
        if (-not $asmJson.instructions) { continue }
        $asmText = ($asmJson.instructions | ForEach-Object { $_.instruction }) -join "`n"
        if (-not $actorGetAddr -and $asmText -match 'call ([0-9a-fA-F]+)h[\s\S]{0,120}\[rax\+([0-9a-fA-F]+)h\]') {
            $callHex = $Matches[1]
            $curOff = '0x' + $Matches[2]
            if ($curOff -eq (Get-GameOffsetExpected 'GameOffsets\Objects\Components\Actor.cs' 'CurrentActionPtr')) {
                $actorGetAddr = '0x' + $callHex.TrimStart('0')
                $currentActionOff = $curOff
            }
        }
        if (-not $targetLocOff -and $actorGetAddr) {
            $actorCallPat = ($actorGetAddr -replace '^0x', '').ToUpperInvariant()
            if ($asmText -match "call 0*$actorCallPat" + 'h[\s\S]{0,160}test rax,rax\s+je[^\n]+\s+mov rax,\[rax\+([0-9a-fA-F]+)h\]') {
                $targetLocOff = '0x' + $Matches[1]
            }
        }
        if (-not $destLocOff -and $asmText -match 'test al,1\s+je[^\n]+\s+mov rax,\[rdx\+([0-9a-fA-F]+)h\]') {
            $destLocOff = '0x' + $Matches[1]
        }
    }
    if (-not $currentActionOff -or -not $targetLocOff) {
        $asmJson = zword instructions-at $bid ('0x{0:x}' -f ($startAddr + 0x110)) --count 40 | ConvertFrom-Json
        if ($asmJson.instructions) {
            $asmText = ($asmJson.instructions | ForEach-Object { $_.instruction }) -join "`n"
            if (-not $currentActionOff -and $asmText -match 'mov rax,\[rax\+([0-9a-fA-F]+)h\]') { $currentActionOff = '0x' + $Matches[1] }
            if (-not $targetLocOff -and $asmText -match 'test rax,rax\s+je[^\n]+\s+mov rax,\[rax\+([0-9a-fA-F]+)h\]') { $targetLocOff = '0x' + $Matches[1] }
        }
    }
    if (-not $destLocOff) {
        $asmJson = zword instructions-at $bid ('0x{0:x}' -f ($startAddr + 0x1f0)) --count 30 | ConvertFrom-Json
        if ($asmJson.instructions) {
            $asmText = ($asmJson.instructions | ForEach-Object { $_.instruction }) -join "`n"
            if ($asmText -match 'test al,1\s+je[^\n]+\s+mov rax,\[rdx\+([0-9a-fA-F]+)h\]') { $destLocOff = '0x' + $Matches[1] }
        }
    }
    if ($currentActionOff -and $targetLocOff -and $destLocOff) { break }
}
Add-OffsetCheck 'Actor'         'CurrentActionPtr'    'GameOffsets\Objects\Components\Actor.cs' 'CurrentActionPtr'    $currentActionOff
Add-OffsetCheck 'ActionWrapper' 'TargetLocation'      'GameOffsets\Objects\Components\Actor.cs' 'TargetLocation'      $targetLocOff
Add-OffsetCheck 'ActionWrapper' 'DestinationLocation' 'GameOffsets\Objects\Components\Actor.cs' 'DestinationLocation' $destLocOff

# 3. CurrencyExchange L2 Order Book
$mktFuncs = Find-AnchorFunc -Query 'MarketRatioPopup' -MustContainText 'Art/2DArt/UIImages/InGame/Market/MarketRatioPopup'
$cxIdA = ''; $cxIdB = ''; $cxSideA = ''; $cxSideB = ''; $cxBest = ''
foreach ($fn in $mktFuncs) {
    $code = (zword decompile $ExePath $fn.address --text) -join "`n"
    if ($code -match 'uint32_t\s+\w+\s*=\s*\*\(uint32_t\*\)\(rcx\s*\+\s*(0x[0-9a-fA-F]+)\);\s*if\s*\(\w+\s*>=\s*\*\(uint32_t\*\)\(rcx\s*\+\s*(0x[0-9a-fA-F]+)\)\)') {
        $cxIdA = $Matches[1]; $cxIdB = $Matches[2]
    }
    if ($code -match '\?\s*(0x[0-9a-fA-F]+)\s*:\s*(0x[0-9a-fA-F]+)\);\s*[\s\S]{0,160}\?\s*(0x[0-9a-fA-F]+)\s*:\s*(0x[0-9a-fA-F]+)\)') {
        $cxSideB = $Matches[1]; $cxSideA = $Matches[2]
    }
    if ($code -match '\*\(uint32_t\*\)\(rcx\s*\+\s*(0x[0-9a-fA-F]+)\)\s*=\s*\*\(uint32_t\*\)') {
        $cxBest = $Matches[1]
    }
    if ($cxIdA -and $cxSideA) { break }
}
Add-OffsetCheck 'CurrencyExchange' 'CurrencyIdA'        'GameOffsets\Objects\UiElement\CurrencyExchangeOffsets.cs' 'CurrencyIdA'        $cxIdA
Add-OffsetCheck 'CurrencyExchange' 'CurrencyIdB'        'GameOffsets\Objects\UiElement\CurrencyExchangeOffsets.cs' 'CurrencyIdB'        $cxIdB
Add-OffsetCheck 'CurrencyExchange' 'OrderBookSideA'     'GameOffsets\Objects\UiElement\CurrencyExchangeOffsets.cs' 'OrderBookSideA'     $cxSideA
Add-OffsetCheck 'CurrencyExchange' 'OrderBookSideB'     'GameOffsets\Objects\UiElement\CurrencyExchangeOffsets.cs' 'OrderBookSideB'     $cxSideB
Add-OffsetCheck 'CurrencyExchange' 'BestRatioNumerator' 'GameOffsets\Objects\UiElement\CurrencyExchangeOffsets.cs' 'BestRatioNumerator' $cxBest

# 4. CurrencyExchange Open Order Slot
$slotFuncs = Find-AnchorFunc -Query 'GGG_CurrencyExchange_Listing_BG_Completed' -MustContainText 'Art/2DArt/UIImages/InGame/ConsoleNew/CurrencyExchange/GGG_CurrencyExchange_Listing_BG_Completed'
$slotA = ''; $slotB = ''
foreach ($fn in $slotFuncs) {
    $code = (zword decompile $ExePath $fn.address --text) -join "`n"
    if ($code -match '\*\(uint32_t\*\)\(\(uint64_t\)rcx\s*\+\s*(0x[0-9a-fA-F]+)\)\s*>\s*0\s*\|\|\s*\*\(uint32_t\*\)\(rcx\s*\+\s*0x[0-9a-fA-F]+\s*/\*\s*(0x[0-9a-fA-F]+)\s+bytes\s*\*/\)\s*>\s*0') {
        $slotB = $Matches[1]; $slotA = $Matches[2]; break
    }
}
Add-OffsetCheck 'CurrencyExchangeSlot' 'ClaimableAmountA' 'GameOffsets\Objects\UiElement\CurrencyExchangeOffsets.cs' 'ClaimableAmountA' $slotA
Add-OffsetCheck 'CurrencyExchangeSlot' 'ClaimableAmountB' 'GameOffsets\Objects\UiElement\CurrencyExchangeOffsets.cs' 'ClaimableAmountB' $slotB

# 5. AtlasMapNode
$atlasFuncs = Find-AnchorFunc -Query 'AtlasMapNodeSanctifyOverlay' -MustContainText 'Art/2DArt/UIImages/InGame/AtlasScreen/AtlasMapNodeSanctifyOverlay'
$atlasStatus = ''; $atlasSanctify = ''
foreach ($fn in $atlasFuncs) {
    $code = (zword decompile $ExePath $fn.address --text) -join "`n"
    if ($code -match 'pad_0\[(0x[0-9a-fA-F]+)\];\s*uint8_t\s+field_357;\s*uint8_t\s+pad_358\[5\];\s*uint8_t\s+field_([0-9a-fA-F]+);') {
        $atlasStatus = $Matches[1]; $atlasSanctify = '0x' + $Matches[2]; break
    }
}
Add-OffsetCheck 'AtlasMapNode' 'RawStatus'    'GameHelper\RemoteObjects\States\InGameStateObjects\ImportantUiElements.cs' 'AtlasNodeStateOffset'    $atlasStatus
Add-OffsetCheck 'AtlasMapNode' 'SanctifyFlag' 'GameHelper\RemoteObjects\States\InGameStateObjects\ImportantUiElements.cs' 'AtlasNodeSanctifyOffset' $atlasSanctify

# 6. GroundEffect (resolved dynamically from string GroundEffect without hardcoded VAs)
$geJson = zword find-string $ExePath 'GroundEffect' --limit 25 | ConvertFrom-Json
$geRadius = ''; $geDisabled = ''; $geActive = ''
foreach ($s in $geJson.strings) {
    if ($s.text -ne 'GroundEffect' -or -not $s.functions) { continue }
    foreach ($fn in $s.functions) {
        $code = (zword decompile $ExePath $fn.address --text) -join "`n"
        if (-not $geRadius -and $code -match 'v6,\s*\*\(uint32_t\*\)\(v6\s*\+\s*(0x[0-9a-fA-F]+)\)\)') {
            $geRadius = $Matches[1]
        }
        if (-not $geDisabled -and $code -match 'v6\[(0x[0-9a-fA-F]+)\]\s*==\s*0\s*&&\s*v6\[(0x[0-9a-fA-F]+)\]\s*!=\s*0') {
            $geDisabled = $Matches[1]; $geActive = $Matches[2]
        }
        if ($geRadius -and $geDisabled) { break }
    }
    if ($geRadius -and $geDisabled) { break }
}
Add-OffsetCheck 'GroundEffect' 'BaseRadius' 'GameOffsets\Objects\Components\GroundEffect.cs' 'BaseRadius' $geRadius
Add-OffsetCheck 'GroundEffect' 'IsDisabled' 'GameOffsets\Objects\Components\GroundEffect.cs' 'IsDisabled' $geDisabled
Add-OffsetCheck 'GroundEffect' 'IsActive'   'GameOffsets\Objects\Components\GroundEffect.cs' 'IsActive'   $geActive

# 7. MinimapIcon
$mmFuncs = Find-AnchorFunc -Query 'MinimapIcon' -MustContainText 'MinimapIcon' -Limit 32
$mmGetAddr = ''
foreach ($fn in $mmFuncs) {
    $code = (zword decompile $ExePath $fn.address --text) -join "`n"
    if ($code -match 'rcx->field_10\s*\+\s*v3\s*\*\s*8') { $mmGetAddr = $fn.address; break }
}
$mmComplete = ''; $mmDatRow = ''; $mmHidden = ''; $mmRegistered = ''
if ($mmGetAddr) {
    $mmCallersJson = zword callers $ExePath $mmGetAddr | ConvertFrom-Json
    foreach ($caller in $mmCallersJson.callers) {
        $code = (zword decompile $ExePath $caller.address --text) -join "`n"
        if (-not $mmHidden -and $code -match 'v1->field_([0-9a-fA-F]+)\s*=\s*1;\s*if\s*\(v1->field_([0-9a-fA-F]+)\s*!=\s*0\)[\s\S]{0,120}v1->field_([0-9a-fA-F]+)\s*=\s*1;') {
            $mmHidden = '0x' + $Matches[1]; $mmRegistered = '0x' + $Matches[2]; $mmComplete = '0x' + $Matches[3]
        }
        if (-not $mmDatRow -and $code -match 'v1\s*\+\s*5\s*/\*\s*0x28\s+bytes\s*\*/' -and $code -match 'v1\[([0-9]+)\]\s*=\s*v4;') {
            $mmDatRow = '0x{0:x}' -f ([int]$Matches[1] * 8)
        }
        if ($mmComplete -and $mmDatRow -and $mmHidden -and $mmRegistered) { break }
    }
}
Add-OffsetCheck 'MinimapIcon' 'IsCompleteFlag' 'GameOffsets\Objects\Components\MinimapIcon.cs' 'IsCompleteFlag'       $mmComplete
Add-OffsetCheck 'MinimapIcon' 'DatRowPtr'      'GameOffsets\Objects\Components\MinimapIcon.cs' 'MinimapIconDatRowPtr' $mmDatRow
Add-OffsetCheck 'MinimapIcon' 'IsHidden'       'GameOffsets\Objects\Components\MinimapIcon.cs' 'IsHidden'             $mmHidden
Add-OffsetCheck 'MinimapIcon' 'IsRegistered'   'GameOffsets\Objects\Components\MinimapIcon.cs' 'IsRegistered'         $mmRegistered

# 8. Shrine
$shrineFuncs = Find-AnchorFunc -Query 'FlaskFountainPopupBase' -MustContainText 'Art/2DArt/UIImages/InGame/Royale/FlaskFountainPopupBase'
$shrineRow = ''; $shrineFile = ''
foreach ($fn in $shrineFuncs) {
    $code = (zword decompile $ExePath $fn.address --text) -join "`n"
    if ($code -match '"Shrine"' -and $code -match '\w+->field_([0-9a-fA-F]+);\s*struct\s+\w+\s*\*\w+\s*=\s*\w+->field_([0-9a-fA-F]+);') {
        $shrineRow = '0x' + $Matches[1]; $shrineFile = '0x' + $Matches[2]; break
    }
}
Add-OffsetCheck 'Shrine' 'ShrineDatRowPtr'  'GameOffsets\Objects\Components\Shrine.cs' 'ShrineDatRowPtr'  $shrineRow
Add-OffsetCheck 'Shrine' 'ShrineDatFilePtr' 'GameOffsets\Objects\Components\Shrine.cs' 'ShrineDatFilePtr' $shrineFile

# 9. Sockets
$sockFuncs = Find-AnchorFunc -Query 'ReservationErrorCompanionLimitReached1' -MustContainText 'ReservationErrorCompanionLimitReached1'
$sockGetAddr = ''; $sockItems = ''; $sockGroups = ''; $sockTypes = ''
foreach ($fn in $sockFuncs) {
    $code = (zword decompile $ExePath $fn.address --text) -join "`n"
    if (-not $sockItems -and $code -match '\*\s*8\s*\+\s*(0x[0-9a-fA-F]+)\)') { $sockItems = $Matches[1] }
    if (-not $sockGetAddr -and $code -match 'uint64_t\s+(\w+)\s*=\s*(sub_[0-9a-fA-F]+)\([^)]+\)[\s\S]{0,160}\(uint32_t\)(sub_[0-9a-fA-F]+)\(\1\)') {
        $sockGetAddr = $Matches[2] -replace '^sub_', '0x'
        $countAddr = $Matches[3] -replace '^sub_', '0x'
        $countCode = (zword decompile $ExePath $countAddr --text) -join "`n"
        if ($countCode -match 'uint64_t\s+\w+\s*=\s*\w+->field_([0-9a-fA-F]+);') { $sockGroups = '0x' + $Matches[1] }
    }
}
if ($sockGetAddr) {
    $sockCallersJson = zword callers $ExePath $sockGetAddr | ConvertFrom-Json
    foreach ($caller in $sockCallersJson.callers) {
        $cCode = (zword decompile $ExePath $caller.address --text) -join "`n"
        if ($cCode -match '\*\s*4\s*\+\s*(0x[0-9a-fA-F]+)\)\s*==\s*4') { $sockTypes = $Matches[1]; break }
    }
}
Add-OffsetCheck 'Sockets' 'SocketTypes'   'GameOffsets\Objects\Components\Sockets.cs' 'SocketType0'   $sockTypes
Add-OffsetCheck 'Sockets' 'SocketedItems' 'GameOffsets\Objects\Components\Sockets.cs' 'SocketedItem0' $sockItems
Add-OffsetCheck 'Sockets' 'SocketGroups'  'GameOffsets\Objects\Components\Sockets.cs' 'SocketGroups'  $sockGroups

# 10. AreaTransition
$atFuncs = Find-AnchorFunc -Query 'AreaTransition' -MustContainText 'AreaTransition' -Limit 32
$atAreaId = ''; $atType = ''; $atRow = ''
foreach ($fn in $atFuncs) {
    $code = (zword decompile $ExePath $fn.address --text) -join "`n"
    if ($code -match 'Data/Balance/WorldAreas\.dat' -and $code -match 'uint8_t\s+pad_0\[0x[0-9a-fA-F]+\];\s*uint16_t\s+field_([0-9a-fA-F]+);\s*uint8_t\s+pad_[0-9a-fA-F]+\[2\];\s*uint8_t\s+field_([0-9a-fA-F]+);') {
        $atAreaId = '0x' + $Matches[1]; $atType = '0x' + $Matches[2]; break
    }
}
$vaalFuncs = Find-AnchorFunc -Query 'VaalSideArea' -MustContainText 'VaalSideArea'
foreach ($fn in $vaalFuncs) {
    $code = (zword decompile $ExePath $fn.address --text) -join "`n"
    if ($code -match 'rcx\s*\+\s*[0-9]+\s*/\*\s*(0x[0-9a-fA-F]+)\s+bytes\s*\*/\);\s*if\s*\(\w+\s*==\s*0\)\s*return') {
        $atRow = $Matches[1]; break
    }
}
Add-OffsetCheck 'AreaTransition' 'WorldAreaId'        'GameOffsets\Objects\Components\AreaTransition.cs' 'WorldAreaId'        $atAreaId
Add-OffsetCheck 'AreaTransition' 'TransitionType'     'GameOffsets\Objects\Components\AreaTransition.cs' 'TransitionType'     $atType
Add-OffsetCheck 'AreaTransition' 'WorldAreaDatRowPtr' 'GameOffsets\Objects\Components\AreaTransition.cs' 'WorldAreaDatRowPtr' $atRow

# 11. Item-Filter Native Getters
$ilvlOff = ''; $tierOff = ''; $fracOff = ''; $qualOff = ''
$ilvlAddr = Get-FilterGetterAddr -Name 'ItemLevel'
if ($ilvlAddr) {
    $code = (zword decompile $ExePath $ilvlAddr --text) -join "`n"
    if ($code -match 'uint32_t\*\)\(v1\s*\+\s*(0x[0-9a-fA-F]+)\)') { $ilvlOff = $Matches[1] }
}
$tierAddr = Get-FilterGetterAddr -Name 'UnidentifiedItemTier'
if ($tierAddr) {
    $code = (zword decompile $ExePath $tierAddr --text) -join "`n"
    if ($code -match 'uint32_t\*\)\(v1\s*\+\s*(0x[0-9a-fA-F]+)\)') { $tierOff = $Matches[1] }
}
$fracAddr = Get-FilterGetterAddr -Name 'FracturedItem'
if ($fracAddr) {
    $code = (zword decompile $ExePath $fracAddr --text) -join "`n"
    if ($code -match 'uint8_t\s+pad_0\[(0x[0-9a-fA-F]+)\];\s*uint8_t\s+field_([0-9a-fA-F]+);') { $fracOff = '0x' + $Matches[2] }
}
$qualAddr = Get-FilterGetterAddr -Name 'Quality'
if ($qualAddr) {
    $code = (zword decompile $ExePath $qualAddr --text) -join "`n"
    if ($code -match 'uint8_t\s+pad_10\[8\];\s*uint32_t\s+field_([0-9a-fA-F]+);') { $qualOff = '0x' + $Matches[1] }
}
$filterTable = Get-FilterTableGetters -AnchorName 'FracturedItem'
$corrOff = ''; $idOff = ''; $mirOff = ''
if ($filterTable.ContainsKey('Corrupted')) {
    $code = (zword decompile $ExePath $filterTable['Corrupted'] --text) -join "`n"
    if ($code -match '\+\s*(0x[0-9a-fA-F]+)\)\s*&\s*1') { $corrOff = $Matches[1] }
}
if ($filterTable.ContainsKey('Identified')) {
    $code = (zword decompile $ExePath $filterTable['Identified'] --text) -join "`n"
    if ($code -match 'uint8_t\s+pad_0\[(0x[0-9a-fA-F]+)\];\s*uint8_t\s+field_([0-9a-fA-F]+);') { $idOff = '0x' + $Matches[2] }
}
if ($filterTable.ContainsKey('Mirrored')) {
    $code = (zword decompile $ExePath $filterTable['Mirrored'] --text) -join "`n"
    if ($code -match 'uint8_t\*\)\(v1\s*\+\s*(0x[0-9a-fA-F]+)\)') { $mirOff = $Matches[1] }
}
Add-OffsetCheck 'Base'    'CorruptedFlags'       'GameOffsets\Objects\Components\Base.cs'                          'CorruptedFlags'       $corrOff
Add-OffsetCheck 'Mods'    'IsIdentified'         'GameOffsets\Objects\Components\ModsAndObjectMagicProperties.cs' 'IsIdentified'         $idOff
Add-OffsetCheck 'Mods'    'IsMirrored'           'GameOffsets\Objects\Components\ModsAndObjectMagicProperties.cs' 'IsMirrored'           $mirOff
Add-OffsetCheck 'Mods'    'FracturedModCount'    'GameOffsets\Objects\Components\ModsAndObjectMagicProperties.cs' 'FracturedModCount'    $fracOff
Add-OffsetCheck 'Mods'    'ItemLevel'            'GameOffsets\Objects\Components\ModsAndObjectMagicProperties.cs' 'ItemLevel'            $ilvlOff
Add-OffsetCheck 'Mods'    'UnidentifiedItemTier' 'GameOffsets\Objects\Components\ModsAndObjectMagicProperties.cs' 'UnidentifiedItemTier' $tierOff
Add-OffsetCheck 'Quality' 'ItemQuality'          'GameOffsets\Objects\Components\Quality.cs'                        'ItemQuality'          $qualOff

# 12. PlayerGold (dynamic via GEAL::GetCurrentGoldAmount vtable)
$goldGameRef = ''; $goldEcon = ''; $goldOff = ''
$goldCode = Resolve-GealLambdaInner -ExactName "GEAL::``anonymous-namespace'::GetCurrentGoldAmount"
if ($goldCode -match 'v6\s*\+\s*0x[0-9a-fA-F]+\s*/\*\s*(0x[0-9a-fA-F]+)\s+bytes\s*\*/') { $goldGameRef = $Matches[1] }
if ($goldCode -match 'v7\[(0x[0-9a-fA-F]+)\]\s*\+\s*(0x[0-9a-fA-F]+)\)') {
    $goldEcon = '0x{0:x}' -f ([Convert]::ToInt32($Matches[1], 16) * 8)
    $goldOff = $Matches[2]
}
Add-OffsetCheck 'PlayerGold' 'GameRefPtr' 'GameOffsets\Objects\Components\Player.cs' 'GameRefPtrOffset' $goldGameRef
Add-OffsetCheck 'PlayerGold' 'EconomyPtr' 'GameOffsets\Objects\Components\Player.cs' 'EconomyPtrOffset' $goldEcon
Add-OffsetCheck 'PlayerGold' 'GoldOffset' 'GameOffsets\Objects\Components\Player.cs' 'GoldOffset'       $goldOff

# 13. ActionWrapper Skill & Active Flags (dynamic via callers of GetComponent<Actor>)
$awSkillPtr = ''; $awSkillId = ''; $awStateFlags = ''; $awActionFlags = ''
if ($actorGetAddr) {
    $awCallersJson = zword callers $ExePath $actorGetAddr | ConvertFrom-Json
    foreach ($caller in $awCallersJson.callers) {
        $awCode = (zword decompile $ExePath $caller.address --text) -join "`n"
        if ($awCode -match '0x8ae1' -and $awCode -match 'uint8_t\s+pad_0\[(0x[0-9a-fA-F]+)\];\s*uint64_t\s+field_([0-9a-fA-F]+);\s*uint8_t\s+pad_[0-9a-fA-F]+\[0x[0-9a-fA-F]+\];\s*uint16_t\s+field_([0-9a-fA-F]+);') {
            $awSkillPtr = '0x' + $Matches[2]
            $awSkillId = '0x' + $Matches[3]
            if ($awCode -match 'uint8_t\s+pad_258\[0x[0-9a-fA-F]+\];\s*uint8_t\s+field_([0-9a-fA-F]+);') {
                $awStateFlags = '0x' + $Matches[1]
            }
            if ($awCode -match 'uint16_t\s+field_[0-9a-fA-F]+;\s*uint8_t\s+pad_[0-9a-fA-F]+\[0x[0-9a-fA-F]+\];\s*uint8_t\s+field_([0-9a-fA-F]+);') {
                $awActionFlags = '0x' + $Matches[1]
            }
            break
        }
    }
}
Add-OffsetCheck 'Actor'         'ActionStateFlags' 'GameOffsets\Objects\Components\Actor.cs' 'ActionStateFlags' $awStateFlags
Add-OffsetCheck 'ActionWrapper' 'ActiveSkillPtr'   'GameOffsets\Objects\Components\Actor.cs' 'ActiveSkillPtr'   $awSkillPtr
Add-OffsetCheck 'ActionWrapper' 'ActionSkillId'    'GameOffsets\Objects\Components\Actor.cs' 'ActionSkillId'    $awSkillId
Add-OffsetCheck 'ActionWrapper' 'ActionFlags'      'GameOffsets\Objects\Components\Actor.cs' 'ActionFlags'      $awActionFlags

# 14. Chest
$chestRow = ''
$chestFuncs = Find-AnchorFunc -Query 'TutorialSupportGemChest' -MustContainText 'Metadata/Chests/TutorialSupportGemChest'
foreach ($fn in $chestFuncs) {
    $code = (zword decompile $ExePath $fn.address --text) -join "`n"
    if ($code -match 'if\s*\(v6\[([0-9]+)\]\s*!=\s*v11\)') {
        $chestRow = '0x{0:x}' -f ([int]$Matches[1] * 8); break
    }
}
Add-OffsetCheck 'Chest' 'ChestDatRowPtr' 'GameOffsets\Objects\Components\Chest.cs' 'ChestDatRowPtr' $chestRow

# 15. Positioned (dynamic via GEAL::GetObjectSize & GEAL::GetOrientation vtables)
$posSizeOff = ''; $posRotOff = ''
$posSizeCode = Resolve-GealLambdaInner -ExactName "GEAL::``anonymous-namespace'::GetObjectSize"
if ($posSizeCode -match '\+\s*0x98\)\s*\+\s*(0x[0-9a-fA-F]+)\)') { $posSizeOff = $Matches[1] }
$posRotCode = Resolve-GealLambdaInner -ExactName "GEAL::``anonymous-namespace'::GetOrientation"
if ($posRotCode -match '\+\s*0x98\)\s*\+\s*(0x[0-9a-fA-F]+)\)') { $posRotOff = $Matches[1] }
Add-OffsetCheck 'Positioned' 'EntitySize' 'GameOffsets\Objects\Components\Positioned.cs' 'EntitySize' $posSizeOff
Add-OffsetCheck 'Positioned' 'Rotation'   'GameOffsets\Objects\Components\Positioned.cs' 'Rotation'   $posRotOff

Write-Host ""
$results | Select-Object Group, Field, Expected, Found, Status | Format-Table -AutoSize | Out-String | Write-Host

$drifted = @($results | Where-Object { $_.Status -ne 'PASS' })
if ($drifted.Count -gt 0) {
    if ($AutoFix) {
        $patched = 0
        $unfixed = 0
        foreach ($row in $drifted) {
            if ($row.Found -match '^0x[0-9a-fA-F]+$') {
                $changed = Set-GameOffsetInFile -RelPath $row.RelPath -Field $row.SourceField -NewHex $row.Found
                if ($changed) {
                    $patched++
                    Write-Host "AUTO-FIXED: $($row.Group).$($row.Field) $($row.Expected) -> $($row.Found) ($($row.RelPath))" -ForegroundColor Yellow
                }
            }
            else {
                $unfixed++
                Write-Host "CANNOT AUTO-FIX (NOT_FOUND): $($row.Group).$($row.Field) ($($row.RelPath))" -ForegroundColor Red
            }
        }

        if ($Rebuild -and $patched -gt 0) {
            Write-Host "Rebuilding GameOverlay.sln (Release)..." -ForegroundColor Cyan
            $sln = Join-Path $RepoRoot 'GameOverlay.sln'
            & dotnet build $sln -c Release --nologo
            if ($LASTEXITCODE -ne 0) {
                Write-Host "FAILED: Rebuild after AutoFix returned exit code $LASTEXITCODE." -ForegroundColor Red
                exit $LASTEXITCODE
            }
        }

        if ($unfixed -gt 0) {
            Write-Host "FAILED: $unfixed offset(s) could not be resolved automatically." -ForegroundColor Red
            exit 1
        }

        Write-Host "AUTO-FIX COMPLETE: patched $patched offset(s) cleanly." -ForegroundColor Green
        exit 0
    }

    Write-Host "FAILED: $($drifted.Count) offset(s) drifted or not found." -ForegroundColor Red
    exit 1
}

if ($Rebuild) {
    Write-Host "All offsets already PASS; running requested Release build..." -ForegroundColor Cyan
    $sln = Join-Path $RepoRoot 'GameOverlay.sln'
    & dotnet build $sln -c Release --nologo
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}

Write-Host "ALL $($results.Count) OFFSETS PASSED." -ForegroundColor Green
exit 0

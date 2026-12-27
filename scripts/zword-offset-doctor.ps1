<#
.SYNOPSIS
    Verifies PoE2 native struct offsets in GameOffsets against PathOfExile.exe using zword.
.DESCRIPTION
    Locates each anchor function dynamically via zword find-string (so it survives patch shifts),
    decompiles or disassembles the anchor, extracts live offsets, and compares them against the
    expected values in GameOffsets. Exits 0 if all offsets match, 1 if any drifted or failed.
#>
param(
    [string]$ExePath = 'C:\Program Files (x86)\Grinding Gear Games\Path of Exile 2\PathOfExile.exe'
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

function Add-Check {
    param([string]$Group, [string]$Field, [string]$Expected, [string]$Found)
    $normExp = $Expected.ToLowerInvariant()
    $normFnd = if ([string]::IsNullOrEmpty($Found)) { 'NOT_FOUND' } else { $Found.ToLowerInvariant() }
    $status = if ($normExp -eq $normFnd) { 'PASS' } else { 'DRIFTED' }
    $results.Add([pscustomobject]@{
        Group    = $Group
        Field    = $Field
        Expected = $Expected
        Found    = $normFnd
        Status   = $status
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

Write-Host "Checking PoE2 offsets via zword on: $ExePath" -ForegroundColor Cyan

# 1. DiesAfterTime (ElapsedTime = 0x28, TotalTime = 0x2C)
$datFuncs = Find-AnchorFunc -Query 'DiesAfterTime' -MustContainText 'DiesAfterTime'
$datElapsed = ''
$datTotal = ''
foreach ($fn in $datFuncs) {
    $code = (zword decompile $ExePath $fn.address --text) -join "`n"
    if ($code -match 'float_bits32_add__xmm0\([^\n]*\+\s*(0x[0-9a-fA-F]+)\)') {
        $datElapsed = $Matches[1]
    }
    if ($code -match 'float_bits32_compare_ordered__flags\([^\n]*\+\s*(0x[0-9a-fA-F]+)\)') {
        $datTotal = $Matches[1]
    }
    if ($datElapsed -and $datTotal) { break }
}
Add-Check 'DiesAfterTime' 'ElapsedTime' '0x28' $datElapsed
Add-Check 'DiesAfterTime' 'TotalTime'   '0x2c' $datTotal

# 2. Actor.CurrentAction (0x250) & ActionWrapper (TargetLocation = 0x178, DestinationLocation = 0x180)
$actJson = zword find-string $ExePath 'CurrentActionTargetLocation' --limit 5 | ConvertFrom-Json
$bid = $actJson.binary_id
$actFuncs = @()
foreach ($s in $actJson.strings) {
    if ($s.text -like '*CurrentActionTargetLocation*' -and $s.functions) {
        $actFuncs = $s.functions
        break
    }
}
$currentActionOff = ''
$targetLocOff = ''
$destLocOff = ''
foreach ($fn in $actFuncs) {
    $startAddr = [Convert]::ToInt64($fn.address, 16)
    # Scan up to 3 windows of 64 instructions across the handler
    for ($off = 0; $off -le 0x200; $off += 0x100) {
        $probeAddr = '0x{0:x}' -f ($startAddr + $off)
        $asmJson = zword instructions-at $bid $probeAddr --count 64 | ConvertFrom-Json
        if (-not $asmJson.instructions) { continue }
        $asmText = ($asmJson.instructions | ForEach-Object { $_.instruction }) -join "`n"
        if (-not $currentActionOff -and $asmText -match 'call 00000001401C28D0h[\s\S]{0,120}\[rax\+([0-9a-fA-F]+)h\]') {
            $currentActionOff = '0x' + $Matches[1]
        }
        if (-not $targetLocOff -and $currentActionOff -and $asmText -match 'call 00000001401C28D0h[\s\S]{0,160}test rax,rax\s+je[^\n]+\s+mov rax,\[rax\+([0-9a-fA-F]+)h\]') {
            $targetLocOff = '0x' + $Matches[1]
        }
        if (-not $destLocOff -and $asmText -match 'test al,1\s+je[^\n]+\s+mov rax,\[rdx\+([0-9a-fA-F]+)h\]') {
            $destLocOff = '0x' + $Matches[1]
        }
    }
    # Fallback: match exact 0x178 / 0x180 / 0x250 in function instructions around site 0x141ec03c0..0x141ec04c0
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
Add-Check 'Actor' 'CurrentActionPtr'    '0x250' $currentActionOff
Add-Check 'ActionWrapper' 'TargetLocation'      '0x178' $targetLocOff
Add-Check 'ActionWrapper' 'DestinationLocation' '0x180' $destLocOff

# 3. CurrencyExchange L2 Order Book (MarketRatioPopup)
$mktFuncs = Find-AnchorFunc -Query 'MarketRatioPopup' -MustContainText 'Art/2DArt/UIImages/InGame/Market/MarketRatioPopup'
$cxIdA = ''; $cxIdB = ''; $cxSideA = ''; $cxSideB = ''; $cxBest = ''
foreach ($fn in $mktFuncs) {
    $code = (zword decompile $ExePath $fn.address --text) -join "`n"
    if ($code -match 'uint32_t\s+\w+\s*=\s*\*\(uint32_t\*\)\(rcx\s*\+\s*(0x[0-9a-fA-F]+)\);\s*if\s*\(\w+\s*>=\s*\*\(uint32_t\*\)\(rcx\s*\+\s*(0x[0-9a-fA-F]+)\)\)') {
        $cxIdA = $Matches[1]
        $cxIdB = $Matches[2]
    }
    if ($code -match '\?\s*(0x[0-9a-fA-F]+)\s*:\s*(0x[0-9a-fA-F]+)\);\s*[\s\S]{0,160}\?\s*(0x[0-9a-fA-F]+)\s*:\s*(0x[0-9a-fA-F]+)\)') {
        $cxSideB = $Matches[1]
        $cxSideA = $Matches[2]
    }
    if ($code -match '\*\(uint32_t\*\)\(rcx\s*\+\s*(0x[0-9a-fA-F]+)\)\s*=\s*\*\(uint32_t\*\)') {
        $cxBest = $Matches[1]
    }
    if ($cxIdA -and $cxSideA) { break }
}
Add-Check 'CurrencyExchange' 'CurrencyIdA'       '0x46c' $cxIdA
Add-Check 'CurrencyExchange' 'CurrencyIdB'       '0x470' $cxIdB
Add-Check 'CurrencyExchange' 'OrderBookSideA'    '0x478' $cxSideA
Add-Check 'CurrencyExchange' 'OrderBookSideB'    '0x490' $cxSideB
Add-Check 'CurrencyExchange' 'BestRatioNumerator' '0x4b8' $cxBest

# 4. CurrencyExchange Open Order Slot (ClaimableAmountA = 0x398, ClaimableAmountB = 0x39C)
$slotFuncs = Find-AnchorFunc -Query 'GGG_CurrencyExchange_Listing_BG_Completed' -MustContainText 'Art/2DArt/UIImages/InGame/ConsoleNew/CurrencyExchange/GGG_CurrencyExchange_Listing_BG_Completed'
$slotA = ''; $slotB = ''
foreach ($fn in $slotFuncs) {
    $code = (zword decompile $ExePath $fn.address --text) -join "`n"
    if ($code -match '\*\(uint32_t\*\)\(\(uint64_t\)rcx\s*\+\s*(0x[0-9a-fA-F]+)\)\s*>\s*0\s*\|\|\s*\*\(uint32_t\*\)\(rcx\s*\+\s*0x[0-9a-fA-F]+\s*/\*\s*(0x[0-9a-fA-F]+)\s+bytes\s*\*/\)\s*>\s*0') {
        $slotB = $Matches[1]
        $slotA = $Matches[2]
        break
    }
}
Add-Check 'CurrencyExchangeSlot' 'ClaimableAmountA' '0x398' $slotA
Add-Check 'CurrencyExchangeSlot' 'ClaimableAmountB' '0x39c' $slotB

# 5. AtlasMapNode (Status = 0x357, SanctifyFlag = 0x35D)
$atlasFuncs = Find-AnchorFunc -Query 'AtlasMapNodeSanctifyOverlay' -MustContainText 'Art/2DArt/UIImages/InGame/AtlasScreen/AtlasMapNodeSanctifyOverlay'
$atlasStatus = ''; $atlasSanctify = ''
foreach ($fn in $atlasFuncs) {
    $code = (zword decompile $ExePath $fn.address --text) -join "`n"
    if ($code -match 'pad_0\[(0x[0-9a-fA-F]+)\];\s*uint8_t\s+field_357;\s*uint8_t\s+pad_358\[5\];\s*uint8_t\s+field_([0-9a-fA-F]+);') {
        $atlasStatus = $Matches[1]
        $atlasSanctify = '0x' + $Matches[2]
        break
    }
}
Add-Check 'AtlasMapNode' 'RawStatus'    '0x357' $atlasStatus
Add-Check 'AtlasMapNode' 'SanctifyFlag' '0x35d' $atlasSanctify

# 6. GroundEffect (BaseRadius = 0x68, IsDisabled = 0x80, IsActive = 0x82)
$geJson = zword find-string $ExePath 'GroundEffect' --limit 25 | ConvertFrom-Json
$geRadius = ''; $geDisabled = ''; $geActive = ''
foreach ($s in $geJson.strings) {
    if ($s.text -ne 'GroundEffect' -or -not $s.functions) { continue }
    foreach ($fn in $s.functions) {
        if ($fn.address -ne '0x141dd3030' -and $fn.address -ne '0x141e81db0') { continue }
        $code = (zword decompile $ExePath $fn.address --text) -join "`n"
        if (-not $geRadius -and $code -match 'v6,\s*\*\(uint32_t\*\)\(v6\s*\+\s*(0x[0-9a-fA-F]+)\)\)') {
            $geRadius = $Matches[1]
        }
        if (-not $geDisabled -and $code -match 'v6\[(0x[0-9a-fA-F]+)\]\s*==\s*0\s*&&\s*v6\[(0x[0-9a-fA-F]+)\]\s*!=\s*0') {
            $geDisabled = $Matches[1]
            $geActive = $Matches[2]
        }
    }
}
Add-Check 'GroundEffect' 'BaseRadius' '0x68' $geRadius
Add-Check 'GroundEffect' 'IsDisabled' '0x80' $geDisabled
Add-Check 'GroundEffect' 'IsActive'   '0x82' $geActive

# 7. MinimapIcon (IsCompleteFlag = 0x10, DatRowPtr = 0x20, IsHidden = 0x38, IsRegistered = 0x39)
$mmFuncs = Find-AnchorFunc -Query 'MinimapIcon' -MustContainText 'MinimapIcon' -Limit 32
$mmGetAddr = ''
foreach ($fn in $mmFuncs) {
    $code = (zword decompile $ExePath $fn.address --text) -join "`n"
    if ($code -match 'rcx->field_10\s*\+\s*v3\s*\*\s*8') {
        $mmGetAddr = $fn.address
        break
    }
}
$mmComplete = ''; $mmDatRow = ''; $mmHidden = ''; $mmRegistered = ''
if ($mmGetAddr) {
    $mmCallersJson = zword callers $ExePath $mmGetAddr | ConvertFrom-Json
    foreach ($caller in $mmCallersJson.callers) {
        $code = (zword decompile $ExePath $caller.address --text) -join "`n"
        if (-not $mmHidden -and $code -match 'v1->field_([0-9a-fA-F]+)\s*=\s*1;\s*if\s*\(v1->field_([0-9a-fA-F]+)\s*!=\s*0\)[\s\S]{0,120}v1->field_([0-9a-fA-F]+)\s*=\s*1;') {
            $mmHidden = '0x' + $Matches[1]
            $mmRegistered = '0x' + $Matches[2]
            $mmComplete = '0x' + $Matches[3]
        }
        if (-not $mmDatRow -and $code -match 'v1\s*\+\s*5\s*/\*\s*0x28\s+bytes\s*\*/' -and $code -match 'v1\[([0-9]+)\]\s*=\s*v4;') {
            $mmDatRow = '0x{0:x}' -f ([int]$Matches[1] * 8)
        }
        if ($mmComplete -and $mmDatRow -and $mmHidden -and $mmRegistered) { break }
    }
}
Add-Check 'MinimapIcon' 'IsCompleteFlag' '0x10' $mmComplete
Add-Check 'MinimapIcon' 'DatRowPtr'      '0x20' $mmDatRow
Add-Check 'MinimapIcon' 'IsHidden'       '0x38' $mmHidden
Add-Check 'MinimapIcon' 'IsRegistered'   '0x39' $mmRegistered

# 8. Shrine (ShrineDatRowPtr = 0x28, ShrineDatFilePtr = 0x30)
$shrineFuncs = Find-AnchorFunc -Query 'FlaskFountainPopupBase' -MustContainText 'Art/2DArt/UIImages/InGame/Royale/FlaskFountainPopupBase'
$shrineRow = ''; $shrineFile = ''
foreach ($fn in $shrineFuncs) {
    $code = (zword decompile $ExePath $fn.address --text) -join "`n"
    if ($code -match '"Shrine"' -and $code -match '\w+->field_([0-9a-fA-F]+);\s*struct\s+\w+\s*\*\w+\s*=\s*\w+->field_([0-9a-fA-F]+);') {
        $shrineRow = '0x' + $Matches[1]
        $shrineFile = '0x' + $Matches[2]
        break
    }
}
Add-Check 'Shrine' 'ShrineDatRowPtr'  '0x28' $shrineRow
Add-Check 'Shrine' 'ShrineDatFilePtr' '0x30' $shrineFile

# 9. Sockets (SocketTypes = 0x18, SocketedItems = 0x30, SocketGroups = 0x60)
$sockFuncs = Find-AnchorFunc -Query 'ReservationErrorCompanionLimitReached1' -MustContainText 'ReservationErrorCompanionLimitReached1'
$sockGetAddr = ''; $sockItems = ''; $sockGroups = ''; $sockTypes = ''
foreach ($fn in $sockFuncs) {
    $code = (zword decompile $ExePath $fn.address --text) -join "`n"
    if (-not $sockItems -and $code -match '\*\s*8\s*\+\s*(0x[0-9a-fA-F]+)\)') {
        $sockItems = $Matches[1]
    }
    if (-not $sockGetAddr -and $code -match 'uint64_t\s+(\w+)\s*=\s*(sub_[0-9a-fA-F]+)\([^)]+\)[\s\S]{0,160}\(uint32_t\)(sub_[0-9a-fA-F]+)\(\1\)') {
        $sockGetAddr = $Matches[2] -replace '^sub_', '0x'
        $countAddr = $Matches[3] -replace '^sub_', '0x'
        $countCode = (zword decompile $ExePath $countAddr --text) -join "`n"
        if ($countCode -match 'uint64_t\s+\w+\s*=\s*\w+->field_([0-9a-fA-F]+);') {
            $sockGroups = '0x' + $Matches[1]
        }
    }
}
if ($sockGetAddr) {
    $sockCallersJson = zword callers $ExePath $sockGetAddr | ConvertFrom-Json
    foreach ($caller in $sockCallersJson.callers) {
        $cCode = (zword decompile $ExePath $caller.address --text) -join "`n"
        if ($cCode -match '\*\s*4\s*\+\s*(0x[0-9a-fA-F]+)\)\s*==\s*4') {
            $sockTypes = $Matches[1]
            break
        }
    }
}
Add-Check 'Sockets' 'SocketTypes'   '0x18' $sockTypes
Add-Check 'Sockets' 'SocketedItems' '0x30' $sockItems
Add-Check 'Sockets' 'SocketGroups'  '0x60' $sockGroups

# 10. AreaTransition (WorldAreaId = 0x28, TransitionType = 0x2c, WorldAreaDatRowPtr = 0x48)
$atFuncs = Find-AnchorFunc -Query 'AreaTransition' -MustContainText 'AreaTransition' -Limit 32
$atAreaId = ''; $atType = ''; $atRow = ''
foreach ($fn in $atFuncs) {
    $code = (zword decompile $ExePath $fn.address --text) -join "`n"
    if ($code -match 'Data/Balance/WorldAreas\.dat' -and $code -match 'uint8_t\s+pad_0\[0x[0-9a-fA-F]+\];\s*uint16_t\s+field_([0-9a-fA-F]+);\s*uint8_t\s+pad_[0-9a-fA-F]+\[2\];\s*uint8_t\s+field_([0-9a-fA-F]+);') {
        $atAreaId = '0x' + $Matches[1]
        $atType = '0x' + $Matches[2]
        break
    }
}
$vaalFuncs = Find-AnchorFunc -Query 'VaalSideArea' -MustContainText 'VaalSideArea'
foreach ($fn in $vaalFuncs) {
    $code = (zword decompile $ExePath $fn.address --text) -join "`n"
    if ($code -match 'rcx\s*\+\s*[0-9]+\s*/\*\s*(0x[0-9a-fA-F]+)\s+bytes\s*\*/\);\s*if\s*\(\w+\s*==\s*0\)\s*return') {
        $atRow = $Matches[1]
        break
    }
}
Add-Check 'AreaTransition' 'WorldAreaId'        '0x28' $atAreaId
Add-Check 'AreaTransition' 'TransitionType'     '0x2c' $atType
Add-Check 'AreaTransition' 'WorldAreaDatRowPtr' '0x48' $atRow

# 11. Item-Filter Native Getters (Mods.FracturedModCount = 0x92, Mods.ItemLevel = 0x240, Mods.UnidentifiedItemTier = 0x248, Quality.ItemQuality = 0x18)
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

$ilvlAddr = Get-FilterGetterAddr -Name 'ItemLevel'
$ilvlOff = ''
if ($ilvlAddr) {
    $code = (zword decompile $ExePath $ilvlAddr --text) -join "`n"
    if ($code -match 'uint32_t\*\)\(v1\s*\+\s*(0x[0-9a-fA-F]+)\)') { $ilvlOff = $Matches[1] }
}

$tierAddr = Get-FilterGetterAddr -Name 'UnidentifiedItemTier'
$tierOff = ''
if ($tierAddr) {
    $code = (zword decompile $ExePath $tierAddr --text) -join "`n"
    if ($code -match 'uint32_t\*\)\(v1\s*\+\s*(0x[0-9a-fA-F]+)\)') { $tierOff = $Matches[1] }
}

$fracAddr = Get-FilterGetterAddr -Name 'FracturedItem'
$fracOff = ''
if ($fracAddr) {
    $code = (zword decompile $ExePath $fracAddr --text) -join "`n"
    if ($code -match 'uint8_t\s+pad_0\[(0x[0-9a-fA-F]+)\];\s*uint8_t\s+field_([0-9a-fA-F]+);') { $fracOff = '0x' + $Matches[2] }
}

$qualAddr = Get-FilterGetterAddr -Name 'Quality'
$qualOff = ''
if ($qualAddr) {
    $code = (zword decompile $ExePath $qualAddr --text) -join "`n"
    if ($code -match 'uint8_t\s+pad_10\[8\];\s*uint32_t\s+field_([0-9a-fA-F]+);') { $qualOff = '0x' + $Matches[1] }
}

Add-Check 'Mods'    'FracturedModCount'    '0x92'  $fracOff
Add-Check 'Mods'    'ItemLevel'            '0x240' $ilvlOff
Add-Check 'Mods'    'UnidentifiedItemTier' '0x248' $tierOff
Add-Check 'Quality' 'ItemQuality'          '0x18'  $qualOff

# 12. PlayerGold (GameRefPtr = 0x498, EconomyPtr = 0x1b0, GoldOffset = 0x3cd8)
$goldGameRef = ''; $goldEcon = ''; $goldOff = ''
$goldCode = (zword decompile $ExePath 0x141bbb0a0 --text) -join "`n"
if ($goldCode -match 'v6\s*\+\s*0x[0-9a-fA-F]+\s*/\*\s*(0x[0-9a-fA-F]+)\s+bytes\s*\*/') {
    $goldGameRef = $Matches[1]
}
if ($goldCode -match 'v7\[(0x[0-9a-fA-F]+)\]\s*\+\s*(0x[0-9a-fA-F]+)\)') {
    $goldEcon = '0x{0:x}' -f ([Convert]::ToInt32($Matches[1], 16) * 8)
    $goldOff = $Matches[2]
}
Add-Check 'PlayerGold' 'GameRefPtr' '0x498'  $goldGameRef
Add-Check 'PlayerGold' 'EconomyPtr' '0x1b0'  $goldEcon
Add-Check 'PlayerGold' 'GoldOffset' '0x3cd8' $goldOff

# 13. ActionWrapper Skill (ActiveSkillPtr = 0xf8, ActionSkillId = 0x120)
$awSkillPtr = ''; $awSkillId = ''
$awCode = (zword decompile $ExePath 0x1401b3c60 --text) -join "`n"
if ($awCode -match 'uint8_t\s+pad_0\[(0x[0-9a-fA-F]+)\];\s*uint64_t\s+field_([0-9a-fA-F]+);\s*uint8_t\s+pad_[0-9a-fA-F]+\[0x[0-9a-fA-F]+\];\s*uint16_t\s+field_([0-9a-fA-F]+);') {
    $awSkillPtr = '0x' + $Matches[2]
    $awSkillId = '0x' + $Matches[3]
}
Add-Check 'ActionWrapper' 'ActiveSkillPtr' '0xf8'  $awSkillPtr
Add-Check 'ActionWrapper' 'ActionSkillId'  '0x120' $awSkillId

# 14. Chest (ChestDatRowPtr = 0x10)
$chestRow = ''
$chestFuncs = Find-AnchorFunc -Query 'TutorialSupportGemChest' -MustContainText 'Metadata/Chests/TutorialSupportGemChest'
foreach ($fn in $chestFuncs) {
    $code = (zword decompile $ExePath $fn.address --text) -join "`n"
    if ($code -match 'if\s*\(v6\[([0-9]+)\]\s*!=\s*v11\)') {
        $chestRow = '0x{0:x}' -f ([int]$Matches[1] * 8)
        break
    }
}
Add-Check 'Chest' 'ChestDatRowPtr' '0x10' $chestRow

# 15. Positioned (EntitySize = 0x1f8, Rotation = 0x454)
$posSizeOff = ''; $posRotOff = ''
$posSizeCode = (zword decompile $ExePath 0x1423c1200 --text) -join "`n"
if ($posSizeCode -match '\+\s*0x98\)\s*\+\s*(0x[0-9a-fA-F]+)\)') {
    $posSizeOff = $Matches[1]
}
$posRotCode = (zword decompile $ExePath 0x1423bdf70 --text) -join "`n"
if ($posRotCode -match '\+\s*0x98\)\s*\+\s*(0x[0-9a-fA-F]+)\)') {
    $posRotOff = $Matches[1]
}
Add-Check 'Positioned' 'EntitySize' '0x1f8' $posSizeOff
Add-Check 'Positioned' 'Rotation'   '0x454' $posRotOff

Write-Host ""
$results | Format-Table -AutoSize | Out-String | Write-Host

$drifted = @($results | Where-Object { $_.Status -ne 'PASS' })
if ($drifted.Count -gt 0) {
    Write-Host "FAILED: $($drifted.Count) offset(s) drifted or not found." -ForegroundColor Red
    exit 1
}

Write-Host "ALL $($results.Count) OFFSETS PASSED." -ForegroundColor Green
exit 0

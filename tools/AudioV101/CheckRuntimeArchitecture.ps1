param(
    [Parameter(Mandatory = $true)]
    [string]$Runtime
)

# Read-only distribution gate. A PE32 header alone does not make a managed EXE
# x86: an IL-only EXE also needs COMIMAGE_FLAGS_32BITREQUIRED. The portable
# runtime includes x86 native/managed dependencies and must not start as x64.
$ErrorActionPreference = 'Stop'

function Assert-Range([byte[]]$Bytes, [long]$Offset, [long]$Size) {
    if ($Offset -lt 0 -or $Size -lt 0 -or $Offset -gt $Bytes.LongLength - $Size) {
        throw "Truncated or invalid PE range: offset=$Offset size=$Size"
    }
}

function Read-U16([byte[]]$Bytes, [long]$Offset) {
    Assert-Range $Bytes $Offset 2
    return [BitConverter]::ToUInt16($Bytes, [int]$Offset)
}

function Read-U32([byte[]]$Bytes, [long]$Offset) {
    Assert-Range $Bytes $Offset 4
    return [BitConverter]::ToUInt32($Bytes, [int]$Offset)
}

function Get-PeArchitecture([string]$Path) {
    [byte[]]$bytes = [IO.File]::ReadAllBytes($Path)
    if ((Read-U16 $bytes 0) -ne 0x5A4D) { throw 'Missing MZ signature' }
    [long]$pe = Read-U32 $bytes 0x3C
    if ((Read-U32 $bytes $pe) -ne 0x4550) { throw 'Missing PE signature' }
    $machine = Read-U16 $bytes ($pe + 4)
    $sectionCount = Read-U16 $bytes ($pe + 6)
    $optionalSize = Read-U16 $bytes ($pe + 20)
    [long]$optional = $pe + 24
    Assert-Range $bytes $optional $optionalSize
    $magic = Read-U16 $bytes $optional
    if ($magic -eq 0x10B) {
        $peKind = 'PE32'
        $directoryOffset = 96
        $directoryCountOffset = 92
    } elseif ($magic -eq 0x20B) {
        $peKind = 'PE32+'
        $directoryOffset = 112
        $directoryCountOffset = 108
    } else { throw ('Unknown optional-header magic 0x{0:X}' -f $magic) }
    if ($optionalSize -lt $directoryOffset) { throw 'Truncated optional header' }
    $directoryCount = Read-U32 $bytes ($optional + $directoryCountOffset)
    [long]$clrRva = 0
    [long]$clrSize = 0
    if ($directoryCount -gt 14) {
        if ($optionalSize -lt $directoryOffset + 15 * 8) { throw 'Truncated CLR directory' }
        $clrRva = Read-U32 $bytes ($optional + $directoryOffset + 14 * 8)
        $clrSize = Read-U32 $bytes ($optional + $directoryOffset + 14 * 8 + 4)
    }
    $managed = $clrRva -ne 0
    [uint32]$flags = 0
    if ($managed) {
        if ($clrSize -lt 20) { throw 'Truncated CLR header' }
        [long]$sectionTable = $optional + $optionalSize
        Assert-Range $bytes $sectionTable (40L * $sectionCount)
        [long]$clrOffset = -1
        for ($i = 0; $i -lt $sectionCount; $i++) {
            [long]$section = $sectionTable + 40L * $i
            [long]$virtualSize = Read-U32 $bytes ($section + 8)
            [long]$virtualAddress = Read-U32 $bytes ($section + 12)
            [long]$rawSize = Read-U32 $bytes ($section + 16)
            [long]$rawOffset = Read-U32 $bytes ($section + 20)
            [long]$extent = [Math]::Max($virtualSize, $rawSize)
            if ($clrRva -ge $virtualAddress -and $clrRva -lt $virtualAddress + $extent) {
                [long]$delta = $clrRva - $virtualAddress
                if ($delta + 20 -gt $rawSize) { throw 'CLR header is outside section raw data' }
                $clrOffset = $rawOffset + $delta
                break
            }
        }
        if ($clrOffset -lt 0) { throw 'CLR RVA does not map to a PE section' }
        Assert-Range $bytes $clrOffset 20
        if ((Read-U32 $bytes $clrOffset) -lt 20) { throw 'Invalid CLR header size' }
        $flags = Read-U32 $bytes ($clrOffset + 16)
    } elseif ($clrSize -ne 0) { throw 'CLR size is nonzero with no CLR RVA' }
    return [pscustomobject]@{
        Machine = $machine
        PE = $peKind
        Managed = $managed
        Flags = $flags
        IlOnly = (($flags -band 1) -ne 0)
        Required32 = (($flags -band 2) -ne 0)
        Preferred32 = (($flags -band 0x20000) -ne 0)
    }
}

$runtimeRoot = [IO.Path]::GetFullPath($Runtime).TrimEnd('\', '/')
if (-not (Test-Path -LiteralPath $runtimeRoot -PathType Container)) {
    throw "Runtime not found: $runtimeRoot"
}
$problems = New-Object 'System.Collections.Generic.List[string]'
$entryPoints = @('ZXMAK2.exe', 'Test.exe')
foreach ($entryPoint in $entryPoints) {
    if (-not (Test-Path -LiteralPath (Join-Path $runtimeRoot $entryPoint) -PathType Leaf)) {
        $problems.Add("Required entry point is missing: $entryPoint")
    }
}
$binaries = @(Get-ChildItem -LiteralPath $runtimeRoot -File -Recurse -Force |
    Where-Object { $_.Extension -in @('.exe', '.dll') } | Sort-Object FullName)
$managedCount = 0
$nativeCount = 0
foreach ($binary in $binaries) {
    $relative = $binary.FullName.Substring($runtimeRoot.Length + 1)
    try {
        $pe = Get-PeArchitecture $binary.FullName
        if ($pe.Managed) { $managedCount++ } else { $nativeCount++ }
        Write-Output ('{0}: {1} machine=0x{2:X4} managed={3} flags=0x{4:X} ILONLY={5} 32BITREQ={6} 32BITPREF={7}' -f
            $relative, $pe.PE, $pe.Machine, $pe.Managed, $pe.Flags,
            [int]$pe.IlOnly, [int]$pe.Required32, [int]$pe.Preferred32)
        if ($pe.Machine -ne 0x14C -or $pe.PE -ne 'PE32') {
            $problems.Add("Incompatible with x86 runtime: $relative ($($pe.PE), machine=$($pe.Machine))")
        }
        if ($relative -in $entryPoints -and
            (-not $pe.Managed -or -not $pe.IlOnly -or -not $pe.Required32)) {
            $problems.Add("Entry point must be IL-only x86 with 32BITREQUIRED: $relative")
        }
        # 32BITPREFERRED is an EXE hint, not a supported library configuration.
        if ($binary.Extension -eq '.dll' -and $pe.Preferred32) {
            $problems.Add("Unsupported 32BITPREFERRED flag on DLL: $relative")
        }
    } catch {
        $problems.Add("Cannot verify $relative : $($_.Exception.Message)")
    }
}
if ($problems.Count -ne 0) {
    foreach ($problem in $problems) { Write-Output "FAIL: $problem" }
    throw "Runtime architecture gate failed: $($problems.Count) problem(s)."
}
Write-Output "PASS runtime architecture: $($binaries.Count) PE binaries ($managedCount managed, $nativeCount native); both entry points require x86. Non-PE resource files were not treated as binaries."

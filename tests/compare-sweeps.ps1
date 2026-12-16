# Explicit short benchmark. No files are saved and no system settings are changed.
param(
    [string]$Exe = "$PSScriptRoot\..\src\MemCore\bin\MemCore.exe",
    [ValidateRange(1,16)][int]$Threads = 1
)
$ErrorActionPreference = 'Stop'
$series = @{ Fixed = @(); Adaptive = @() }
function Get-SweepMedian([double[]]$Values) {
    $sorted = @($Values | Sort-Object)
    $middle = [int][Math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2) { return $sorted[$middle] }
    return ($sorted[$middle-1] + $sorted[$middle]) / 2
}

foreach ($mode in 'Fixed','Adaptive','Adaptive','Fixed','Fixed','Adaptive') {
    $flag = if ($mode -eq 'Adaptive') { '--adaptive' } else { '--fixed' }
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $output = & $Exe --sweep 1 --threads $Threads $flag
    $ms = $watch.ElapsedMilliseconds
    $suffix = if ($mode -eq 'Adaptive') { ' 12' } else { ' 0' }
    if ($LASTEXITCODE -or $output.Count -ne 11 -or $output[-1] -ne 'done' -or
        $output[0] -notlike "sweep * $Threads 5$suffix") {
        throw "Incomplete $mode sweep. Check available processors and memory."
    }
    $rates = foreach ($i in 1..9) {
        $p = $output[$i] -split ' '
        if ($p[0] -ne 'point' -or [int]$p[1] -ne (4 -shl ($i-1)) -or
            $p.Count -ne 12) { throw 'Unexpected point' }
        # The same QPC frequency cancels from each relative spread.
        [double]$p[3] / $p[2]
        [double]$p[4] / $p[5]
        [double]$p[9] / $p[6]
        [double]$p[10] / $p[7]
    }
    $series[$mode] += [pscustomobject]@{ Rates = $rates; Ms = $ms }
}

foreach ($mode in 'Fixed','Adaptive') {
    $runs = $series[$mode]
    $spread = foreach ($i in 0..35) {
        $values = @($runs | ForEach-Object { $_.Rates[$i] } | Sort-Object)
        100 * ($values[2] - $values[0]) / $values[1]
    }
    [pscustomobject]@{
        Mode = $mode
        Threads = $Threads
        MedianMs = Get-SweepMedian $runs.Ms
        MedianSpreadPercent = [Math]::Round((Get-SweepMedian $spread), 2)
        Over20Of36 = @($spread | Where-Object { $_ -gt 20 }).Count
    }
}

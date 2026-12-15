param([string]$Exe = "$PSScriptRoot\..\src\MemCore\bin\MemCore.exe", [switch]$Smoke)
$ErrorActionPreference='Stop'
function Test-MemCoreCommand([string[]]$Arguments, [int]$Code, [string]$Expected) {
    $result = & $Exe @Arguments
    if ($LASTEXITCODE -ne $Code -or $result -notlike $Expected) {
        throw "Unexpected MemCore result $LASTEXITCODE $result"
    }
    Write-Output "OK $Arguments"
}
Test-MemCoreCommand @('--self-test') 0 'self-test ok'
Test-MemCoreCommand @('--mib','513','--passes','1') 4 'MemCore *'
Test-MemCoreCommand @('--mib','1','--passes','0') 4 'MemCore *'
Test-MemCoreCommand @('--mib','1','--passes','21') 4 'MemCore *'
Test-MemCoreCommand @('--mib','-1','--passes','1') 4 'MemCore *'
Test-MemCoreCommand @('--mib','auto','--passes','1','--threads','0') 4 'MemCore *'
Test-MemCoreCommand @('--mib','1','--passes','1','--threads','17') 4 'MemCore *'
$mutex = [Threading.Mutex]::new($false,'Local\TM5Studio.Engine')
try {
    Test-MemCoreCommand @('--mib','1','--passes','1') 3 'busy'
    Test-MemCoreCommand @('--mib','auto','--passes','1','--threads','2') 3 'busy'
} finally { $mutex.Dispose() }
if ($Smoke) {
    foreach ($threads in 1,3,16) {
        $lines = & $Exe --mib 1 --passes 2 --threads $threads
        if ($LASTEXITCODE -or $lines[0] -notmatch "^config (AVX2|SSE2) 1 $threads$" -or
            $lines[-1] -ne 'passed' -or @($lines -like 'speed *').Count -ne 10) {
            throw "Unexpected session for $threads threads"
        }
        $steps = @($lines -like 'progress *')
        if ($steps.Count -ne 20) { throw 'Incomplete session' }
        for ($i=0; $i -lt 20; $i++) {
            $expected = 'progress {0} {1} {2} {3}' -f (($i+1)*5),([math]::Floor($i/10)+1),([math]::Floor($i/2)%5),($i%2)
            if ($steps[$i] -ne $expected) { throw "Expected $expected" }
        }
        Write-Output "OK $($lines[0]) two passes"
    }
}

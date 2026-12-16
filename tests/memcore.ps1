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
Test-MemCoreCommand @('--sweep','0') 4 'MemCore *'
Test-MemCoreCommand @('--sweep','1','--threads','1','--unknown') 4 'MemCore *'
Test-MemCoreCommand @('--sweep','1','--threads','0','--adaptive') 4 'MemCore *'
Test-MemCoreCommand @('--sweep','1','--threads','0') 4 'MemCore *'
Test-MemCoreCommand @('--sweep','1','--threads','17') 4 'MemCore *'
Test-MemCoreCommand @('--sweep','1','--passes','2') 4 'MemCore *'
Test-MemCoreCommand @('--sweep','512') 4 'MemCore *'
Test-MemCoreCommand @('--sweep','1','extra') 4 'MemCore *'
Test-MemCoreCommand @('--mib','2147483648','--passes','1') 4 'MemCore *'
Test-MemCoreCommand @('--mib','1','--passes','0') 4 'MemCore *'
Test-MemCoreCommand @('--mib','1','--passes','21') 4 'MemCore *'
Test-MemCoreCommand @('--mib','-1','--passes','1') 4 'MemCore *'
Test-MemCoreCommand @('--mib','auto','--passes','1','--threads','0') 4 'MemCore *'
Test-MemCoreCommand @('--mib','1','--passes','1','--threads','17') 4 'MemCore *'
$mutex = [Threading.Mutex]::new($false,'Local\TM5Studio.Engine')
try {
    Test-MemCoreCommand @('--mib','1','--passes','1') 3 'busy'
    Test-MemCoreCommand @('--sweep','1') 3 'busy'
    Test-MemCoreCommand @('--mib','8192','--passes','1') 3 'busy'
    Test-MemCoreCommand @('--mib','auto','--passes','1','--threads','2') 3 'busy'
} finally { $mutex.Dispose() }
if ($Smoke) {
    $sweep = & $Exe --sweep 1
    if ($LASTEXITCODE -or $sweep[0] -notlike 'sweep *' -or $sweep[-1] -ne 'done' -or
        @($sweep -like 'point *').Count -ne 9) { throw 'Incomplete memory sweep' }
    Write-Output 'OK memory sweep'
    $adaptive = & $Exe --sweep 1 --threads 1 --adaptive
    if ($LASTEXITCODE -or $adaptive[0] -notlike 'sweep * 1 5 12' -or $adaptive[-1] -ne 'done' -or
        @($adaptive -like 'point *').Count -ne 9) { throw 'Incomplete adaptive sweep' }
    Write-Output 'OK adaptive sweep'
    foreach ($threads in 1,3,16) {
        $lines = & $Exe --mib 1 --passes 2 --threads $threads
        if ($LASTEXITCODE -or $lines[0] -notmatch "^config (AVX2|SSE2) 1 $threads$" -or
            $lines[-1] -ne 'passed' -or @($lines -like 'speed *').Count -ne 18) {
            throw "Unexpected session for $threads threads"
        }
        $steps = @($lines -like 'progress *')
        $metrics = @($lines -like 'metric *')
        if ($metrics.Count -ne 18) { throw 'Incomplete metrics' }
        for ($m=0; $m -lt $metrics.Count; $m++) {
            $v = $metrics[$m].Split(' ')
            if ($v.Count -ne 7 -or [int]$v[1] -ne (1+[math]::Floor($m/9)) -or
                [int]$v[2] -ne ($m%9) -or [long]$v[4] -le 0 -or [long]$v[5] -le 0 -or
                [long]$v[6] -le 0 -or [long]$v[3] -lt ([long]$v[4]+[long]$v[5])) {
                throw 'Invalid algorithm timing'
            }
        }
        $counts = @(2,2,2,2,2,2,6,4,3)
        if ($steps.Count -ne 50) { throw 'Incomplete session' }
        $i = 0
        foreach ($pass in 1,2) {
            for ($k=0; $k -lt $counts.Count; $k++) {
                for ($phase=0; $phase -lt $counts[$k]; $phase++) {
                    $expected = "progress $(($i+1)*2) $pass $k $phase"
                    if ($steps[$i] -ne $expected) { throw "Expected $expected" }
                    $i++
                }
            }
        }
        Write-Output "OK $($lines[0]) two passes"
    }
}

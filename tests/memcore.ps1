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
Test-MemCoreCommand @('--mib','1','--passes','2','--threads','1','--renew','--map') 4 'MemCore *'
Test-MemCoreCommand @('--mib','1','--passes','4','--threads','1','--renew','--stop-after','2') 4 'MemCore *'
foreach ($invalid in '0','3','6','-1','abc') {
    Test-MemCoreCommand @('--mib','1','--passes','4','--threads','1','--awe','--stop-after',$invalid) 4 'MemCore *'
}
Test-MemCoreCommand @('--mib','auto','--passes','1','--threads','1','--awe') 4 'MemCore *'
Test-MemCoreCommand @('--mib','1025','--passes','1','--threads','1','--awe') 4 'MemCore *'
Test-MemCoreCommand @('--mib','1','--passes','1','--threads','1','--awe-renew') 4 'MemCore *'
Test-MemCoreCommand @('--mib','1','--passes','1','--threads','3','--renew') 4 'MemCore *'
Test-MemCoreCommand @('--mib','1','--passes','2','--threads','3','--unknown') 4 'MemCore *'
Test-MemCoreCommand @('--mib','1','--passes','21') 4 'MemCore *'
Test-MemCoreCommand @('--mib','-1','--passes','1') 4 'MemCore *'
Test-MemCoreCommand @('--mib','auto','--passes','1','--threads','0') 4 'MemCore *'
Test-MemCoreCommand @('--mib','1','--passes','1','--threads','17') 4 'MemCore *'
$mutex = [Threading.Mutex]::new($false,'Local\TM5Studio.Engine')
try {
    Test-MemCoreCommand @('--mib','1','--passes','1') 3 'busy'
    Test-MemCoreCommand @('--sweep','1') 3 'busy'
    Test-MemCoreCommand @('--diagnose') 3 'busy'
    foreach ($size in '512','1024') {
        Test-MemCoreCommand @('--mib',$size,'--passes','20','--threads','2','--awe-renew','--map') 3 'busy'
    }
    Test-MemCoreCommand @('--mib','8192','--passes','1') 3 'busy'
    Test-MemCoreCommand @('--mib','auto','--passes','1','--threads','2') 3 'busy'
} finally { $mutex.Dispose() }
Test-MemCoreCommand @('--diagnose','--mib','1') 4 'MemCore *'
foreach ($bad in '0','1001','-1','abc') {
    Test-MemCoreCommand @('--mib','1','--passes','1','--threads','1','--report','--max-errors',$bad) 4 'MemCore *'
}
Test-MemCoreCommand @('--mib','1','--passes','continuous','--threads','1','--renew') 4 'MemCore *'
Test-MemCoreCommand @('--mib','1','--passes','1','--threads','1','--report','--recheck') 4 'MemCore *'
foreach ($bad in '0 10 1','262144 10 1','4096 5 1','4096 10 0','32768 10 1') {
    Test-MemCoreCommand (@('--mib','1','--passes','1','--threads','1','--report','--plan') + $bad.Split(' ')) 4 'MemCore *'
}
if ($Smoke) {
    $all = @(& $Exe --diagnose-all)
    if ($LASTEXITCODE -or $all.Count -ne 20 -or $all[-1] -ne 'complete') { throw 'Extended detection failed' }
    $trials = ($all[1..18] | ForEach-Object { [int]$_.Split(' ')[2] } | Measure-Object -Sum).Sum
    if ($trials -ne 150) { throw 'Wrong trial count' }
    'OK 150 synthetic cases'
    $custom = @(& $Exe --mib 1 --passes 2 --threads 3 --renew --max-errors 10 --trace --plan 124928 10 777)
    if ($LASTEXITCODE -or $custom[-1] -ne 'passed' -or @($custom -like 'progress *').Count -ne 102 -or
        @($custom -like 'timing *').Count -ne 102 -or @($custom -like 'metric *').Count -ne 10) {
        throw 'Extended plan with renewal failed'
    }
    'OK extended plan with renewal'
    $renewed = & $Exe --mib 1 --passes 3 --threads 3 --renew --max-errors 1000 --recheck
    $changes = @($renewed -match '^(buffer|released) ')
    if ($LASTEXITCODE -or $renewed[-1] -ne 'passed' -or $changes.Count -ne 5 -or
        @($renewed -like 'progress *').Count -ne 93 -or @($renewed -like 'metric *').Count -ne 33) {
        throw 'Incomplete buffer rotation'
    }
    foreach ($pass in 1..3) {
        if ($changes[2*$pass-2] -notmatch "^buffer $pass 1 (\d+)$" -or [int]$Matches[1] -lt 512 -or
            ($pass -lt 3 -and $changes[2*$pass-1] -ne "released $pass")) { throw 'Buffer sequence' }
    }
    Write-Output 'OK three allocations, two intermediate releases'
    $cases = & $Exe --diagnose
    if ($LASTEXITCODE -or $cases.Count -ne 13 -or $cases[0] -notmatch '^clean (AVX2|SSE2)$' -or
        $cases[-1] -ne 'complete') { throw 'Incomplete diagnostic' }
    $expectedCases = @(3,3,3,3,3,3,15,9,6,9,3)
    for ($i=0; $i -lt $expectedCases.Count; $i++) {
        $n = $expectedCases[$i]
        if ($cases[$i+1] -ne "detected $i $n $n") { throw "Detection failure $i" }
    }
    Write-Output 'OK 60 synthetic cases'
    $sweep = & $Exe --sweep 1
    if ($LASTEXITCODE -or $sweep[0] -notlike 'sweep *' -or $sweep[-1] -ne 'done' -or
        @($sweep -like 'point *').Count -ne 9) { throw 'Incomplete memory sweep' }
    Write-Output 'OK memory sweep'
    $adaptive = & $Exe --sweep 1 --threads 1 --adaptive
    if ($LASTEXITCODE -or $adaptive[0] -notlike 'sweep * 1 5 12' -or $adaptive[-1] -ne 'done' -or
        @($adaptive -like 'point *').Count -ne 9) { throw 'Incomplete adaptive sweep' }
    Write-Output 'OK adaptive sweep'
    foreach ($threads in 1,3,16) {
        $lines = @(& $Exe --mib 1 --passes 2 --threads $threads)
        $exitCode = $LASTEXITCODE
        $speedCount = @($lines -like 'speed *').Count
        if ($exitCode -or $lines.Count -eq 0 -or $lines[0] -notmatch "^config (AVX2|SSE2) 1 $threads$" -or
            $lines[-1] -ne 'passed' -or $speedCount -ne 22) {
            $reply = if ($lines.Count) { "first='$($lines[0])' last='$($lines[-1])'" } else { 'no output' }
            throw "Unexpected session for $threads threads, exit=$exitCode speed=$speedCount/22 $reply"
        }
        $steps = @($lines -like 'progress *')
        $metrics = @($lines -like 'metric *')
        if ($metrics.Count -ne 22) { throw 'Incomplete metrics' }
        for ($m=0; $m -lt $metrics.Count; $m++) {
            $v = $metrics[$m].Split(' ')
            if ($v.Count -ne 7 -or [int]$v[1] -ne (1+[math]::Floor($m/11)) -or
                [int]$v[2] -ne ($m%11) -or [long]$v[4] -le 0 -or [long]$v[5] -le 0 -or
                [long]$v[6] -le 0 -or [long]$v[3] -lt ([long]$v[4]+[long]$v[5])) {
                throw 'Invalid algorithm timing'
            }
        }
        $counts = @(2,2,2,2,2,2,6,4,3,4,2)
        if ($steps.Count -ne 62) { throw 'Incomplete session' }
        $i = 0
        foreach ($pass in 1,2) {
            for ($k=0; $k -lt $counts.Count; $k++) {
                for ($phase=0; $phase -lt $counts[$k]; $phase++) {
                    $expected = "progress $([math]::Floor(($i+1)*100/62)) $pass $k $phase"
                    if ($steps[$i] -ne $expected) { throw "Expected $expected" }
                    $i++
                }
            }
        }
        Write-Output "OK $($lines[0]) two passes"
    }
}

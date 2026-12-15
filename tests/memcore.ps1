param([string]$Exe = "$PSScriptRoot\..\src\MemCore\bin\MemCore.exe")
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
$mutex = [Threading.Mutex]::new($false,'Local\TM5Studio.Engine')
try {
    Test-MemCoreCommand @('--mib','1','--passes','1') 3 'busy'
} finally { $mutex.Dispose() }

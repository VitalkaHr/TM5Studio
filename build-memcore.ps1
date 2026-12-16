$ErrorActionPreference='Stop'
if ((& g++ -dumpmachine) -ne 'x86_64-w64-mingw32') { throw 'Expected MinGW-w64 x64 g++' }
$out=Join-Path $PSScriptRoot 'src\MemCore\bin'
New-Item -ItemType Directory -Force $out | Out-Null
& g++ -std=c++20 -O2 -Wall -Wextra -Werror -fno-builtin -fno-exceptions -fno-rtti -fno-stack-protector -nostdlib -s `
    '-Wl,--entry,mainCRTStartup,--subsystem,console,--no-insert-timestamp' `
    "$PSScriptRoot\src\MemCore\main.cpp" -o "$out\MemCore.exe" -lkernel32 -lshell32 -ladvapi32
if ($LASTEXITCODE) { throw 'MemCore build failed' }
& "$out\MemCore.exe" --self-test
if ($LASTEXITCODE) { throw 'MemCore self-test failed' }

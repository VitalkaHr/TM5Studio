$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot 'bin\AweSimulation.exe'
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null
& g++ -std=c++20 -O2 -Wall -Wextra -Werror -static "$PSScriptRoot\AweSimulation.cpp" -o $out -ladvapi32
if ($LASTEXITCODE) { throw 'AWE simulation build failed' }
& $out
if ($LASTEXITCODE) { throw 'AWE simulation failed' }

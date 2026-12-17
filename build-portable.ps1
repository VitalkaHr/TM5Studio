param([string]$Dotnet='dotnet',[switch]$Personal,[switch]$Versioned)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
& "$PSScriptRoot\prepare-libs.ps1"
& "$PSScriptRoot\build-memcore.ps1" | Out-Host
$flavor=if($Personal){'Personal'}else{'Portable'}
$name="TM5Studio-MemCore-$flavor"
if($Versioned){
    [xml]$props=Get-Content 'Directory.Build.props' -Raw
    $version=$props.Project.PropertyGroup.Version
    if($version -notmatch '^\d+\.\d+\.\d+(\.\d+)?(-alpha\.\d+(\.\d+)?)?$'){throw 'Invalid project version'}
    $name="TM5Studio-$version-win-x64-$flavor"
}
$target=Join-Path $PSScriptRoot "release\$name"
& $Dotnet publish src/TM5Studio.App -c Release -r win-x64 --self-contained true -o $target -p:PublishSingleFile=false -p:DebugType=None
if($LASTEXITCODE){throw 'Publish failed'}
if(!(Test-Path "$target\MemCore.exe")){throw 'Missing MemCore'}
New-Item -Type File -Path "$target\portable.flag" -Force | Out-Null
Copy-Item THIRD_PARTY.md,README.md -Destination $target
Copy-Item licenses -Destination $target -Recurse -Force
New-Item -ItemType Directory -Force "$target\docs" | Out-Null
Copy-Item docs/dashboard.png,docs/diagnostics.png,docs/memcore.png,docs/memory-map.png,docs/error-analysis.png,docs/plan-builder.png -Destination "$target\docs"
if(!(Test-Path "$target\coreclr.dll") -or !(Test-Path "$target\LibreHardwareMonitorLib.dll")){throw 'Missing portable dependencies'}
if($Personal){
    $source=Join-Path $PSScriptRoot 'research\v0.13.1\original'
    $files=Get-Content 'src\TM5Studio.Engine\inventory.json' -Raw | ConvertFrom-Json
    New-Item -ItemType Directory -Force "$target\TM5\bin" | Out-Null
    foreach($f in $files.psobject.Properties){
        $path=Join-Path $source $f.Name
        if((Get-FileHash -LiteralPath $path).Hash -ne $f.Value){throw "Unexpected file: $path"}
        $dest=Join-Path "$target\TM5" $f.Name
        if(Test-Path -LiteralPath $dest){
            if((Get-FileHash -LiteralPath $dest).Hash -ne $f.Value){throw "Existing file changed: $dest"}
        } else {Copy-Item -LiteralPath $path -Destination $dest}
    }
}
Write-Output $target

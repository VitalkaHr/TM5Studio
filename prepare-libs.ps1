$ErrorActionPreference='Stop'
$root=Join-Path $PSScriptRoot 'vendor'
$archive=Join-Path $root 'LibreHardwareMonitor.NET.10.zip'
New-Item -ItemType Directory -Force $root | Out-Null
if(!(Test-Path $archive)){
    Invoke-WebRequest 'https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/releases/download/v0.9.6/LibreHardwareMonitor.NET.10.zip' -OutFile $archive
}
if((Get-FileHash $archive).Hash -ne '29739c4959b01b348fddad87664066634bcfd4f46e9bf41e4e916c318bcfdb99'){throw 'Invalid LHM archive'}
$zip=[IO.Compression.ZipFile]::OpenRead($archive)
try {
    foreach($item in @('LibreHardwareMonitorLib','BlackSharp.Core','DiskInfoToolkit','HidSharp','RAMSPDToolkit-NDD','runtimes/win/lib/net10.0/System.Management','runtimes/win/lib/net10.0/System.IO.Ports','runtimes/win-x64/lib/netstandard2.0/Mono.Posix.NETStandard','runtimes/win-x64/native/MonoPosixHelper','runtimes/win-x64/native/libMonoPosixHelper')){
        $entry=$zip.GetEntry("$item.dll")
        if(!$entry){throw "Missing $item"}
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,(Join-Path $root $entry.Name),$true)
    }
} finally {$zip.Dispose()}

# Run with Windows PowerShell 5.1 after building Ferry.
param([string]$Executable = (Join-Path $PSScriptRoot '..\Ferry.exe'))
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop') {
    throw 'Use powershell.exe (Windows PowerShell 5.1) to load the .NET Framework assembly.'
}
Add-Type -AssemblyName System.IO.Compression
$root = Split-Path -Parent $PSScriptRoot
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Executable).Path)
$flags = [Reflection.BindingFlags]'Instance,NonPublic,Public'
$pickType = $assembly.GetType('Ferry.Pick', $true)
$listType = [System.Collections.Generic.List[int]].GetGenericTypeDefinition().MakeGenericType($pickType)
$linkType = $assembly.GetType('Ferry.Link', $true)
$transferType = $assembly.GetType('Ferry.Transfer', $true)

function Assert-FerryCheck([bool]$Passed, [string]$Description) {
    if (-not $Passed) { throw "Failed check - $Description" }
    Write-Host "PASS  $Description"
}
function New-FerryPick([string]$Name) {
    $file = Join-Path $root $Name
    return $pickType.GetConstructors($flags)[0].Invoke([object[]]@([string]$file))
}
function Test-FerryMissing([string]$Url) {
    try {
        $null = $client.DownloadData($Url)
        return $false
    } catch [Net.WebException] {
        return $_.Exception.Response.StatusCode -eq [Net.HttpStatusCode]::NotFound
    }
}

# No network discovery, firewall rule changes, or Wi-Fi access point.
$link = [Activator]::CreateInstance($linkType, $true)
$linkType.GetField('IP', $flags).SetValue($link, [Net.IPAddress]::Loopback)
$linkType.GetField('Mask', $flags).SetValue($link, [Net.IPAddress]::Parse('255.0.0.0'))
$files = [Activator]::CreateInstance($listType)
$files.Add((New-FerryPick 'docs\windows.png'))
$files.Add((New-FerryPick 'README.md'))
$client = New-Object Net.WebClient
$client.Proxy = $null
$client.Encoding = [Text.Encoding]::UTF8
$server = $null
try {
    $server = [Activator]::CreateInstance($transferType, $flags, $null, @($link,$files), $null)
    $address = $transferType.GetField('Url',$flags).GetValue($server)
    Assert-FerryCheck (([uri]$address).Host -eq '127.0.0.1') 'Bound to the local test address'
    $page = $client.DownloadString($address)
    Assert-FerryCheck ($page.Contains('windows.png') -and $page.Contains('README.md')) 'Phone file list'
    Assert-FerryCheck ($client.DownloadString($address + 'phone.js').Length -gt 100) 'Embedded browser controls'
    $expected = [IO.File]::ReadAllBytes((Join-Path $root 'docs\windows.png'))
    $received = $client.DownloadData($address + 'f/0')
    Assert-FerryCheck ([Convert]::ToBase64String($expected) -ceq [Convert]::ToBase64String($received)) 'Byte-for-byte file download'
    $request = [Net.HttpWebRequest]::Create($address + 'f/0')
    $request.Proxy = $null
    $request.AddRange(0,15)
    $response = $request.GetResponse()
    try {
        Assert-FerryCheck ($response.StatusCode -eq 206 -and $response.ContentLength -eq 16) 'Partial download'
    } finally { $response.Dispose() }
    $zipData = $client.DownloadData($address + 'bundle')
    $stream = [IO.MemoryStream]::new($zipData)
    $archive = [IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Read)
    try {
        $entry = $archive.GetEntry('windows.png')
        $source = $entry.Open()
        $buffer = [IO.MemoryStream]::new()
        try {
            $source.CopyTo($buffer)
            Assert-FerryCheck ($archive.Entries.Count -eq 2 -and [Convert]::ToBase64String($expected) -ceq [Convert]::ToBase64String($buffer.ToArray())) 'Streamed ZIP contents'
        } finally { $source.Dispose(); $buffer.Dispose() }
    } finally { $archive.Dispose(); $stream.Dispose() }

    Assert-FerryCheck ($client.DownloadString($address + 'resume.js').Contains('X-Ferry-Resume')) 'Embedded resume controls'
    $peers = $transferType.GetMethod('Devices',$flags).Invoke($server,$null)
    Assert-FerryCheck ($peers.Length -eq 1) 'Local client recognized in Devices'
    $revision = ($client.DownloadString($address + 'state/0') | ConvertFrom-Json).revision
    $client.Headers['X-Ferry-Resume'] = '1'
    $client.Headers['X-Ferry-Skip'] = '1024'
    $client.Headers['X-Ferry-Version'] = [string]$revision
    $tail = $client.DownloadData($address + 'bundle')
    $client.Headers.Clear()
    $originalTail = [Convert]::ToBase64String($zipData,1024,$zipData.Length-1024)
    Assert-FerryCheck ($originalTail -ceq [Convert]::ToBase64String($tail)) 'ZIP recovery returns only missing bytes'
    $added = [Activator]::CreateInstance($listType)
    $added.Add((New-FerryPick 'CHANGELOG.md'))
    $transferType.GetMethod('AddFiles',$flags).Invoke($server,@(,$added))
    $info = $client.DownloadString($address + 'state/0') | ConvertFrom-Json
    Assert-FerryCheck ($info.count -eq 3 -and $info.list.Contains('CHANGELOG.md')) 'Live file addition at the original URL'
    $removed = $transferType.GetMethod('Remove',$flags).Invoke($server,@($files[0],$false))
    Assert-FerryCheck ($removed -and (Test-FerryMissing ($address + 'f/0'))) 'Old file link unavailable after removal'
    Assert-FerryCheck ($client.DownloadData($address+'f/2').Length -gt 0) 'Other files still available'
    Assert-FerryCheck (Test-FerryMissing (([uri]$address).GetLeftPart([UriPartial]::Authority) + '/')) 'File list requires the session link'
} finally {
    if ($null -ne $server) { $server.Dispose() }
    $client.Dispose()
}

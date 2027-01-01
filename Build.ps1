param([string]$Output = (Join-Path $PSScriptRoot "Ferry.exe"))
$ErrorActionPreference = "Stop"
$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
$compiler = & $vswhere -latest -products '*' -find 'MSBuild\**\Bin\Roslyn\csc.exe' | Select-Object -First 1
if (-not $compiler) {throw "Install Visual Studio Build Tools with the C# compiler."}
$kits = Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\UnionMetadata"
$metadata = Get-ChildItem -LiteralPath $kits -Directory | Where-Object { $_.Name -match '^10\.0\.' } |
  Sort-Object { [version]$_.Name } -Descending | ForEach-Object { Join-Path $_.FullName 'Windows.winmd' } |
  Where-Object {Test-Path -LiteralPath $_} | Select-Object -First 1
if (-not $metadata) {throw "Install the Windows 10 or 11 SDK."}
$net = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$params = @("/nologo","/noconfig","/langversion:latest","/codepage:65001","/platform:anycpu","/optimize+","/target:winexe","/deterministic+","/r:$metadata","/out:$Output")
$params += "System","System.Core","System.Web.Extensions","System.Runtime","System.Runtime.WindowsRuntime","System.Xaml","System.Xml","System.IO.Compression","System.Drawing","WPF\PresentationCore","WPF\PresentationFramework","WPF\WindowsBase" | ForEach-Object { "/r:$net\$_.dll" }
Push-Location -LiteralPath $PSScriptRoot
try {
    & $compiler @params /win32icon:Ferry.ico /win32manifest:Ferry.manifest /r:vendor\QRCoder.dll /resource:vendor\QRCoder.dll,QRCoder.dll /resource:vendor\QRCoder-LICENSE.txt,QRCoder-LICENSE.txt /resource:main.xaml,main.xaml /resource:phone.html,phone.html /resource:phone.js,phone.js /resource:resume.js,resume.js /resource:LICENSE,LICENSE Download.cs Radio.cs Network.cs Transfer.cs Main.cs
    if ($LASTEXITCODE -ne 0) { throw "C# compiler failed." }
    Get-Item -LiteralPath $Output | Select-Object FullName,Length
} finally {
    Pop-Location
}

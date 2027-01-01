# Working on Ferry

## Build

Install Visual Studio Build Tools with the Roslyn C# compiler, a Windows 10 or 11 SDK and .NET Framework 4.8 on 64-bit Windows. The build uses vswhere to locate the compiler. It picks the newest installed SDK metadata and embeds the QR library and browser assets. There is no package restore.

Open PowerShell in the repository root and run the build.

```powershell
.\Build.ps1
```

The default output is Ferry.exe. Close it before rebuilding or use an absolute path for a separate build.

```powershell
.\Build.ps1 -Output (Join-Path $PWD 'Ferry-dev.exe')
```

## Check the build

Run the local tests with Windows PowerShell 5.1. The test loads the compiled .NET Framework assembly, reads public files from this checkout and binds only to the loopback address. It does not start a Wi-Fi network.

```powershell
powershell.exe -NoProfile -File .\tests\Smoke.ps1
```

If Windows restricts scripts, use an execution policy approved for your machine. You can run a local script under RemoteSigned for one process with `powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\tests\Smoke.ps1`.

The checks cover the browser page, byte-for-byte and partial downloads, ZIP contents, live selection changes and session-only access. Test a different build with the optional `-Executable` argument.

For interface or networking changes, also try these steps with harmless sample files.

1. On a trusted LAN, select two files. Scan the code and download one. Compare its size and contents with the original.
2. Begin a large download. Pause and resume it from the phone and PC. Add a file and confirm that it appears without a new link.
3. From another phone, check that controls for other devices appear only after the Windows user enables shared controls. Cancel one download and confirm the other keeps going.
4. On compatible hardware, repeat in Direct Wi-Fi mode without a router. End sharing and confirm the temporary network stops and the old link no longer works.
5. In Resumable mode, disconnect a phone partway through a large download. Rejoin the network and use Resume in the original tab. Compare the result with the original file. Repeat with a ZIP while keeping the shared list unchanged.
6. Test window resizing, maximize, F11 and Esc. Check the QR codes at different display scales.

## Project layout

| File | Responsibility |
| --- | --- |
| Main.cs and main.xaml | Windows application, QR codes and session controls |
| Network.cs and Radio.cs | Adapter discovery, radio status and temporary Wi-Fi |
| Transfer.cs and Download.cs | Local HTTP service, selected files, ZIP streaming and transfer state |
| phone.html, phone.js and resume.js | Phone browser interface and status updates |
| Build.ps1 and tests/Smoke.ps1 | Offline build and loopback tests |
| vendor/ | QRCoder binary and its original MIT notice |

## Dependency

The binary in `vendor/QRCoder.dll` comes from `lib/net40/QRCoder.dll` in the [QRCoder 1.6.0 NuGet package](https://www.nuget.org/packages/QRCoder/1.6.0). Its SHA-256 is `5AE2792C76262943A4E34140BBD64B2AA7D9ED5C5822680C00D9EAA322412680`. Keep the upstream license with the library.

## Reporting issues

Include the Windows version, phone browser, connection mode and reproduction steps. Remove private filenames, links, QR codes, IP addresses and passwords. See [SECURITY.md](SECURITY.md) for sensitive reports.

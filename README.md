# Ferry

**Send files from Windows to an iPhone or Android phone, even without a router or internet access.** Drop files into Ferry, scan a QR code and download them in your phone’s browser. The phone needs no extra app or account.

<table>
  <tr>
    <td width="72%" valign="middle"><img src="docs/windows.png" alt="Ferry on Windows with a file drop area and Direct Wi-Fi selected"></td>
    <td width="28%" valign="middle"><img src="docs/phone.png" alt="The phone page showing download progress, speed, Pause and Cancel"></td>
  </tr>
</table>

## Get Ferry

On this project’s GitHub page, go to **Releases**, open the latest release and choose **Ferry.exe** under **Assets**. Save it somewhere permanent and double-click it. The executable is portable and unsigned. You can also [build it from source](#build-from-source).

- **PC** — Windows 10 or 11 with .NET Framework 4.8. Direct Wi-Fi requires a wireless adapter and driver that can act as a Wi-Fi Direct group owner.
- **Phone** — A QR scanner and a browser such as Safari or Chrome. Enable JavaScript for live updates and transfer controls.
- **Direction** — Windows sends the selected files. Phones can download them but cannot upload files or browse other folders.

## Choose a connection

| | Direct Wi-Fi | Same network |
| --- | --- | --- |
| Best for | No router available | Both devices already use a trusted router |
| PC connection | Wi-Fi adapter creates a temporary network | Wi-Fi or Ethernet |
| Phone connection | Join the temporary Ferry network | Stay on the router’s Wi-Fi |
| QR codes | Two, one to join and one to download | One to download |

### Direct Wi-Fi

1. Switch Wi-Fi on for both devices. Leave **Mobile hotspot** off in Windows.
2. Drag files into Ferry or click **Choose files**. Select **Direct Wi-Fi** and click **Start sharing**.
3. Scan the first code on the phone. Join the Ferry network and stay connected if the phone reports **No Internet**. You can also enter the network name and password shown on the PC.
4. Click **Show files code** on the PC. Scan the second code and open the link in the phone browser.
5. Tap a file or **Download all as ZIP**. Keep Ferry open and the PC awake until the browser finishes. Click **Stop sharing** to close the link and the temporary network.

### Same network

Connect both devices to the same trusted router. Choose files, select **Same network**, pick the PC adapter connected to that router and click **Start sharing**. Scan the files code on the phone. The devices must be able to reach each other on the same private IPv4 subnet.

> **Keep the QR codes private.** Anyone on the local subnet with the files link can download everything you add to that session. Ferry uses local HTTP without end-to-end encryption. Use a network you trust. [How access works](SECURITY.md)

## Share with several phones

Start sharing once. Each phone joins the same network and scans the same files code. Under **Devices**, click **Invite another device** to bring back the connection code. In Direct Wi-Fi mode, click **Show files code** again once the new phone has joined. No existing download needs to stop.

The **Devices** tab shows local addresses, transfer rates and active download counts. Pause, resume or cancel all transfers for one phone without affecting the others. Devices share the same file list and network bandwidth. Ferry accepts up to 12 simultaneous downloads. Your Wi-Fi adapter or router may allow fewer connections.

## Recover an interrupted download

**Resumable** is the default on supported browsers. It keeps received data on the phone and requests the remaining bytes from the PC.

1. Keep Ferry running on the PC. Reconnect the phone to the same network and return to the original browser tab.
2. Tap **Resume** on the interrupted transfer. You can also request a resume from **Transfers** on Windows if the original tab is reachable.
3. If your browser does not save the completed file automatically, tap **Save file**. Tap **Done** once the file is saved.

A same-tab reload can recover saved blocks when the browser allows local storage. Leave the tab open for best results. Recovery requires the original session and file. If you change the file list, start a new ZIP. Canceling or discarding a download clears its recovery data.

**Direct** uses the browser’s normal download manager. It is useful for very large files or when phone storage is limited. In this mode, resume support depends on the browser. Both download modes work with either network option.

<details>
<summary>See the recovery screen</summary>
<p><img src="docs/resume.png" width="320" alt="Resume and Discard buttons after a connection failure"></p>
</details>

## While you share

| Task | How to do it |
| --- | --- |
| Resize the app | Drag a window edge or use the Windows maximize button. Click **Full screen** or press **F11**. Press **Esc** to leave full screen. |
| Add files | Click **Add files**, press **Ctrl+O** or drop more files onto Ferry. The phone list updates without another scan. |
| Remove a file | Click **×** in **Shared files**. Ferry asks before canceling downloads that include it. Your original stays on the PC. |
| Track progress | Open **Transfers** on Windows or keep the phone page open for speed, percentage and estimated time left. |
| Manage one download | Choose **Pause**, **Resume** or **Cancel**. A pause expires after five minutes. Some browsers may time out earlier. |
| Manage other phones | The PC controls all transfers. By default, a phone controls transfers from its local IP address. Enable **Allow control from any phone** to share controls for this session. |
| Find a file | The phone shows a search box when you share six or more files. **Recent transfers** lists finished and canceled downloads. |

Ferry ends an idle session after 20 minutes. Automatic browser updates do not extend the timer. A new session has a new link.

## Transfer speed

For large transfers, try **Same network** with the PC connected to the router by Ethernet, a strong phone Wi-Fi signal, and **Direct** download mode. Direct Wi-Fi is useful away from a router. Actual speed depends on the network, storage and number of active devices.

## Troubleshooting

<details>
<summary><strong>Windows can’t create the network</strong></summary>

Turn Wi-Fi on, turn Windows Mobile hotspot off and try again. If the adapter cannot host Direct Wi-Fi, use **Same network**. Ferry does not change the Wi-Fi toggle or firewall rules.
</details>

<details>
<summary><strong>The files page won’t open</strong></summary>

Check the network name on the phone. In Direct Wi-Fi mode, the first code joins the network and the second opens the files. Use the current session’s code. For Same network, try **Refresh networks** and check the selected adapter. Guest networks and VPNs can block local traffic. If Windows prompts you, allow Ferry only on the trusted network you intend to use.
</details>

<details>
<summary><strong>Where did my download go?</strong></summary>

Check the browser’s Downloads list. On iPhone, you can choose **Settings → Apps → Safari → Downloads → On My iPhone** before downloading to store files locally. Look in **Files → Browse → On My iPhone → Downloads**. On Android, check the Downloads folder or Chrome’s Downloads list.

**Sent** means the PC finished sending data. The browser confirms whether the file was saved. In Resumable mode, the phone may need additional temporary storage to assemble a large file. For ZIPs, progress counts the original file bytes before compression.
</details>

<details>
<summary><strong>Why is the ZIP option missing?</strong></summary>

Ferry offers a ZIP for 2 to 64,999 files when each is smaller than 4,000,000,000 bytes. Download larger files individually. A running ZIP keeps the set of files selected when it started. To send a folder, create a ZIP on Windows first. Make cloud-only files available offline before selecting them.
</details>

## Build from source

Use 64-bit Windows with .NET Framework 4.8, Visual Studio Build Tools with the Roslyn C# compiler, and a Windows 10 or 11 SDK. Run these commands from the repository root in PowerShell.

```powershell
.\Build.ps1
.\Ferry.exe
```

The build embeds the desktop interface, phone page and QR encoder in one executable. The dependency is included so the build can run offline once the tools are installed. See [build and test instructions](CONTRIBUTING.md) and [release history](CHANGELOG.md).

## License and credits

Ferry is licensed under the [MIT License](LICENSE). The included [QRCoder 1.6.0](https://www.nuget.org/packages/QRCoder/1.6.0) library has its own [MIT license](vendor/QRCoder-LICENSE.txt).

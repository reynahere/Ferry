# Security and privacy

## Who can see a file?

Ferry accepts connections on one local IPv4 address. It restricts requests to the same subnet and uses a new random link for each session. That link grants access to every shared file, including files added later. It is valid until sharing ends. Treat the files QR code like the link itself.

Ferry serves downloads over HTTP. The application does not encrypt the contents end to end. Someone who can observe network traffic may learn the link or read files. Prefer the temporary, password-protected Direct Wi-Fi network or a trusted home network.

The PC opens selected files for reading. The phone cannot browse other folders or upload files. Ferry keeps a short transfer history in memory. Downloads, browser history and links copied to the clipboard can remain on the devices after a session ends.

## Data on the phone

In Resumable mode, the browser holds incomplete data in memory and can save blocks to IndexedDB. The tab keeps recovery metadata in session storage. Ferry requests deletion of the temporary blocks on successful completion, cancellation or discard. Closing the tab, storage errors or an unexpected shutdown can leave blocks in browser storage. Clear site data to remove leftovers. Use Direct mode for sensitive downloads on devices where you prefer to avoid this additional cache.

The Devices list uses local IP addresses and browser information. A device can appear inactive when the browser is in the background. The PC groups devices by IP, so an address change can make one phone appear twice.

## Who can control a transfer?

The Windows app manages all downloads. By default, the browser page groups downloads by local IP address. An IP address is a weak identifier. Two clients that appear under the same address may share controls. Enabling **Allow control from any phone** lets anyone with the link view and control all active downloads.

Click **Stop sharing** if a link or QR code was exposed. This stops ongoing transfers and shuts down the temporary network created by Ferry. Start a new session to generate fresh credentials. Stopping cannot revoke copies already saved.

## Reporting a problem

For an ordinary bug, open an issue with the Ferry version, connection mode and device details. Remove private filenames, QR codes, local addresses, passwords and session URLs.

For a suspected security issue, use **Security → Report a vulnerability** on GitHub if available. If that option is unavailable, ask the maintainer for a private contact method in an issue without posting sensitive details. Use harmless sample files when reproducing a problem.

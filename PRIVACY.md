# Privacy in the public preview

PhotoDesk has no preset Immich server. Enter only servers you trust. Use HTTPS.
Explicit local HTTP connections are unencrypted and can expose credentials and media.
The client sends account credentials, authenticated requests and selected uploads to
the configured Immich service. A local loopback proxy supports video playback.

Map code and country outlines are local. Enabling online tiles sends your IP address
and requests for the visible map area to OpenStreetMap until disabled or the map closes.
The app has no built-in analytics or automatic update service. Platform services,
WebView and package managers may make their own network requests.

On Android, enable DCIM uploads only if you want camera photos sent to Immich.
Sharing files or links can disclose original metadata and locations to recipients.
Review the destination and link permissions first.

Signing out clears saved sign-in data and server addresses. It does not erase
offline databases, cached media, upload history or exported files. Windows uses
per-account queues and does not import the old shared queue. Clear local app data
before transferring a device. Preserve unsent photos separately.

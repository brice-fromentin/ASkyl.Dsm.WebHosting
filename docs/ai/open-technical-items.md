# Open Technical Items

Defects, gaps and drift. **Features are not tracked here** — they belong in the README roadmap.

This document is meant to be kept current: close items as they land, and add nothing that has not been
checked against source. It replaces the 2026-07-25 assessment, a dated snapshot that was wrong on several
claims and has been deleted.

Nothing here is inherited on trust: each entry names the file, and a line where one pins the claim.

Entries are written when the defect is found and rewritten when it changes, so they do not share one
verification date. What is shared is a sweep — every remaining entry was re-checked against `main` on
**2026-10-23**, which is what the line references below reflect: one had drifted, by the eight lines PR #67
added above it. Line numbers are the first thing to go stale here; re-run the sweep rather than trusting them. The entries 0.8.6 rewrote
were checked on 2026-12-16, against its branch and on the Virtual DSM; those the Interactive Server migration (0.8.7)
rewrote, on 2026-12-17 against its branch, before its acceptance on the Virtual DSM.

## Security

### A hosted site can replace the admin UI's files

`SiteLifecycleManager.CreateProcessStartInfo` sets no `UserName`, so every hosted site runs as the package user
(`conf/privilege`, `run-as` `package`), like the admin UI. Measured on the Virtual DSM (7.2.2): the admin UI's
directory and assembly belong to that user, so a hosted site that gets compromised — the part of the package exposed
to the internet by design — can replace the admin UI's assembly, which then runs at the next start and receives the
administrator's DSM password at the next sign-in.

DSM 7.2.2 leaves no way to separate the two, measured on 2026-12-16 (`dsm-api-notes.md`): a third-party package cannot
be granted root (code `319`), DSM gives every file of the package to the package user whatever owner its archive
records, and the kernel has no user namespaces, so no sandbox can run a site under another identity.

What 0.8.6 closed is the running admin UI's memory. Until then any process of the package user read its
`/proc/<pid>/mem`, administrators' DSM session ids included, the kernel having no Yama; the admin UI now marks itself
not dumpable at startup in production, and the same read is refused (measured before and after). The file replacement
stays, under the wiki's Known Limitations.

### Whether a browser's device token can skip 2-step verification is not measured

Since 0.8.6 each browser presents the `did` DSM gave it at its last login, as a cookie, so that Account Protection
trusts it (`dsm-api-notes.md`). DSM documents its own trusted devices for 2-step verification through other login
parameters, `enable_device_token` and `device_id`, which the package never sends, so a `did` it presents should not
spare the code; nothing measured that. On the Virtual DSM, on 2026-12-16, an account given a hand-written
authenticator secret was asked for its code (`403`) but refused every computed one (`404`), and
`SYNO.Core.TrustDevice` `get` refused every parameter tried (`114`). What settles it: an account enrolled through
DSM's own 2-step verification wizard, signed in to the package once with its code, then again without one from the
same browser. Even if it spared the code, the token is HttpOnly and Strict in the browser that passed it, and the
password is still required.

### No cap on anonymous circuits

Since 0.8.7 every open login page holds a server-side circuit (a DI scope, a renderer, its components) for as long as
its WebSocket lives, plus Blazor's default `DisconnectedCircuitRetentionPeriod` of 3 minutes after it drops; under
WebAssembly a visitor cost the server nothing between requests. Nothing bounds how many a client may open: the login
and re-check throttles limit attempts, not circuits, and Kestrel's `MaxConcurrentUpgradedConnections` is unlimited by
default (`Program.cs` sets no limit). Measured on the Virtual DSM (0.8.7, one run): the admin process's RSS was
174.0 MB with one signed-in tab and 183.3 MB with three, about 4.6 MB per extra circuit, so a script holding
thousands of WebSockets grows the admin UI's memory on a NAS that also runs the hosted sites. A one-line bound exists,
`builder.WebHost.ConfigureKestrel(o => o.Limits.MaxConcurrentUpgradedConnections = N)`, at the price of a hostile
client being able to fill the slots and lock administrators out; a cap per client address would avoid that, at the
cost of a counter in `CircuitActivityGate`. The maintainer decides; found in the final review of the migration.

## Reliability

### Uninstalling leaves the sites' reverse-proxy rules in DSM

`preuninst` stops the application, and nothing removes the rules created for sites. Measured on 2026-11-02:
after an uninstall with two sites configured, both rules were still in DSM, answering 502 for their host
names. A reinstalled package does not list them, but recreating a site with the same host name, public port and
protocol reuses the rule (`ReverseProxyAlreadyExists`), taking it over with the site's name, settings and assigned
port, and deleting that site removes it. A new site never gets the port another rule forwards to, the package's or
one made in DSM, and the add is refused when DSM does not list its rules: a leftover keeps answering 502 rather than
serving the new site. A rule whose site is never recreated stays until it is removed in DSM by hand.

The lifecycle scripts cannot remove the rules themselves: they run as the package user with no DSM session, DSM
refuses to install a third-party package that declares root for any script (code `319`), `synowebapi` is root-only
and no package resource manages these rules (`dsm-api-notes.md`, all measured on 2026-12-16).
What is left: warn the administrator in an uninstall wizard, offer to remove every site from the application while
signed in, and offer to delete the rules no site claims after a reinstall. Planned: "Prepare for Uninstall" in the
README roadmap, which removes every site and rule from the interface and makes a real uninstall refuse while a site
remains.

### A cleanup or rollback DSM refuses is only logged

Four paths undo a reverse-proxy change after a failure and discard the undo's own result, so a refusal by DSM leaves
the rules out of step with the sites, reported in the log alone (`FailedToCreateReverseProxyRule`,
`FailedToUpdateReverseProxyRule`, `FailedToDeleteReverseProxyRule`):

- **Adding a site whose save fails** deletes the rule just created (`AddWebsiteAsync`): refused, the rule stays,
  pointing at a port no site uses.
- **Adding a site whose new rule DSM accepted** but whose read-back list it refuses or misses fails as not verified,
  before any cleanup (`CreateAsync`): the rule stays after a single refusal.
- **Editing a site whose save fails** points the rule back at the previous address (`UpdateWebsiteAsync`): refused, the
  rule keeps the new address while the site keeps the old one, and removing the site then finds no rule to delete and
  says nothing.
- **Removing a site whose save fails** recreates the rule it deleted (`RemoveInstanceAsync`): refused, the site stays
  without a rule.

Adding the site again at the same address takes a leftover rule over, and editing it to the address DSM holds heals the
third case. Found in review on 2026-12-16 (PR #90), reasoned from the code, not measured.

### A failed upgrade's runtime copy is lost at the next attempt

The copy in `var/upgrade-backup/runtimes` outlives `target` in two cases, and is then the only one left of the runtimes
installed from the application:

- The new bundled runtime cannot be installed: `postinst`, the first to extract it during an upgrade, or `postupgrade`
  exits before `restore_runtimes`. A volume the copy has just filled is the likeliest cause.
- `restore_runtimes` fails to move a version folder back. It logs the error and keeps the copy, and the upgrade
  succeeds without a word in Package Center: failing `postupgrade` there would leave a package without its own
  runtime, for a rename within one volume. A version can come back incomplete. Its ASP.NET Core part is then left
  out with its .NET runtime, since roll-forward would pick it and fail every start, the interface's own included
  when it is a newer patch of the bundled channel: the interface does not list that version, and installing it again
  from the interface completes it.

The next upgrade's `preupgrade` deletes that copy first (`backup_runtimes`, `common-functions.sh`), so that a copy left
by an interrupted upgrade never comes back after an uninstall: those runtimes are lost, as every upgrade lost them
before 0.8.4, and can be installed again from the interface. Since 0.8.5 `postuninst` clears the backup on an
uninstall (`SYNOPKG_PKG_STATUS`), so a copy found by `preupgrade` comes from a failed upgrade, or from an uninstall of
0.8.4 or older (next entry). Moving a failed upgrade's copy back into `target` would need telling the two apart.
`postinst` clears nothing, on purpose: which status DSM gives a repair of a failed upgrade, or a reinstall over it, is
not measured, and with `INSTALL` a clear there would erase the only `websites.json` left. Kept is not restored: only
`postupgrade` restores, so that file comes back at the next upgrade, and only if no site is saved before it, since the
next `preupgrade` would overwrite it. Copying it into `target/admin-ui/` with the package stopped restores it at its
next start: the file is read once, at startup, so a copy made while the package runs is not seen, and the next add,
edit or removal writes the list loaded at startup over it.

### An uninstall of 0.8.4 or older leaves its upgrade backup

Those versions' `postuninst` clears nothing, so after a reinstall the first upgrade restores the old `websites.json`
if no site was saved since: deleted sites come back as entries. 0.8.5 and later clear the backup on an uninstall.
Clearing it in `postinst` on a fresh install was built, measured on DSM 7.2.2 and dropped: it cannot tell that backup
from a failed upgrade's (above). Only installations from before the first release are concerned; removing
`/var/packages/AskylWebHosting/var/upgrade-backup` by hand before the first upgrade avoids it.

### A port of the package's range taken after the fact

The installation and the upgrade refuse while another service holds `64000` (`technical-architecture.md`, *Port
Configuration*), and since 0.8.6 a start does too, and fails when the interface dies before listening: Package Center
reports the failure rather than a package running with nothing behind it (measured on DSM 7.2.2, code `272` both
ways). The reason is in `service.log` and `application.log`, which only SSH reaches while the interface is down.

A site's port is checked when it is assigned (no site holds it, nothing listens on it), not against a port another
package declares in the range, and not later: a site whose port was taken since then fails to start, which pressing
**Start** reports. Sites saved by an earlier build keep the port they were saved with: one on 64000 would meet the interface. The wiki lists the 99-site
ceiling and the interface's case under Known Limitations.

On DSM 7.4, which the production NAS runs, the upgrade from 0.8.5 to 0.8.6, both declaring the range, went through on
2026-12-17 (reported by the maintainer, not measured here). spksrc issue #7895 reports DSM 7.4.1 refusing a package
update, before its scripts ran, over that package's own declared port ("package port conflicts with others", 283),
its cause not established and the reporter having edited the package's metadata: not met here.

### The website lifecycle path still drops the cancellation token

`Ui/Services/WebSiteHostingService.cs`. `AddWebsiteAsync` and `UpdateWebsiteAsync` now hand their token to
persistence, but not to the instance work that follows: `AddInstanceAsync` and `UpdateInstanceAsync` declare
no `CancellationToken` parameter at all, and the `StartWebsiteAsync` / `StopWebsiteAsync` calls inside them
are made without one although both accept it. `GetAllWebsitesAsync` and `StartEligibleSitesAsync` drop it
the same way.

This is not a parameter that was forgotten. Those paths end in `SiteLifecycleManager.StartAsync()` and
`StopAsync()`, which take no token by design — operations are serialized through a bounded `Channel` with
`TaskCompletionSource`-carrying command records. Making cancellation meaningful means deciding what
cancelling a queued lifecycle command does to the command already running, which is a change to that
protocol rather than an argument to pass along.

### Validation stampede on a cold cache

`Ui/Services/DsmSession.cs`. `_validationLock` is per-instance while `IDsmSession` is Scoped, so on a cache
miss the circuits and requests of one session (several tabs, the host page and its circuit) can each call
`SYNO.Core.User`, at worst once per scope. Bounded and infrequent since PR #39 introduced the shared cache; per-SID
locking would need a semaphore dictionary with lifetime management. Noted in the code.

### The version format check on uninstall is a path guard, not a message

`Ui/Services/FrameworkManagementService.cs`. `UninstallFrameworkAsync` interpolates the caller's version
straight into three paths it then deletes recursively — `host/fxr/{version}` and the two `shared/…` trees.
A previous version of this entry said the value "never reaches a URL or a file path", which is true of
install and false here, and it filed the check as cosmetic. **Do not remove `IsValidVersionFormat` from
that method in the name of symmetry with install.** It is the first of two things standing in front of a
`Directory.Delete(path, recursive: true)`.

Measured, both layers:

- `IsValidVersionFormat` is `RuntimeConstants.VersionPattern`, shared by server and client since 0.8.0.
  - **Accepts** `10.0`, `10.0.1` and a prerelease suffix of dot-separated `[0-9A-Za-z-]` identifiers. The
    previous `^\d+\.\d+(\.\d+)?$` refused previews and release candidates, which made them impossible to
    install since #67 and to uninstall ever.
  - **Rejects** `..`, `../../etc`, `10.0/../..`, a slash, dot-only or empty identifier inside the suffix,
    whitespace and shell punctuation (theory tests in `DotnetVersionServiceTests`).
  - **It ends in `\z`.** The old `$` also matched before a final newline, so `"10.0\n"` passed. That was
    measured when the tests were written, and it contradicts what this entry used to claim.
- `DeleteDirectory` calls `SanitizeSubdirectoryPath` before doing anything: it splits on both separator
  kinds, throws on a `.` or `..` segment, and only then combines with the normalized root.

So there is no gap today. The entry is kept because the reason there is none was recorded wrongly, and a
reader acting on the old wording would have deleted a control believing it formatted an error string.

Install now validates the format too, which was the original cosmetic half: a malformed version used to
travel as far as `GetReleaseByVersionAsync`, match nothing, throw, and return "operation failed" instead of
naming what was wrong with the input. Nothing about that path touches the filesystem — the downloaded file
name comes from the matched release object, never from the string the caller typed.

### Uninstalling a preview runtime leaves its .NET runtime on disk

`Ui/Services/FrameworkManagementService.cs`. `UninstallFrameworkAsync` deletes `host/fxr`,
`shared/Microsoft.AspNetCore.App` and `shared/Microsoft.NETCore.App`, all three under the ASP.NET Core version it is
given. Measured on 2026-12-15 against the official `releases.json` of channels 6.0 to 11.0: no stable release numbers
its .NET runtime apart from its ASP.NET Core (132 releases), while every channel's previews do (3 to 9 each); 9.0.0-rc.2,
for instance, ships runtime `9.0.0-rc.2.24473.5` with ASP.NET Core `9.0.0-rc.2.24474.3`. The version pattern and the
releases dialog both accept previews, and `FileManagerService.DeleteDirectory` logs a missing path and goes on, so
uninstalling a preview removes its ASP.NET Core and leaves its .NET runtime and its `hostfxr` behind. Reasoned, not
measured: a left `hostfxr` that is the highest one stays the one the `dotnet` muxer picks for every application.

**Fix chosen by the maintainer, postponed (2026-12-15):** read the runtime's version from
`shared/Microsoft.AspNetCore.App/{version}/Microsoft.AspNetCore.App.runtimeconfig.json`
(`runtimeOptions.framework.version`, exact on a stable 9.0.18 measured locally), then delete that runtime and its
`host/fxr` unless another installed ASP.NET Core declares the same one; a test over a fake tree, proven by mutation.
Check first that a preview's archive declares its own runtime there: that means downloading one from Microsoft, so ask
first. Withdrawing previews from the installer was the other option, not taken. `dotnet-core-uninstall` is no way out:
Windows and macOS only, and it removes only what an installer put down.

### Latent: initialization write-tests the wrong directory

`Ui/Services/WebSitesConfigurationService.cs:20,54`. The configuration path honours the injected
`configurationDirectory`, but `EnsureServiceInitializationAsync` checks `AppContext.BaseDirectory`
regardless. Currently harmless — `Program.cs:114` registers the service without a directory, so both
resolve to the same place — and it only diverges under tests, which do supply one.

### Signing in over plain HTTP succeeds on the server but the user stays on the login page

Measured on the Virtual DSM on 2026-10-26, with the WebAssembly client: opened as `http://<nas>:5000/adwh/login`, a
sign-in succeeds server-side, yet the next request carries no session. The session cookies are `Secure`, and browsers
refuse to store a `Secure` cookie received over plain HTTP, so the navigation guard sends the user back to the login.
Over the HTTPS port it works. Since 0.8.7 the cookie is set by the rotation endpoint, still `Secure`, so the same
reasoning holds (not measured on 0.8.7). DSM's own "redirect HTTP to HTTPS" setting (`enable_https_redirect`) does not help: measured in a real
browser, it redirects DSM's desktop (a script in DSM's page; nginx's generated configuration has no 30x) but not
`/adwh/login`. The cookies stay `Secure`: the session must not travel in clear.

Remedy: the login page detects non-loopback plain HTTP (`http://localhost` is a secure context and keeps working) and
shows a card with a button to the HTTPS version on DSM's port, which `DsmHttpsEndpoint` reads from the DSM settings
for each circuit since 0.8.7 (the host page passed it to the WebAssembly client as `ADWH_DSM_HTTPS_PORT` before).
The card used to appear only once the WebAssembly runtime had loaded over HTTP; it now renders as soon as the circuit
opens, its WebSocket going over plain HTTP as well. Not covered: its button keeps the host the browser used but takes
DSM's local HTTPS port, so behind a router or a reverse proxy that publishes DSM's HTTPS on another port the link misses
(`DsmHttpsEndpoint`; found in review, reasoned from the code, not measured).

### Cosmetic: a server that never answers reads differently on each screen

The login page and the overlay's elapsed-seconds line cover the waits; what follows a wait that ends badly does
not read the same everywhere. Since 0.8.7 a server that stops answering drops the circuit, and Blazor's translated
reconnection dialog covers every screen alike; what remains is a service that fails or never returns. Read from code,
not measured:

- **Home and the dialogs** catch a failing service, but their toast or error dialog shows the exception's own
  message, which is English and technical whatever the UI language.
- **The licenses dialog** never fails: `LicenseFileService` logs each unreadable file and leaves it out, so the
  dialog can open with some or all tabs missing.
- **The installed-runtimes dialog** has its own inline indicator (`IsLoading`), without the elapsed seconds.
- **The login page's "server not responding" toast** (`Error_ServerNotResponding`) still answers
  `Exception.IsNoAnswer`, the browser's HTTP timeout and an unreachable server of the WebAssembly client: inside a
  circuit only a service throwing `TaskCanceledException` or `HttpRequestException` reaches it, and the text then
  blames the wrong party.
- **A guard overtaken by another navigation** still sends to the login page once its own check fails, the same as
  before for a check that answers "not signed in". The overlay covers the page meanwhile, so only the browser's
  back and forward buttons can start a second navigation.

### Cosmetic: signing out logs one or two refused circuit activities

Since 0.8.7 a sign-out removes the session, then reloads the page; the circuit's next inbound activities (the forced
reload's interop answer, a render acknowledgement) arrive with no session behind them and are refused as designed,
each logging `CircuitActivityRefused` (event 2900012, Warning, `CircuitActivityGate`), once or twice per sign-out
(seen in the migration's acceptance on the Virtual DSM). Harmless, but `compare-logs.sh` reports them among the
warnings after a deployment: read them as this, not as an attack, when they follow a sign-out from the same address.

### Long polling is refused, by design

Since 0.8.7 the admin UI's circuit runs over WebSockets only: the host page starts Blazor with the WebSockets
transport (negotiation kept), and `Program.cs` answers 400 to any other request on the hub's path (`/_blazor`,
`BlazorHubTransportTests`). A proxy, firewall or network that blocks WebSockets between the browser and DSM therefore
leaves the interface unusable, with no fallback; what the browser shows then is not measured. Long polling is left
out on purpose: it would be a second transport carrying every circuit, never measured on the NAS
(`blazor-server-migration-design.md`, *Scope*). DSM's nginx carries the WebSocket (measured on the spike: `101` on
`wss://…/adwh/_blazor`). Reopen only if a real network needs it, and measure long polling on the NAS first. The wiki
lists it under Known Limitations.

### Repeat visits are not measured

The migration's case rests on the first visit, measured on the Virtual DSM with an empty cache (198 KiB against
3,991 KiB). A repeat visit, where the WebAssembly client served its runtime from the browser cache, could not be
compared: with the Virtual DSM's self-signed certificate, Chrome caches nothing (`blazor-server-migration-design.md`,
*Why*). Measuring it needs a certificate the browser trusts, on the Virtual DSM or another test host; it does not
change the decision, since the circuit's cost is the RSS, measured equal or lower.

### Resolved by Interactive Server (0.8.7)

The admin UI moved from Interactive WebAssembly to Interactive Server (`blazor-server-migration-design.md`). What
that closed, with the commit that closed it:

- **The first visit's download** (`027bba3`): the browser no longer downloads a .NET runtime. Measured on the
  Virtual DSM with an empty cache, on the spike against 0.8.6: 198 KiB in 16 requests and 1.2 s, against 3,991 KiB in
  107 requests and 1.6 s; the final branch is measured again in its acceptance.
- **A locally built SPK could ship a stale FluentUI** (`027bba3`): the SDK reconverted a DLL to webcil only when the
  DLL was newer than the previous output, and `build-spk.sh` published from that folder without cleaning it. There is
  no webcil any more, and `WebAssemblyOutputTests`, which covered the Debug build only, went with it.
- **The UI language reverting after login** (`06eac7c`): seen in a browser on 2026-10-23, the UI in the DSM account's
  language right after login, back in the system language at the next click. 0.8.6 had closed one mechanism (a
  second, scoped culture manager built by IHttpClientFactory for the `Accept-Language` handler, measured sending
  `fr-FR` for an English account on 0.8.5), and whether the sighting had another cause stayed open. That whole path
  is gone: no culture manager, no handler, no header; each circuit resolves its culture once and applies it to every
  activity, never to the process default.
- **The dual service implementations** (`027bba3`): the 2026-07-25 assessment called them coupling described as
  abstraction, an opinion this document kept as a judgement call. Each contract now has one implementation, which
  the components call in-process.
- **The Web API's own surface** (`98e26c3`): the controllers, `[AuthorizeSession]`, the ASP.NET session with its
  `ADWH.Binding` cookie, and the rate-limiter middleware. The three access checks, the server-side session store and
  the throttles in the services replace them, each with tests.

### Resolved by loopback mode: the package needed a DSM hostname and a matching certificate

The application used to reach its own DSM at `https://{external_host_ip}:{external_port_dsm_https}` with full
certificate validation. That worked only if DSM had a hostname under *External Access*, its certificate covered
that name, the name resolved from the NAS itself, and the external port reached DSM from inside — none of which
the README said. Measured on a Virtual DSM on 2026-10-24: a fresh instance has no `external_host_ip` at all and
serves DSM's default self-signed certificate, issued to `synology`. From inside it, `https://127.0.0.1:5001`
fails strict validation, since no DSM certificate names `127.0.0.1` or `localhost`.

**Decided with the maintainer on 2026-10-26** (PR #82): production reaches DSM over loopback only, and the
hostname mode is deleted. The earlier two-step plan — diagnose, then discover the name from DSM's certificate —
is superseded: its first step became the connection diagnostic, now three checks (port, trust, `SYNO.API.Info`),
and its second is no longer needed. A developer machine names DSM's URL in `ADWH_DSM_URL` instead of a
`synoinfo.conf` mock.

How loopback mode works, and what was measured:

- DSM's HTTPS port is not in `synoinfo.conf`; it is `ssl.port` in `/usr/syno/etc/www/DSM.json`, world-readable,
  and changing the port in DSM changes exactly that value. When the file cannot give a port, the application
  uses DSM's default 5001.
- `synoinfo.conf` is no fallback either (DSM 7.2.2, 2026-10-26): moving DSM's HTTPS port left both
  `/etc/synoinfo.conf` and `/etc.defaults/synoinfo.conf` byte-identical. Its only DSM port keys,
  `external_port_dsm_http` and `external_port_dsm_https`, back what DSM's own strings call *Router Port*: the
  public port of a router's port forwarding, to enter "only if different from default". Where set, it is
  therefore likely to differ from the local port, and 5001 is the better guess.
- DSM's certificate files are `0400 root`, so the package cannot pin the exact certificate. `DsmCertificatePolicy`
  accepts the certificate only for a loopback IP literal whose port a root-owned listener holds (read from
  `/proc/net/tcp`, which any user can read; IPv4 only, since DSM is reached on `127.0.0.1`); a name, even
  `localhost`, keeps full validation. The DSM client uses no proxy (an environment proxy would otherwise read the
  login body) and follows no redirect.
- Trust assumption: DSM is whoever root-owns the loopback listener on DSM's port. `DsmWebConfigurationWatcher`
  reloads the port when `DSM.json` changes. A port still stale (the watch failed, or the change lands between the
  file and nginx) fails closed, and the diagnostic reloads `DSM.json` on its next run, unless another root-owned
  listener now holds it, such as a reverse-proxy rule or a published container an administrator created. A login
  used to send the password straight there, since the `SYNO.API.Info` handshake was cached once for good (found in
  review, read from the code). It now re-runs the handshake before every login, so a listener that does not answer
  as DSM never receives the password; one that imitates DSM's answer still would. Sessions already signed in are
  not covered: their calls, the admin check included, carry the SID to that listener with no handshake first, and a
  DSM SID is an administrator's session (read from the code, not measured). A small time-of-check window
  remains, because the probe runs in the certificate callback after the TCP connect;
  `SocketsHttpHandler.ConnectCallback` could close it.
- Measured end to end on the Virtual DSM 7.4.1 on 2026-10-26, hostname cleared and the default certificate in
  place: login, `SYNO.Core.User.get` (the admin check) and logout succeed against `127.0.0.1`, the diagnostic is
  healthy, a real sign-in reaches the home page, and every DSM call in the log goes to `https://127.0.0.1:5001`.
  After moving DSM's HTTPS port to 5443 without a re-check, the next sign-in failed closed with the generic error
  and reloaded `DSM.json`; the one after it succeeded over `127.0.0.1:5443`. The port was then moved back.
- The same facts were measured again on a Virtual DSM rebuilt on DSM 7.2.2 (build 72806; the package's
  `os_min_ver` is 7.2-64561): `DSM.json` exists with the same structure and is world-readable, `ssl.port` follows
  a port change, `synoinfo.conf` has no port key, `/proc/net/tcp` shows DSM's listeners as uid 0, and the
  certificate files are root-only. The SPK installs and runs there, and the loopback sign-in, a healthy diagnostic
  and the plain-HTTP card all work. The DSM menu labels the remedies quote are identical to 7.4.1's.
- The re-check throttle answered 429 through DSM's nginx while the login stayed unthrottled (2026-10-26). Since
  0.8.7 both throttles run in the circuit and answer with a localized refusal, not a status code.
- Local debugging against a DSM on its self-signed default (the Virtual DSM, 2026-10-26): with `ADWH_DSM_URL`
  alone, the diagnostic stops at *connection trusted*, and the log names `RemoteCertificateNameMismatch,
  RemoteCertificateChainErrors`. With that certificate's SHA-256 in `ADWH_DSM_CERT_SHA256`, read from DSM's
  certificate file over SSH and matching what the network served, the diagnostic is healthy, and a sign-in from
  Chrome reaches the home page and signs out.
- The `DSM.json` watcher on the Virtual DSM (7.2.2, package built at `daf5c7b`): moving DSM's HTTPS port through
  Control Panel's API replaced the file (new inode) and only reloaded nginx; the running package reloaded the new
  port 5 ms later, once. A sign-in right after succeeded at the first attempt with every DSM call on the new port,
  and moving the port back was picked up the same way.

Not chosen: calling the host the browser used. The `Host` header is client-controlled, and calling it would send
the DSM password wherever a forged request points.

Not chosen: depending on DSM's nginx to keep the port fresh, and checking the listener once at startup. Measured
on the Virtual DSM (7.2.2): `start_dep_services="nginx.service"` becomes `Requisite=` and `After=nginx.service` in
a package's systemd unit, as for File Station. Restarting nginx restarts such a package; reloading it does not. Moving
DSM's HTTPS port through `SYNO.Core.Web.DSM` (Control Panel's API) only reloads nginx: same main PID, File Station
not restarted, listeners moved. The dependency would not follow a port change, and every nginx restart would restart
the package with its hosted sites (inferred from File Station). A check made once at startup would keep trusting a
port whose holder can change later — an nginx crash or a reload that moves the port frees it for any process —
while the check at each handshake reads one small file per new pooled connection. `DsmWebConfigurationWatcher`
watches `DSM.json` instead, so a moved port is picked up without a restart.

Still open:

- **Untested DSM versions**: 7.2.0 and 7.3 were not tested.
- **Account protection**: measured, and a weakness; see *Every sign-in through the package is one DSM client*.
- **Misleading remedy under `ADWH_DSM_URL`**: *not trusted* names the loopback cause ("the port is not held by
  DSM") even when the cause is a certificate the developer machine does not trust. The log names the errors.

Known behaviour of the diagnostic:

- An unhealthy report stays cached, so one transient failure during a login keeps the diagnostic in front of
  every visitor until someone presses Re-check. By design: the report is computed on demand, never on a timer.
- A login gives DSM 10 s (`DsmLoginTimeoutSeconds`) before the diagnostic runs; until 0.8.7 the browser also waited
  25 s, enough for both, and since then the login runs in the circuit with no HTTP wait at all.
  `AuthenticationServiceTests` asserts that a DSM that never answers still ends on the diagnostic. Measured on the
  Virtual DSM (7.2.2) on 2026-10-27, with the WebAssembly client and DSM's web API frozen (`synoscgi` stopped with `SIGSTOP`): before, DSM's own nginx ended the call after 60 s and the
  `/adwh` proxy answered 504; now the login answers `DsmUnreachable` after 13 s, including when the frozen call is
  the first `SYNO.API.Info` handshake, and Chrome shows the diagnostic. DSM took 4.5 to 6.6 s to refuse a wrong
  password, which is why the budget is not shorter: at 5 s, two refusals in three ran the diagnostic. Other DSM
  calls have no budget of their own.
- A login whose budget runs out after DSM accepted the password leaves that SID live on DSM, and held by no session
  here, until DSM expires it, as any transport failure at that point already did (read from the code, not measured).

## Tooling and dependencies

### `compare-logs.sh` surfaces, reading decides

Until 0.8.6 the script had never run on a real archive, and measured on synthetic ones in the production format it
surfaced none of the five defects found by reading logs by hand (#57, #60 §1 to §3, #68). 0.8.6 rebuilt what made it
blind: the startup section brackets the application's boot (3000001, or 2800004 before 0.7.0, to 1800010) and the
header names each archive's build; the timing section times DSM calls, by API; ids that appeared or vanished lead the
count changes, which say what they leave out; warnings and errors come from the level field, with those without an
id, hosted sites' `fail:` and `warn:` lines and the package scripts' own logs, which it now reads. Run on real
archives on 2026-12-16, every section reported.

It still lists and never explains. A real review opens each section-3 id with its exception and the lines before it,
checks the arguments of log lines against reality, and reads `package-logs/` around any script error it counts.

### FluentUI 5: what the tests cannot see

The UI moved from 4.14.5 to 5.0.1 in 0.8.0. What the move taught is in `technical-architecture.md`,
*FluentUI 5 Notes*. The maintainer looked over the running application, locally and on the NAS, on
2026-10-24. Neither that nor the tests settle these:

- **Browser baseline.** The `FluentSelect` dropdown and tooltips rely on CSS anchor positioning, which needs
  Chrome 125, Firefox 147 or Safari 26, or a polyfill the application does not ship.
- **Upstream #5516.** `FluentDataGrid` never unregisters its key listener, and the file and releases dialogs
  create and dispose a grid on every opening.
- **Built-in strings no test renders.** `FluentUILocalizer` translates FluentUI's strings, and
  `EveryFluentUIStringTheScreensAskFor_HasAFrenchTranslation` requires a French entry for every key the
  rendered screens ask for. A string only a screen without a rendering test asks for, such as the grid's
  column menu, can still show in English.

### No release has ever been published

The `release` job in `.github/workflows/build.yml` runs on a `v*` tag only, building the SPK with
`build-spk.sh` and attaching it to a GitHub release. On 2026-10-23, `git tag` and `gh release list` both
returned nothing. The job has therefore never produced a release, and the clean-checkout path it describes is
untested end to end. Versions are now bumped in every pull request that ships (AGENTS.md §12), and each build
names its commit (#76). That makes builds traceable, but not published. Tagging is the maintainer's call,
when a version is to be released.

### The .NET 11 migration is postponed

Decided by the maintainer on 2026-11-27: the application and the runtime the package bundles stay on .NET 10 (LTS).

- .NET 11 is a Standard Term Support release whose support ends on 2028-11-14, the same day as .NET 10's: moving
  buys no support time.
- On Linux, .NET 11's ReadyToRun code assumes x86-64-v3 (AVX2) and Arm64 with LSE. A CPU without them compiles the
  shared framework at startup instead; the application's own assemblies are IL only already. Several NAS processors
  lack them, Celeron J/N, Atom C3000 and Realtek RTD1296 among them. On Arm64 without LSE every ReadyToRun image is
  rejected, measured upstream at about three times the startup time on a Raspberry Pi 4 (dotnet/runtime#137348); the
  fix, dotnet/runtime#137369, was still an open pull request on 2026-12-03. No figure exists for x64 without AVX2.
- The Virtual DSM's processor exposes x86-64-v3, so it cannot show that cost.
- A copy retargeted to `net11.0` on 2026-11-26 built after four small fixes and passed the suite.

Revisit when #137369 ships in an 11.0 servicing release and the x64 cost is known, or move straight to .NET 12 (LTS,
November 2027). The upgrade no longer deletes the runtimes installed from the application, and keeps the old bundled
runtime when the new package bundles another channel, so .NET 10 sites survive that upgrade; measure it on the Virtual
DSM with the real packages before shipping.

## Test coverage

`ProcessHandle`, `ProcessTerminator` and `RequestTrackingMiddleware` have no tests, and `DownloaderService` only for
its lookup deadline. The controllers and `AuthorizeSessionAttribute` are gone since 0.8.7 (`98e26c3`); the three access
checks that replace the attribute are tested (`AppRedirectTests`, `AuthenticationNavigationGuardTests`,
`CircuitActivityGateTests`), and so is the router rendering nothing for a navigation the guard refused
(`Routes_RendersNoPage_*` in `ComponentRenderingTests`). The two FluentValidation validators are
exercised indirectly through service tests but not directly. `ProcessRunner` and `ErrorEndpoints` gained tests in PRs #32 and #33. Component rendering tests exist since
the FluentUI 5 migration (`ComponentRenderingTests`, with bUnit): Login, Home, NotFound, the website and
licenses dialogs, and the message boxes. FileSelection, DotnetVersions and AspNetReleases are not rendered by
any test.

`ResourceCompletenessTests` hardcodes `fr-FR`, so a newly added culture would be silently untested for key
parity — which undercuts the "drop in a `.resx`, zero code changes" story.

## Prerequisite for a roadmap feature

### Harden `ArchiveExtractorService` before it extracts anything user-supplied

**Not a defect today. Do not fix it as one.** The weaknesses below are unreachable under the current
threat model, and recording them as security findings would misrepresent the risk.

`Tools/Infrastructure/ArchiveExtractorService.cs:49` has three:

- The zip-slip guard is `absoluteTargetPath.StartsWith(targetDirectory)` with **no trailing separator**,
  and `FileManagerService.GetDirectory("")` returns `Path.GetFullPath(...)`, which never ends in one.
- Only `TarEntryType.Directory` is special-cased; symlink and hardlink entries fall through to
  `ExtractToFile`, which creates the link without validating its target.
- `Tools/Runtime/DownloaderService.cs` verifies no hash, and `install_dotnet_runtime`
  (`common-functions.sh:212`) simply untars. SHA512 is checked only at build time by `build-spk.sh`.

Why none of it is currently exploitable:

1. Extraction targets `AppContext.BaseDirectory/../runtimes` — a **sibling** of `admin-ui`, not the
   application folder. The prefix flaw therefore only admits paths beginning `…/AskylWebHosting/runtimes`,
   which means creating siblings named `runtimes*` under the package root. It cannot reach `admin-ui/`,
   `/etc`, or the hosted sites.
2. Exploiting any of them requires **controlling the archive** — and whoever controls the archive already
   gets to write into the legitimate `runtimes/` tree, which supplies the `dotnet` host binary this
   application executes. The escape is strictly weaker than the sanctioned write it guards, so it grants
   an attacker nothing they do not already have.
3. There is one caller, `FrameworkManagementService.cs:42`, fed by `DownloaderService` from Microsoft over
   HTTPS with certificate validation and no bypass anywhere in the solution.

**When this changes:** the README roadmap includes *"Deployment Pipelines: Support direct application
deployment from compressed packages (.zip/.tar.gz)"*. If that reuses this service, the archives become
user-supplied, premise 2 collapses, and all three become live vulnerabilities at once. Harden the
extractor as part of that work, not before.

## Notes

**Not a repository issue.** `src/Askyl.Dsm.WebHosting.Analyzers.Tests/` holds only gitignored `obj/`
output. Nothing in it is tracked, so no commit can remove it — it is local clutter, cleared with `rm -rf`.
The assessment listed it as a repository problem.

**Features live in the README roadmap:** health checks and real liveness, per-site log separation,
auto-restart on assembly change, bUnit component tests, `DownloaderService` integration tests,
configuration migration, certificate management, Web Station integration, and Package Center submission.

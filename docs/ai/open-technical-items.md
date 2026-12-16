# Open Technical Items

Defects, gaps and drift. **Features are not tracked here** — they belong in the README roadmap.

This document is meant to be kept current: close items as they land, and add nothing that has not been
checked against source. It replaces the 2026-07-25 assessment, a dated snapshot that was wrong on several
claims and has been deleted.

Nothing here is inherited on trust: each entry names the file, and a line where one pins the claim.

Entries are written when the defect is found and rewritten when it changes, so they do not share one
verification date. What is shared is a sweep — every remaining entry was re-checked against `main` on
**2026-10-23**, which is what the line references below reflect: one had drifted, by the eight lines PR #67
added above it. Line numbers are the first thing to go stale here; re-run the sweep rather than trusting them.

## Security

### A hosted site runs as the package user, which owns the admin UI's files

`SiteLifecycleManager.CreateProcessStartInfo` sets no `UserName`, so every hosted site runs as the package user
(`conf/privilege`, `run-as` `package`), like the admin UI. Measured on the Virtual DSM (7.2.2): the admin UI's
directory and assembly belong to that user (`755` and `644`), and the kernel has no Yama `ptrace_scope`. A hosted
site that gets compromised — the part of the package exposed to the internet by design — can therefore replace the
admin UI's assembly, which then runs at the next start and receives the administrator's DSM password at the next
sign-in. Without Yama it can presumably also attach to the running admin UI (inferred, not tried).

This bounds the loopback certificate rule: its root-listener check keeps another user's process, or a hosted site
that happens to listen on DSM's former port, from receiving a login; it cannot stop a hostile hosted site. Separating
the two needs either a second user for the hosted sites or admin UI files the package user cannot write. Whether
DSM 7 offers either to a package running as `package` is not checked.

### Every sign-in through the package is one DSM client

DSM sees every login the package makes come from `127.0.0.1` with no user agent, so its two defences against
password guessing cannot tell one browser from another. Measured on the Virtual DSM (7.2.2) on 2026-10-31, with
DSM's Auto Block on at its defaults (10 attempts in 5 minutes, never expiring) and Account Protection switched on at
its defaults:

- **Auto Block exempts loopback.** 100 failed logins through the package in 35 s, from 20 simulated client
  addresses, left DSM's deny list empty. The same attempts from a non-loopback address of the NAS were refused with
  `407` (blocked address) from the 10th on. DSM never sees a guesser's own address, so only the package's limit,
  5 logins a minute per client address, slows one down.
- **Account Protection locks the package out.** After one successful sign-in through the package, DSM trusts that
  single client; 10 failed logins on an account within a minute jail it for 30 minutes (table `tjail` of
  `/var/lib/synosmartblock/db.sqlite`). Every sign-in to that account through the package then failed with `401`,
  the right password included, while the same account still signed in to DSM directly from another address. Two
  client addresses at the package's rate limit are enough to keep an administrator out of the package.
- Not introduced by loopback mode: before it, DSM saw every login come from the NAS's own address, one client all
  the same (inferred, not measured).

Fix candidates, none tried: return the `did` (device id) that every successful `SYNO.API.Auth` login answers with,
and the package ignores, once per browser, if DSM keys its trusted clients on it; or forward the browser's address,
if DSM honours one from a proxy it trusts. A lockout of the package's own would only move the denial of service.

### Low: a failed login logs the submitted username verbatim

`Ui/Services/AuthenticationService.cs:36,44` call `LoginFailed(login)`, EventId 1000001 at Warning:
`"Login failed for user: {Login}"`. Warning passes every production filter, so the raw string a user typed
is persisted in the log archive — including a password typed into the username field by mistake. Logging
the attempted account is common practice for auditing, which is why this is low; masking or truncating it
would be the change if the trade is judged otherwise.

## Reliability

### No lifecycle script uses `set -e`, `-u` or `pipefail`

All eight scripts under `spk-project/scripts/` run on the user's NAS as the package user, and every one of them
continues past a failed command. `build-spk.sh` gets this right at line 3 — the packaging scripts simply
never adopted it.

The disposable DSM this entry waited for now exists (AGENTS.md §13); it was not measured on it, since no failing
command was provoked.

### The browser gives up on a stop that takes longer than 25 s

The client's `HttpClient` times out after `ApplicationConstants.HttpClientTimeoutSeconds`, 25 s (`Ui.Client/Program.cs`),
while a site's shutdown timeout may be set up to `WebSiteConstants.MaxProcessTimeoutSeconds`, 120 s, and a stop waits
for it before killing the process. A site that ignores SIGTERM with a timeout above about 25 s therefore shows a
failure in the browser while the server goes on and stops it. Traced in the source, not run.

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

### A port of the package's range taken after the fact goes unnoticed

The installation and the upgrade refuse while another service holds `64000` (`technical-architecture.md`, *Port
Configuration*). A program that takes it while the package is stopped still leaves the interface down at the next
start: Package Center shows the package running, and only `application.log` says why, out of reach without SSH since
the interface that serves the logs is the process that died. Fix, not tried: `start-stop-status start` checking that
the process is still alive a few seconds later, so that DSM reports a failed start whatever its cause.

A site's port is checked when it is assigned (no site holds it, nothing listens on it), not against a port another
package declares in the range, and not later: a site whose port was taken since then fails to start, which pressing
**Start** reports. Sites saved by an earlier build keep the port they were saved with: one on 64000 would meet the interface. The wiki lists the 99-site
ceiling and the interface's case under Known Limitations.

Not measured on DSM 7.4, which the production NAS runs (the Virtual DSM runs 7.2.2): spksrc issue #7895 reports DSM
7.4.1 refusing a package update, before its scripts ran, over that package's own declared port ("package port
conflicts with others", 283). Its cause was not established, and the reporter had edited the package's metadata.
This package's `.sc` has declared its port since before 0.8.4, which the production NAS took as an upgrade; the first
upgrade from a build that declares the range to another is the check.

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

### A failed rule deletion still orphans the rule on removal

`Ui/Services/WebSiteHostingService.cs`. `RemoveInstanceAsync` now restores the reverse-proxy rule when the
configuration removal fails, so a failed removal no longer strands a running site with nothing routing to
it. One hole is left open, on the other branch: deleting the rule is **best effort**, so if DSM refuses the
deletion the removal continues, the configuration is removed, and the rule stays behind — orphaned and
invisible to this application, which is the state the compensation elsewhere exists to prevent.

That is a deliberate trade rather than an oversight: failing the removal instead would make a site
impossible to delete for as long as DSM refuses, which is worse for the user in front of it. Closing it
properly means somewhere to record "this rule is known to be stale", which does not exist today. The
`ReverseProxyDeletionFailed` log line is the only trace.

Worth re-reading against a real deployment now that PR #57 landed: the scope disposal defect made
`DeleteReverseProxyRuleAsync` report failure for deletions that had in fact succeeded, so this branch was
being taken constantly and for the wrong reason. How often it fires for a *real* DSM refusal is unknown.

Also unverified, and it decides how the restore behaves at the edge: whether `SYNO.Core.ReverseProxy`
accepts a create for a rule that already exists. The restore is guarded on the deletion having succeeded
precisely so it never has to find out.

### The .NET release lookup cannot be cancelled, and owns its own HttpClient

`Tools/Runtime/DownloaderService.cs`. `ProductCollection.GetAsync()`, from
`Microsoft.Deployment.DotNet.Releases` 1.0.2, has three overloads — `()`, `(String)` and `(Uri)` — and
**none takes a `CancellationToken`**. It also builds its own `HttpClient` rather than taking one, so it sits
outside `IHttpClientFactory` and outside any policy configured there. The solution configures none anyway:
no resilience handler, no retry, nothing.

The consequence is not the failure that revealed this. A deployment on 2026-09-21 showed the call refused
in 50 ms — the process's first outbound connection, an `EAGAIN` on connect — and the caller reported it
cleanly. **A refusal is the harmless shape.** A hang is the one that hurts: the token checked before the
call is the only cancellation point, so a stalled connection holds the dialog open and closing it stops
nothing.

Closing this means either wrapping the call so a timeout can be imposed from outside, or replacing the
library call with a direct fetch of the release index through the application's own client, where a timeout
and a policy would apply. The second is more code and takes on a format the library currently owns.

**Left undecided, deliberately:** whether to retry that call at all. The same deployment succeeded on the
next attempt eight seconds later, so a single retry would have made the incident invisible — which is an
argument for it and against it. Hiding a transient network condition is a product decision, not a
correctness one.

### Validation stampede on a cold cache

`Ui/Services/DsmSession.cs`. `_validationLock` is per-instance while `IDsmSession` is Scoped, so on a cache
miss several concurrent requests for one user can each call `SYNO.Core.User`. Bounded and infrequent since
PR #39 introduced the shared cache; per-SID locking would need a semaphore dictionary with lifetime
management. Noted in the code.

### Cosmetic: the status code page reports `errorCode: 500` whatever the status

`Ui/Endpoints/ErrorEndpoints.cs`. `HandleStatusCode` builds `new ApiResult(false, …)` without an error
code, so the JSON branch always serialises `ApiErrorCode.Failure`, including on a 404. `ApiErrorCode`
already carries `NotFound`, `Unauthorized`, `BadRequest` and `Forbidden` at their HTTP values, so the
status could simply be mapped.

Pre-existing but unreachable until the re-execution was fixed, and still harmless: every client path in
`HttpClientExtensions` and `Ui.Client/Services/AuthenticationService.cs` short-circuits on
`IsSuccessStatusCode` before reading the body, so nothing consumes the field. The message wording is wrong
for the same reason — "Resource not found" on a 403 — and both are the same one-line fix.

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
regardless. Currently harmless — `Program.cs:111` registers the service without a directory, so both
resolve to the same place — and it only diverges under tests, which do supply one.

### The installed package keeps all three runtime archives

`src/scripts/build-spk.sh` downloads the three architectures into `package/runtimes/downloads` and tars the
whole `package/` directory. `install_dotnet_runtime` (`common-functions.sh`) extracts the one matching
`uname -m` and removes nothing, so the NAS keeps all three archives — 46.6 to 49.4 MB each in the last
local build — plus the release metadata, for as long as the package is installed.

Removing them must keep the one matching `uname -m`, or record its version elsewhere: `backup_runtimes` reads from it
which runtime the old package bundled, and without it an upgrade keeps that runtime beside the new one.

### Signing in over plain HTTP succeeds on the server but the user stays on the login page

Measured on the Virtual DSM on 2026-10-26: opened as `http://<nas>:5000/adwh/login`, a sign-in succeeds server-side,
yet the next request carries no session. The session and binding cookies are `Secure`, and browsers refuse to store a
`Secure` cookie received over plain HTTP, so the navigation guard sends the user back to the login. Over the HTTPS
port it works. DSM's own "redirect HTTP to HTTPS" setting (`enable_https_redirect`) does not help: measured in a real
browser, it redirects DSM's desktop (a script in DSM's page; nginx's generated configuration has no 30x) but not
`/adwh/login`. The cookies stay `Secure`: the session must not travel in clear.

Remedy: the login page detects non-loopback plain HTTP (`http://localhost` is a secure context and keeps working) and
shows a card with a button to the HTTPS version on DSM's port, which the host page passes to the client as
`ADWH_DSM_HTTPS_PORT`. Not covered: the card is client-side, so it appears only once the WebAssembly runtime has
loaded over HTTP. And its button keeps the host the browser used but takes DSM's local HTTPS port, so behind a
router or a reverse proxy that publishes DSM's HTTPS on another port the link misses (`DsmHttpsEndpoint`; found in
review, reasoned from the code, not measured).

### Cosmetic: a region-qualified browser language falls through to `en-US` in `App.razor`

`Ui/Components/App.razor`, `ResolveCulture()`. When DSM's language is `def` — follow the browser, which
`SystemDefaults.DefaultLanguage` names as the default — or a code the converter does not map, there is no system
culture, and the first `Accept-Language` tag is compared as a whole against two-letter language names: `fr` matches,
`fr-FR` does not, and the page falls back to `en-US`. The comment there says it takes "the first 2 chars"; the code
does not. It only decides the server-rendered `lang`/`dir` until the client sets its own
(`Ui.Client/Services/CultureManager.cs`). How often real installs run with `def` has not been measured.

### Cosmetic: a server that never answers reads differently on each screen

The login page and the overlay's elapsed-seconds line cover the waits; what follows a wait that ends badly does
not read the same everywhere. Read from code, not measured:

- **Home and the dialogs** catch the browser giving up, but their toast or error dialog shows the exception's own
  message, which is English and technical whatever the UI language.
- **The licenses dialog** never fails: `LicenseService` swallows each file's failure, so the dialog opens empty,
  and keeps that empty list until the page reloads (`_loadLicensesTask`).
- **The installed-runtimes dialog** has its own inline indicator (`IsLoading`), without the elapsed seconds.
- **Signing in, then no answer on the way to the home page.** The guard sends back to the login page, but Blazor
  keeps the login page's instance when the route lands on the page already shown, so it runs no check of its own
  and says nothing: the form is back after the overlay, without a word. Reasoned from the Router's code, not
  measured; it needs the server to stop answering between a successful sign-in and the next request.
- **A guard overtaken by another navigation** still sends to the login page once its own check fails, the same as
  before for a check that answers "not signed in". The overlay covers the page meanwhile, so only the browser's
  back and forward buttons can start a second navigation.

### The UI language changes between the login and the next click

Seen in a browser on 2026-10-23, with the FluentUI 5 branch, though none of the culture code differs from
`main`:

- **Right after login**, the UI renders in the DSM account's language. The console logs "Culture resolved
  from login response: en-US".
- **At the next click**, the labels switch back to the system language (fr-FR) without a reload.
- **Meanwhile**, `<html lang>` stays `en-US`.

Suspected, not verified: `CultureManager.InitializeFromLogin` sets the culture inside the login handler's
async flow, while Blazor runs each later event under its own captured context. Whether 4.x behaved the same
was not measured. Under FluentUI 5, the switch also reordered the home grid's columns until every column got
a `ColumnId` (`UiSourceAuditTests` now requires one).

### A localized string still reaches a logger

`Ui/Services/WebSiteHostingService.cs`. PR #60 moved the one call it found off a localized string and said the
class was closed; two kinds of call were missed, both logging a message the `localizer` built:

- **Autostart**, line 368: `StartEligibleSitesAsync` logs `SitesFailedToStart` (EventId 1800014, Warning) with
  `String.Join(", ", failures.Select(f => f.Message))` — `LK.Error.SiteNotFound`, `LK.Error.OperationFailed` and
  the lifecycle manager's own. Measured on the Virtual DSM on 2026-11-03, DSM's system language left at its
  default: written in English. Not measured with a French system language.
- **Creating, updating and removing a site**, lines 95, 104, 185, 194 and 472: the permission and reverse-proxy
  failures log the `ApiResult.Message` their helpers built, in the language of the browser that asked. Measured
  the same day: `ReverseProxyUpdateFailed` (1800006, Error) written in French for a French browser.

A log line's language then depends on who triggered it, which defeats searching the archive for a message.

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
- The re-check throttle answered 429 through DSM's nginx while the login stayed unthrottled (2026-10-26).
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
- A login gives DSM 10 s (`DsmLoginTimeoutSeconds`) before the diagnostic runs, and the browser waits 25 s, enough
  for both; `AuthenticationServiceTests` asserts the sum. Measured on the Virtual DSM (7.2.2) on 2026-10-27 with
  DSM's web API frozen (`synoscgi` stopped with `SIGSTOP`): before, DSM's own nginx ended the call after 60 s and the
  `/adwh` proxy answered 504; now the login answers `DsmUnreachable` after 13 s, including when the frozen call is
  the first `SYNO.API.Info` handshake, and Chrome shows the diagnostic. DSM took 4.5 to 6.6 s to refuse a wrong
  password, which is why the budget is not shorter: at 5 s, two refusals in three ran the diagnostic. Other DSM
  calls have no budget of their own.
- A login whose budget runs out after DSM accepted the password leaves that SID live on DSM, and unbound here,
  until DSM expires it, as any transport failure at that point already did (read from the code, not measured).

## Tooling and dependencies

### `compare-logs.sh` cannot see most of what reading a log by hand found

`src/scripts/compare-logs.sh` has still not run on a real archive. It was measured on 2026-09-27 against
synthetic archives in the production format — `appsettings.json`'s template and filters, the
`LogDownloadService` layout — each result reproduced by a second agent trying to refute it:

| Hand-found defect | What the script shows |
|---|---|
| #57 update failing on a sync scope disposal | lead only: section 3 lists the ERR id, never the exception |
| #60 §1 ACL success line naming the wrong path | invisible, unless the ids happen to be new |
| #60 §2 cache hit indistinguishable from a DSM call | invisible, unless the ids happen to be new |
| #60 §3 warning in French | lead only: section 3 lists the WRN id, never the text |
| #68 release lookup refused 50 ms after its first connection | lead only: no timestamp or exception text |
| #38 logout call shape | surfaced: a new id in section 1 |
| #39 validation cache resetting every request | invisible in its real condition, defect on both sides |

The mechanics behind that, each checked against the script:

- **Section 4 never finds the application's boot in production.** It brackets on the literal
  `Application started`, which `Microsoft.Hosting.Lifetime` writes at Information and `Microsoft: Warning`
  filters out. The only such text left is a hosted site's own stdout relayed as 2500002, so the section
  brackets site boots. The application's boot runs from 2800004 `ResolvingConfigPath` to 1800010
  `HostingServiceStarted`. Since 0.7.0 (#76) it opens one line earlier, with 3000001 `ApplicationStarting`.
  That line also names the build (`x.y.z+<sha>`), which is the bracket section 4 needs and the way to tell two
  archives apart. Its position comes from reading `Program.cs`: no real archive has shown it yet.
- **Section 5 times DSM calls, not requests.** Production logs no request duration. The `Nms` pattern
  catches 2000001 `ApiRequest`, the 1600019 timeout setting and relayed site output, and `cut -c1-150` cuts
  each line before the API name and the duration. The comment saying PR #39 "looked exactly like this" is
  false.
- **Section 2 drops rows silently** past `head -12`, ranked by absolute delta, so a 0 → 1 error sinks under
  high-volume noise. An id that disappeared prints with no name: `name_of_id` reads only the new log.
- **Section 3 drops** WRN/ERR/FTL lines with no numeric id, and matches the level text anywhere in the
  line, so a hosted site relaying `[ERR]` is counted under 2500002, while that site's own errors arrive as
  2500002 at Information and are never counted.
- **`collect()` reads only `*.txt`**: `install.log`, `service.log`, `application.log` and the debug log are
  never read. Paths with spaces break its `xargs`.
- **The no-argument mode orders by modification time**, which a plain `cp` resets, and ignores the timestamp
  the archive name carries; it skips directories although its comment says "whatever their form".

Until those are fixed, a real review needs by hand: the 2800004 → 1800010 block of each archive (3000001 →
1800010 from 0.7.0, its first line naming the build); each
section-3 id opened with its exception and the lines before it; WRN/ERR lines without an id; 2500002 lines
carrying `fail:` or `warn:`; the arguments of log lines checked against reality; and `package-logs/`.

### `update-nuget.sh` raises every major, and the analyzer's compiler with them

`src/scripts/update-nuget.sh` runs `dotnet outdated -u` with no version lock. Run on 2026-10-23, it took
FluentUI to 5.x — an API rewrite the client did not then compile against — and `Microsoft.CodeAnalysis` in
the analyzer project to the newest Roslyn, which must stay at or below the compiler of the SDK CI installs:
above it, the analyzer is refused with CS9057 and no ADWH rule applies (comment in
`Askyl.Dsm.WebHosting.Analyzers.csproj`). Both were put back by hand in PR #72. FluentUI has since moved to
5 on purpose, but the script will take the next major the same way. CS9057 was a warning that let the build
pass with every ADWH rule disabled; with warnings now fatal it should stop the build instead (inferred, not
yet observed). `--version-lock Major` and an
exclusion for the analyzer's Roslyn packages would make the script safe to run unattended. The file also has
no execute bit, so it runs as `sh ./src/scripts/update-nuget.sh`.

### FluentUI 5: what the tests cannot see

The UI moved from 4.14.5 to 5.0.1 in 0.8.0. What the move taught is in `technical-architecture.md`,
*FluentUI 5 Notes*. The maintainer looked over the running application, locally and on the NAS, on
2026-10-24. Neither that nor the tests settle these:

- **Browser baseline.** The `FluentSelect` dropdown and tooltips rely on CSS anchor positioning, which needs
  Chrome 125, Firefox 147 or Safari 26, or a polyfill the application does not ship.
- **Upstream #5516.** `FluentDataGrid` never unregisters its key listener, and the file and releases dialogs
  create and dispose a grid on every opening.
- **A locally built SPK can ship a stale FluentUI.** The SDK reconverts a DLL to webcil only when the DLL is newer
  than the previous output, so a package upgrade can leave the old version in `obj/Release/.../webcil/publish`.
  `build-spk.sh` publishes from that folder without cleaning it. `WebAssemblyOutputTests` covers the Debug
  build only. CI release builds start from a clean checkout and are not affected.
- **Built-in strings no test renders.** `FluentUILocalizer` translates FluentUI's strings, and
  `EveryFluentUIStringTheScreensAskFor_HasAFrenchTranslation` requires a French entry for every key the
  rendered screens ask for. A string only a screen without a rendering test asks for, such as the grid's
  column menu, can still show in English.
- **The data grid's loading spinner never shows.** `AutoDataGrid` gives `FluentDataGrid` its rows through
  `Items` and sets neither `Loading` nor an `ItemsProvider`, and FluentUI renders `LoadingContent` only for one of
  those. Observed on the Virtual DSM on 2026-11-02: across a sign-in, the home page load and the framework
  installation dialog (opening, installing, uninstalling), no spinner appeared in a grid; every wait showed the
  loading overlay's. Either wire `Loading` or delete the template.

### No release has ever been published

The `release` job in `.github/workflows/build.yml` runs on a `v*` tag only, building the SPK with
`build-spk.sh` and attaching it to a GitHub release. On 2026-10-23, `git tag` and `gh release list` both
returned nothing. The job has therefore never produced a release, and the clean-checkout path it describes is
untested end to end. Versions are now bumped in every pull request that ships (AGENTS.md §12), and each build
names its commit (#76). That makes builds traceable, but not published. Tagging is the maintainer's call,
when a version is to be released.

### Low: `update-version.sh` accepts a version that does not go up

`src/scripts/update-version.sh` checks the `x.y.z` format only. A typo that repeats or lowers the current
version passes silently. Under the bump-per-pull-request rule, that is a pull request that looks bumped but
is not. Comparing against the current `<Version>`, which the script already prints, would close it.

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

`ProcessHandle`, `ProcessTerminator`, `DownloaderService`, `RequestTrackingMiddleware` and the six
controllers have no tests. `AuthorizeSessionAttribute` gained them alongside its status code fix — the
pass-through, both refusal paths and the cancellation token it forwards. The two FluentValidation validators are exercised indirectly through service tests but not
directly. `ProcessRunner` and `ErrorEndpoints` gained tests in PRs #32 and #33. Component rendering tests exist since
the FluentUI 5 migration (`ComponentRenderingTests`, with bUnit): Login, Home, NotFound, the website and
licenses dialogs, and the message boxes. FileSelection, DotnetVersions and AspNetReleases are not rendered by
any test.

`ResourceCompletenessTests` hardcodes `fr-FR`, so a newly added culture would be silently untested for key
parity — which undercuts the "drop in a `.resx`, zero code changes" story.

`OperationTimerTests.UsingScope_WithEarlyReturn_CallbackInvoked` asserts that a 5 ms sleep measures at most
100 ms. It measured 106 ms once on a loaded machine on 2026-10-26, and passed on the next two runs: an upper
bound on wall-clock time is a flake waiting for a busy CI runner.

`DsmConnectionChecksTests.ConnectAsync_AClosedPort_ReportsPortRefused` and the constructor of
`DsmConnectionDiagnosticServiceTests` reserve an ephemeral loopback port, release it, and expect nothing to listen
there when the check runs. Anything that asks for port 0 in between, another test included, can be handed that
port, and the check then reports something other than a refusal. Not seen to fail yet. The fix a review proposed,
keeping the socket bound without listening, was measured on macOS to time out instead of refusing, so it is not one.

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

**A design opinion, not a defect.** The assessment argued that the dual server/client service
implementations are coupling described as abstraction. The supporting facts hold — prerendering is
disabled, so no component can bind to a server-side implementation, and
`Ui.Client/Services/FileSystemService.cs` implements one member as `NotSupportedException` — but whether
that warrants restructuring is a judgement call, not something to fix.

**Features live in the README roadmap:** health checks and real liveness, per-site log separation,
auto-restart on assembly change, bUnit component tests, `DownloaderService` integration tests,
configuration migration, certificate management, Web Station integration, and Package Center submission.

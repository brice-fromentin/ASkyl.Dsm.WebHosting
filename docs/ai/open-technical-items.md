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
were checked on 2026-12-16, against its branch and on the Virtual DSM. Those 0.9.0 rewrote were checked in two passes: the
Interactive Server migration's on 2026-12-17 against its branch, before its acceptance on the Virtual DSM; the
fresh-review fixes', rewritten or added, on 2026-12-20 against `33dddb7`, before their acceptance on the Virtual DSM.

## Security

### A hosted site holds the admin UI's identity

`SiteLifecycleManager.CreateProcessStartInfo` sets no `UserName`, so every hosted site runs as the package user
(`conf/privilege`, `run-as` `package`, `join-groupname` `http`), like the admin UI. A hosted site that gets
compromised — the part of the package exposed to the internet by design — can therefore become the admin UI, and
through it whoever next signs in as a DSM administrator. Three paths, one class (OCR's fresh review, H1): finding one
of them is not fixing it.

- **File replacement.** Measured on the Virtual DSM (7.2.2): the admin UI's directory and assembly belong to that
  user, so such a site can replace the admin UI's assembly, or a framework file under `var/runtimes`, which then runs
  at the next start and receives the administrator's DSM password at the next sign-in.
- **Port takeover, no restart needed** (reasoned from the code and scripts, not measured). Not being dumpable stops
  `ptrace` and `/proc/<pid>/mem`, not signals: the site's code kills the admin UI and listens on `127.0.0.1:64000`
  itself, and DSM's `/adwh` alias serves its page at the interface's own URL, under DSM's certificate, to the next
  administrator, who types the DSM password and OTP into it. Until 0.9.0 the alias also passed DSM's own `id`, `did`
  and `_SSID` cookies to the port (measured on 2026-12-20, `dsm-api-notes.md`), which would have made the takeover
  immediate for any administrator signed in to DSM, and `start-stop-status` then refused to start the real interface
  while the squatter held the port.
- **Exposure between sites, and beyond** (reasoned, OCR). Sites are dumpable again after `exec`, so each can read the
  others' memory and `/proc/<pid>/environ`; `websites.json` holds every site's environment variables in clear, and
  owner-only since 0.9.0 still means every site; `join-groupname` `http` lets every site read whatever DSM's `http`
  group reads on the NAS, other web content included.

DSM 7.2.2 leaves no way to separate a site from the admin UI under one account, measured on 2026-12-16
(`dsm-api-notes.md`): a third-party package cannot be granted root (code `319`), DSM gives every file of the package
to the package user whatever owner its archive records, and the kernel has no user namespaces, so no sandbox can run
a site under another identity.

What is closed:

- **The running admin UI's memory** (0.8.6). Until then any process of the package user read its `/proc/<pid>/mem`,
  administrators' DSM session ids included, the kernel having no Yama; the admin UI now marks itself not dumpable at
  startup in production, and the same read is refused (measured before and after). `ProcessHardeningTests` checks it
  on Linux (0.9.0); it has never run yet, macOS skipping it.
- **DSM's session at the port** (0.9.0, `16d53be`): the alias forwards only the package's own cookies
  (`technical-architecture.md`, *Nginx Reverse Proxy Integration*; measured with the filter on DSM's nginx).
- **A squatter left in place** (0.9.0, `3058bc8`, `c8ab4b3`): a start, an upgrade and a fresh install stop a process
  of the package's own user holding `64000` that is not the interface (*A port of the package's range taken after the
  fact*). It holds against a naive squatter only: one that hides its `/proc/<pid>/fd` (not dumpable) or carries the
  interface's dll name in its command line is spared, and the check refuses as before; a respawning one can take the
  port back once the interface listens.
- **The warning where the decision is made** (0.9.0, `cc00322`): the README's installation section and the add-site
  dialog say that a hosted site runs with the interface's rights, so host only applications one would trust with a
  DSM administrator account; the wiki's Known Limitations too.

What stays: the takeover while the package runs, the file replacement and the exposure between sites. The structural
fix is a second account: for instance a small companion package with its own user, which starts and stops the sites
on the interface's request over a local socket (checked with `SO_PEERCRED`), the folder grants going to that user;
the interface's files and port then stay out of the sites' reach, at the cost of one more process, to be measured
against the least-overhead goal. A smaller step, granting site folders to the package's own user instead of the `http`
group so `join-groupname` `http` can go, could not be measured on 2026-12-20: the replayed `SYNO.Core.ACL` `set`
returned a task whose `status` answered `6206` with nothing applied, for an `http` control too, so the call shape was
wrong, not DSM's answer; the `http` group stays until that call is replayed the way DSM's editor sends it. The
maintainer decides.

### Every sign-in through the package is one DSM client

DSM sees every sign-in through the package come from loopback, which its Auto Block exempts (measured on 2026-10-31,
`dsm-api-notes.md`). A guesser therefore meets DSM's Account Protection, which after five failures refuses the account
to every client that never signed in with it, for 30 minutes by default (measured on 2026-12-16), and the package's
own throttle, never Auto Block's ban of the address after 10 failures in 5 minutes. Since 0.9.0 the throttle has two
windows per client address, 5 attempts a minute and 20 failed sign-ins an hour; a success spends none of the hour, so
an administrator who signs in often never meets it, and the hour's refusal has its own message, "blocked for up to an
hour" (`LoginRateLimitPolicy`, `AuthenticationService`; `75ff093`, `56fed8e`). Behind one shared address (a front
proxy, a NAT), 20 wrong passwords from anyone block every administrator behind it for up to an hour (reasoned; the
wiki's Known Limitations says so). Attempts that overlap can pass the hour: it is read without spending a permit, so with one
failure left, five wrong passwords sent at once all reached DSM (measured by the last re-review, in the test host);
the minute window bounds the overshoot, to about 29 failures an hour (reasoned). That is still 480 failed attempts a
day per address, spread over as many accounts as the guesser likes, where DSM's own page bans an address after 10, and a
caller with many addresses (an IPv6 prefix) gets one allowance each. The hourly window is not measured on the Virtual
DSM. Possible next steps, the maintainer's call: key IPv6 clients by prefix, or keep a ban list of the package's own.
The entry went missing in an earlier rewrite while *Still open* below kept pointing to it (found by the fresh review).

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

Since 0.9.0 every open login page holds a server-side circuit (a DI scope, a renderer, its components) for as long as
its WebSocket lives, plus Blazor's default `DisconnectedCircuitRetentionPeriod` of 3 minutes after it drops; under
WebAssembly a visitor cost the server nothing between requests. Nothing bounds how many a client may open: the login
and re-check throttles limit attempts, not circuits, and Kestrel's `MaxConcurrentUpgradedConnections` is unlimited by
default (`Program.cs` sets only `MaxRequestBodySize`, 4 KB since 0.9.0, which never applies to an upgraded connection).
Measured on the Virtual DSM (a pre-release build of 0.9.0, one run): the admin process's RSS was
174.0 MB with one signed-in tab and 183.3 MB with three, about 4.6 MB per extra circuit, so a script holding
thousands of WebSockets grows the admin UI's memory on a NAS that also runs the hosted sites. A one-line bound exists,
`builder.WebHost.ConfigureKestrel(o => o.Limits.MaxConcurrentUpgradedConnections = N)`, at the price of a hostile
client being able to fill the slots and lock administrators out; a cap per client address would avoid that, at the
cost of a counter in `CircuitActivityGate`. The maintainer decides; found in the final review of the migration.

### The circuit gate starts at the first root-component update

`CircuitActivityGate` is wired when the circuit applies its first root-component update, not when the connection
opens: hub calls a client sends before that update run without it (measured by the last re-review on 15 circuits in
the test host). Nothing reachable was found in that window: no component has rendered yet and the application
exposes no `JSInvokable` method. It predates the fresh review. Re-check it whenever a `JSInvokable` method or a hub-level
handler is added.

## Reliability

### Uninstalling leaves the sites' reverse-proxy rules in DSM

`preuninst` stops the application, and nothing removes the rules created for sites. Measured on 2026-11-02:
after an uninstall with two sites configured, both rules were still in DSM, answering 502 for their host
names. A reinstalled package does not list them, but recreating a site with the same host name, public port and
protocol reuses the rule (`LogReverseProxyAlreadyExists`), taking it over with the site's name, settings and assigned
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
the rules out of step with the sites, reported in the log alone (`LogFailedToCreateReverseProxyRule`,
`LogFailedToUpdateReverseProxyRule`, `LogFailedToDeleteReverseProxyRule`):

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

### A port of the package's range taken after the fact

The installation and the upgrade refuse while another service holds `64000` (`technical-architecture.md`, *Port
Configuration*), and since 0.8.6 a start does too, unless, since 0.9.0, the holder is a process of the package's own
user other than the interface: such a holder can only be a hosted site's code, and the start stops it and names it in
`service.log` (*A hosted site holds the admin UI's identity*); since 0.9.0 too, the upgrade and a fresh install stop
such a holder the same way, named in `install.log` (`c8ab4b3`). A start also fails when the interface dies before
listening: Package Center reports the failure rather than a package running with nothing behind it (measured on DSM
7.2.2, code `272` both ways). The reason is in `service.log` and `application.log`, which only SSH reaches while the
interface is down.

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

This is not a parameter that was forgotten. Those paths end in `SiteLifecycleManager.StartAsync()`, which
takes no token, and `StopAsync()`, whose token bounds the stop itself (cancelled, it kills the process at
once) but not its wait for the site's lock. Handing the token to that wait would be one argument; what
remains to decide is whether a caller that gives up, a closed tab for instance, should abandon a start or a
stop the administrator asked for.

### Validation stampede on a cold cache

`Ui/Services/DsmSession.cs`. `_validationLock` is per-instance while `IDsmSession` is Scoped, so on a cache
miss the circuits and requests of one session (several tabs, the host page and its circuit) can each call
`SYNO.Core.User`, at worst once per scope. Bounded and infrequent since PR #39 introduced the shared cache; per-SID
locking would need a semaphore dictionary with lifetime management. Noted in the code.

### The version format check on uninstall is a path guard, not a message

`Ui/Services/RuntimeService.cs`. `UninstallFrameworkAsync` interpolates the caller's version
straight into three paths it then deletes recursively — `host/fxr/{version}` and the two `shared/…` trees.
A previous version of this entry said the value "never reaches a URL or a file path", which is true of
install and false here, and it filed the check as cosmetic. **Do not remove `IsValidVersionFormat` from
that method in the name of symmetry with install.** It is the first of two things standing in front of a
`Directory.Delete(path, recursive: true)`.

Measured, both layers:

- `IsValidVersionFormat` is `RuntimeService`'s `VersionPattern`, which server and client shared from 0.8.0 until
  0.9.0 left only the server.
  - **Accepts** `10.0`, `10.0.1` and a prerelease suffix of dot-separated `[0-9A-Za-z-]` identifiers. The
    previous `^\d+\.\d+(\.\d+)?$` refused previews and release candidates, which made them impossible to
    install since #67 and to uninstall ever.
  - **Rejects** `..`, `../../etc`, `10.0/../..`, a slash, dot-only or empty identifier inside the suffix,
    whitespace and shell punctuation (theory tests in `RuntimeServiceTests`).
  - **It ends in `\z`.** The old `$` also matched before a final newline, so `"10.0\n"` passed. That was
    measured when the tests were written, and it contradicts what this entry used to claim.
- `DeleteVersionFolders` throws before deleting anything unless the version is a single folder name: no
  separator, not rooted, not `.` or `..` (the `DeleteVersionFolders_*` tests, seen to fail without it).

So there is no gap today. The entry is kept because the reason there is none was recorded wrongly, and a
reader acting on the old wording would have deleted a control believing it formatted an error string.

Install now validates the format too, which was the original cosmetic half: a malformed version used to
travel as far as `GetReleaseByVersionAsync`, match nothing, throw, and return "operation failed" instead of
naming what was wrong with the input. Nothing about that path touches the filesystem — the downloaded file
name comes from the matched release object, never from the string the caller typed.

### Uninstalling a preview runtime leaves its .NET runtime on disk

`Ui/Services/RuntimeService.cs`. `UninstallFrameworkAsync` deletes `host/fxr`,
`shared/Microsoft.AspNetCore.App` and `shared/Microsoft.NETCore.App`, all three under the ASP.NET Core version it is
given. Measured on 2026-12-15 against the official `releases.json` of channels 6.0 to 11.0: no stable release numbers
its .NET runtime apart from its ASP.NET Core (132 releases), while every channel's previews do (3 to 9 each); 9.0.0-rc.2,
for instance, ships runtime `9.0.0-rc.2.24473.5` with ASP.NET Core `9.0.0-rc.2.24474.3`. The version pattern and the
releases dialog both accept previews, and `RuntimeService.DeleteVersionFolders` logs a missing folder and goes on, so
uninstalling a preview removes its ASP.NET Core and leaves its .NET runtime and its `hostfxr` behind. Reasoned, not
measured: a left `hostfxr` that is the highest one stays the one the `dotnet` muxer picks for every application.

**Fix chosen by the maintainer, postponed (2026-12-15):** read the runtime's version from
`shared/Microsoft.AspNetCore.App/{version}/Microsoft.AspNetCore.App.runtimeconfig.json`
(`runtimeOptions.framework.version`, exact on a stable 9.0.18 measured locally), then delete that runtime and its
`host/fxr` unless another installed ASP.NET Core declares the same one; a test over a fake tree, proven by mutation.
Check first that a preview's archive declares its own runtime there: that means downloading one from Microsoft, so ask
first. Withdrawing previews from the installer was the other option, not taken. `dotnet-core-uninstall` is no way out:
Windows and macOS only, and it removes only what an installer put down.

### Signing in over plain HTTP succeeds on the server but the user stays on the login page

Measured on the Virtual DSM on 2026-10-26, with the WebAssembly client: opened as `http://<nas>:5000/adwh/login`, a
sign-in succeeds server-side, yet the next request carries no session. The session cookies are `Secure`, and browsers
refuse to store a `Secure` cookie received over plain HTTP, so the navigation guard sends the user back to the login.
Over the HTTPS port it works. Since 0.9.0 the cookie is set by the rotation endpoint, still `Secure`, so the same
reasoning holds (not measured on 0.9.0). DSM's own "redirect HTTP to HTTPS" setting (`enable_https_redirect`) does not help: measured in a real
browser, it redirects DSM's desktop (a script in DSM's page; nginx's generated configuration has no 30x) but not
`/adwh/login`. The cookies stay `Secure`: the session must not travel in clear.

Remedy: the login page detects non-loopback plain HTTP (`http://localhost` is a secure context and keeps working) and
shows a card with a button to the HTTPS version on DSM's port, which `DsmHttpsEndpoint` reads from the DSM settings
for each circuit since 0.9.0 (the host page passed it to the WebAssembly client as `ADWH_DSM_HTTPS_PORT` before).
The card used to appear only once the WebAssembly runtime had loaded over HTTP; it now renders as soon as the circuit
opens, its WebSocket going over plain HTTP as well. Not covered: its button keeps the host the browser used but takes
DSM's local HTTPS port, so behind a router or a reverse proxy that publishes DSM's HTTPS on another port the link misses
(`DsmHttpsEndpoint`; found in review, reasoned from the code, not measured).

### Cosmetic: a server that never answers reads differently on each screen

The login page and the overlay's elapsed-seconds line cover the waits; what follows a wait that ends badly does
not read the same everywhere. Since 0.9.0 a server that stops answering drops the circuit, and Blazor's translated
reconnection dialog covers every screen alike; what remains is a service that fails or never returns. Read from code,
not measured:

- **Home and the dialogs** catch a failing service, but their toast or error dialog shows the exception's own
  message, which is English and technical whatever the UI language.
- **The licenses dialog** never fails: `LicenseFileService` logs each unreadable file and leaves it out, so the
  dialog can open with some or all tabs missing.
- **The installed-runtimes dialog** has its own inline indicator (`IsLoading`), without the elapsed seconds.
- **A guard overtaken by another navigation** still sends to the login page once its own check fails, the same as
  before for a check that answers "not signed in". The overlay covers the page meanwhile and nothing dismisses it,
  so only the browser's back and forward buttons can start a second navigation (a browser without `closedby`,
  Chrome and Edge before 134, Firefox before 141, Safari before 27.3, closes the overlay on Escape, which lets the
  page's links start one too).

### Long polling is refused, by design

Since 0.9.0 the admin UI's circuit runs over WebSockets only: the host page starts Blazor with the WebSockets
transport (negotiation kept), and `Program.cs` answers 400 to any other request on the hub's path (`/_blazor`,
`BlazorHubTransportTests`). A proxy, firewall or network that blocks WebSockets between the browser and DSM therefore
leaves the interface unusable, with no fallback; what the browser shows then is not measured. Long polling is left
out on purpose: it would be a second transport carrying every circuit, never measured on the NAS. DSM's nginx
carries the WebSocket (measured on the spike: `101` on
`wss://…/adwh/_blazor`). Reopen only if a real network needs it, and measure long polling on the NAS first. The wiki
lists it under Known Limitations.

### Repeat visits are not measured

The migration's case rests on the first visit, measured on the Virtual DSM with an empty cache (201 KiB against
3,991 KiB). A repeat visit, where the WebAssembly client served its runtime from the browser cache, could not be
compared: with the Virtual DSM's self-signed certificate, Chrome caches nothing. Measuring it needs a certificate the browser trusts, on the Virtual DSM or another test host; it does not
change the decision, since the circuit's cost is the RSS, measured lower.

### A graceful stop signals the main process only

`SystemProcessHandle`: SIGTERM goes to the site's PID; only the kill that follows the site's shutdown timeout, or a
disposal, reaches the whole process tree (0.9.0, `7fb57ce`). A site whose main process exits on SIGTERM without
stopping its own children leaves them running. Read from the code; signalling the whole group gracefully would need
the site started in a process group of its own.

### The automatic restart cannot tell a crash from a deliberate exit

`SiteLifecycleManager.OnProcessExitedAsync` (0.9.0, `a18c8d7`) restarts an enabled site whose process exits without a
requested stop, after 5 s, at most 3 times within 10 minutes. Choices made there, the maintainer's to revisit:

- Any exit counts, code 0 included: an application that ends on purpose is started again.
- A start the administrator asks for (the **Start** button, an edit that starts or restarts the site) clears the
  count once its process is started, so the next unexpected exit is restarted again, from 1 of 3; the automatic
  restarts and a refused start (the site already running) keep it. The reset is the maintainer's decision
  (2026-12-20); keeping the count on a refused start was the implementation's choice, his to confirm.
- An edit that restarts the process during the 5 s wait, with **Auto start** off, cancels the pending restart and
  leaves the site stopped, since its live state says it is not running.
- A requested start that arrives between an unexpected exit and the handler taking the site's lock takes the dead
  process over, and that exit is then not logged as unexpected; the window is tiny.

### The home grid does not refresh by itself

A site that died, was restarted or was given up shows its last read state until the next load or refresh of the home
page; `GetAllWebsitesAsync` reads the live state then. A wedged process still reads as running (the README roadmap's
*Health Checks*). Read from the code.

### The environment variables field parses leniently

`EnvironmentVariablesField.Parse` (0.9.0, `2a94426`): a line without `=` is a name with an empty value, shown as
`NAME=` when the dialog is reopened, and a later line naming the same variable wins over an earlier one. Refusing
either would need a format rule the dictionary the field binds cannot carry: a store of the field's own, and one more
message. The field's `input` and `change` events in a real browser, and its look (no `AutoResize`), were only
exercised in bUnit; the next acceptance on the Virtual DSM checks them. A `null` dictionary in a hand-edited
`websites.json` throws in `Clone()` before any validation, as it did before.

### A site can still move its own address

Since 0.9.0 (`6595c0b`, `5c7ff84`) the variables field refuses the names that would replace the address or the
environment the package gives a site: `ASPNETCORE_URLS`, `URLS`, `DOTNET_URLS`, `ASPNETCORE_ENVIRONMENT`,
`DOTNET_ENVIRONMENT` and any endpoint of Kestrel's configuration, however spelt (each measured on ASP.NET Core 10 to
detach a site; the `*_PORTS` names and `Kestrel__EndpointDefaults__*` measured not to, so accepted). Two ways around
it remain, which no check can see:

- The site's own `appsettings.json` (a `urls` key, a Kestrel endpoint) still fixes its address: DSM's rule then
  forwards to a port nothing listens on, which the wiki warns about (*Hosting a Website*, step 1).
- A site saved before 0.9.0 with a now-refused variable keeps it and starts with it, since the rule runs only when a
  site is saved: its next edit is refused under the field until the variable is removed (read from the code).

### The runtime check reads roll-forward in part

`RuntimeService.CanRun` (0.9.0, `6a3f763`) applies .NET's roll-forward rule to the policy a site's
`runtimeconfig.json` declares, or to the site's own `DOTNET_ROLL_FORWARD`, which overrides it as .NET's host does
(`19ff156`; an empty value is read as unset, reasoned from hostfxr). Its limits, read from the code:

- An unknown `rollForward` value is read as `Minor`, where the .NET host refuses to start the application.
- A `runtimeconfig.json` with a `frameworks` array still falls back to the target framework's channel.
- The releases dialog's uninstall warning names the sites by channel (`RequiredFramework`), so a site declaring
  `Major`, which a newer major would still run, is named too: a false positive in a warning.

### A proxy in front of DSM that rewrites `Host` loses the circuit

Since 0.9.0 the hub accepts only the page's own origin, compared with the scheme `X-Forwarded-Proto` gives and the
browser's `Host` the alias forwards (`technical-architecture.md`, *Origin check*). Since 0.9.0 a proxy that ends TLS
and reaches DSM over HTTP keeps its circuits: seen over HTTP, the HTTPS origin of the same host and port is accepted
(`b15a2b5`, `BlazorHubTransportTests`; not measured through a real front proxy, nor QuickConnect). One that rewrites
`Host` still has its circuits refused with 403 where they used to open; the refusal is logged with the client address
and both origins (3000004, once per address and minute), so `compare-logs.sh` shows it. Reasoned, not measured.
Over HTTP/3 `$http_host` is empty and the alias falls back to `$host`, without the port; DSM 7.2.2's
nginx 1.23.1 has no HTTP/3 module (measured on 2026-12-20), so that path is not reachable there.

### Resolved by the fresh review (0.9.0)

Two independent reviews of the migration's branch (`a08c937`) found what these fixes close. Tracked items it closed, with the commit:

- **Saving a site under a name already taken read as "The operation failed"** (`13da277`): the name is checked
  against the sites in memory beside `ValidateRuleNotShared`, before any DSM write, answered `NameInUse` and shown
  under the name field until the name changes; the persisted check stays as the backstop.
- **A runtime's extraction froze the install dialog's counter** (`66ebbb8`): `Extract` runs through `Task.Run` inside
  the lock (`InstallFrameworkAsync_ExtractsOffTheCallersSynchronizationContext`). The uninstall's three recursive
  deletes still run on the circuit's thread: the same class of freeze, shorter (read from the code).
- **The log download gave up after one minute** (`33dddb7`): the archive no longer goes through the circuit or a
  JavaScript call; `GET logs/archive` streams it, so neither the one-minute limit nor the in-memory copies remain.
- **Two refusals by design read as failures** (`aa6bc1a`): both answer `Error_RuntimeKeptOnPurpose`, and a runtime
  folder that cannot be read is still reported as an error, never as "kept on purpose".
- **A sign-in whose administrator check ran out of time left its fresh SID live** (`80b8ee6`): each DSM call of a
  sign-in has its own budget since `1240fd5`, so the revocation now runs with its own after a timeout or a transport
  failure of that check; only the caller's own cancellation revokes nothing (`DsmSessionTests`).

A second review round of the fixes themselves closed, with the commit:

- **One budget for the whole sign-in** (`1240fd5`): handshake, login, administrator check, preferences and a
  revocation each get `DsmLoginTimeoutSeconds`, so a slow but alive DSM signs in.
- **The origin check refused the HTTPS page behind a TLS-ending proxy** (`b15a2b5`).
- **Anonymous refusals logged once per request** (`b7c84fa`, `32feea1`): the hub's origin refusals, the log archive's,
  the sign-in's and the re-check's throttles and the circuit gate's are logged once per address and minute, each in a
  bucket of its own, as the redemption's were; 3000004 now names the address and cuts both origins to 128 characters.
- **The hour counted successes** (`56fed8e`, `f65080c`): only a sign-in that fails spends one of the hour, and the hour
  has its own message.
- **Two copies of the session check** (`113a339`): the circuit gate and the log archive share one fail-closed method.
- **`Redeem`'s own expiry comparison untested** (`4eb1eb7`).
- **`LogEndpoints` numbered in another class's block** (`fac8a6f`): it owns 77000xx; the retired ids 1900002, 1900004
  and 1900005 are recorded in `WebSitesConfigurationService`.
- **The cookie filter half pinned** (`8b8569f`, `693389e`): every line is pinned, and `NginxAliasTests` runs the alias
  in a real nginx where one is installed (CI's first run proves it).
- **A deleted site could be restarted during its restart wait** (`70db26f`): a delete stops the site whatever it reads
  as.
- **The squatter stop at start only** (`c8ab4b3`): upgrade and install stop it too.
- **Variables that detach a site, and `DOTNET_ROLL_FORWARD` ignored** (`6595c0b`, `5c7ff84`, `19ff156`).
- **opencode's command wrappers** (`50dd740`): `timeout`, `awk` and `webfetch` now ask, since the first two ran any
  command they wrapped and a fetched URL could carry local values out in its query string.

### Measured, not defects (0.9.0)

Three findings, two of that review and one of its fix wave, were measured on the Virtual DSM (7.2.2) on 2026-12-20
and need no change. Recorded so that nobody proposes them again without new evidence:

- **Server GC stays.** Workstation GC (`DOTNET_gcServer=0`, checked in each process's environment and by its threads)
  saves nothing: the interface's median RSS was about 1.9 MB higher under it, in each of four runs, and a minimal
  hosted site's was the same within the spread (one run per mode). Likely reason, not measured: Server GC runs with
  DATAS since .NET 9, starting with one heap.
- **A killed interface leaves no orphaned site.** After `kill -9` of the interface its sites keep running on their
  ports, out of the interface's reach; both `synopkg stop` then `start` and a plain `synopkg start` left none of them
  behind (measured). Reasoned: DSM's systemd unit for the package kills
  its process group.
- **A refused circuit makes Blazor log no error.** The gate refuses by throwing, and `CircuitHost` has an
  unhandled-exception Error with a stack trace (`CircuitUnhandledException`, in the 10.0.16 assembly): the fix wave
  feared one such line per refused circuit, which anyone could repeat at will. Measured on a pre-release build of 0.9.0 (`80b8ee6`): a page
  with no session asked its circuit three times to show a protected page (client-side navigation, `accept.mjs
  refused-circuit`); the gate refused each, the browser went back to the login page with no reconnection dialog, and
  the log held one Warning 2900012 for the three, no Error and no stack trace line.

### Resolved by Interactive Server (0.9.0)

The admin UI moved from Interactive WebAssembly to Interactive Server. What
that closed, with the commit that closed it:

- **The first visit's download** (`027bba3`): the browser no longer downloads a .NET runtime. Measured on the
  Virtual DSM with an empty cache against 0.8.6, on the migration's final build: 201 KiB in 17 requests and 0.85 s,
  against 3,991 KiB in 107 requests and 1.6 s.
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
  0.9.0 both throttles run in the circuit and answer with a localized refusal, not a status code.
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
- Each DSM call of a login gets 10 s (`DsmLoginTimeoutSeconds`) before the diagnostic runs. Until 0.9.0 one 10 s
  covered all of them and the browser also waited 25 s, enough for both; since then the login runs in the circuit with
  no HTTP wait at all. `DsmSessionTests` asserts that a DSM answering each call after 9 s signs in, and
  that one hanging on any call ends on the diagnostic within that call's budget; a call hanging after slow ones can
  therefore end later than the 13 s measured below, with the shared budget. Measured on the
  Virtual DSM (7.2.2) on 2026-10-27, with the WebAssembly client and DSM's web API frozen (`synoscgi` stopped with `SIGSTOP`): before, DSM's own nginx ended the call after 60 s and the
  `/adwh` proxy answered 504; now the login answers `DsmUnreachable` after 13 s, including when the frozen call is
  the first `SYNO.API.Info` handshake, and Chrome shows the diagnostic. DSM took 4.5 to 6.6 s to refuse a wrong
  password, which is why the budget is not shorter: at 5 s, two refusals in three ran the diagnostic. Outside a
  sign-in and the session check, DSM calls have no budget of their own, the sign-out's revocation included.
- A session check that never reached DSM refuses access but keeps the session (0.9.0). Measured on the Virtual DSM
  on 2026-12-19, a signed-in administrator navigating with `synoscgi` frozen: one failed check at 10 s, then two
  diagnostic runs of 3 s, the second ending about 17 s after the freeze, with no second session check; once thawed,
  home opened without signing in again. Three slower paths remain, read from the code, not measured:
  - A tab already open when DSM starts to hang pays two timeouts on its first action: the circuit gate refuses after
    10 s without refreshing the report, so the login page, finding a healthy one, asks DSM again.
  - When the diagnostic still passes but `SYNO.Core.User.get` alone hangs, the login page asks DSM about the session
    as well: a second 10 s wait.
  - A signed-in browser that reaches the login page while an unhealthy report is kept and its re-check is refused
    (five a minute per address) sees the diagnostic instead of being sent home.
- A sign-in whose administrator check gets no answer, or none within its budget, revokes the fresh SID; DSM likely answers that revocation with
  the same 502, and the log then reads "DSM refused the session revocation (error 0)" (event 2900006), though DSM
  never answered (read from the code).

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
checks the arguments of log lines against reality, and reads the scripts' logs around any script error it counts.

Since the logs moved to the package's var folder (0.9.0), an upgrade keeps them: an archive downloaded after one also
holds the previous build's days, up to the 7 files kept, so its count changes and vanished ids mix both builds.
Reasoned, not measured. Trimming each set to the lines after its build's `LogApplicationStarting` (3000001) would remove
the overlap.

### FluentUI 5: what the tests cannot see

The UI moved from 4.14.5 to 5.0.1 in 0.8.0. What the move taught is in `technical-architecture.md`,
*FluentUI 5 Notes*. The maintainer looked over the running application, locally and on the NAS, on
2026-10-24. Neither that nor the tests settle these:

- **Browser baseline.** The `FluentSelect` dropdown and tooltips rely on CSS anchor positioning, which needs
  Chrome 125, Firefox 147 or Safari 26, or a polyfill the application does not ship. The loading overlay's message
  waits for the dialog's `toggle` event, fired from Chrome and Edge 132, Firefox 133 and Safari 26; below that it
  shows a second into the wait. Escape leaves the overlay open from Chrome and Edge 134, Firefox 141 and Safari 27.3
  (`closedby`); a browser without it closes it, and it stays closed until the wait ends.
- **The overlay's background (`shortcut:` in `LoadingOverlay.razor.css`).** FluentUI 5.1.0's `fluent-overlay`
  drops any background it is given (its `background` setter writes an empty attribute, which its attribute callback
  removes), so `Opacity` and `BackgroundColor` never apply. A scoped rule sets the host's `--overlayBackground` with
  `!important` instead. Remove the rule, and pass the dimming through `FluentOverlay` again, once a FluentUI release
  keeps the attribute: an open `fluent-overlay` then still carries its `background` attribute, which 5.1.0's setter
  removes. Its `--overlayBackground` cannot tell, since the rule pins it either way.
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
when a version is to be released. Since 0.9.0 the step also refuses a tag that differs from the version in the SPK's
`INFO` and publishes a SHA-256 file beside the SPK (`83ca1da`): tested locally on a built SPK with `gh` stubbed and
macOS's `tar`, never run on GitHub, whose runner has GNU `tar` and coreutils.

### Locked restores lean on a named SDK-internal package

Since 0.9.0 (`8e07a22`) every restore in CI runs in locked mode against the committed `packages.lock.json`. The Web
SDK adds `Microsoft.AspNetCore.App.Internal.Assets` (`blazor.web.js`) at the patch it bundles, and CI installs the
latest `10.0.x`, so the first SDK patch after a lock refresh would have changed the requested version and failed every
locked restore (reproduced locally: NU1004). The Ui project now names that package, `PrivateAssets="all"` as the
SDK's own reference had, which is the smallest change that keeps locked mode viable. Its costs, the maintainer's to
weigh:

- The package is Microsoft-internal by name. If a future SDK renames it, the named one stays unused and the SDK's new
  implicit reference fails the locked restore again; the weekly run would show it within a week.
- `blazor.web.js` stays on the named patch until `update-nuget.sh` moves it, whatever SDK builds.

The alternative most projects took is an exact SDK pin (`global.json` with `rollForward: disable`, and
`setup-dotnet` reading it), which every machine, IDE and agent then has to match. Without either, CI goes red at each
monthly SDK patch until someone regenerates the lock files.

### What only GitHub will prove

The CI changes of 0.9.0 were tested locally, with `CI=true` set on the command; these only the real runs will show:

- The weekly schedule fires from the default branch only, so after a merge, on the first Monday; GitHub may delay a
  scheduled run, and disables the schedule after 60 days without activity on a public repository.
- `CI=true` reaching MSBuild on the runner (documented as always set), and the lock files restoring on Linux with the
  SDK CI installs (reasoned: no runtime-specific section, and the one SDK-coupled package is named).
- `npm install -g markdownlint-cli@0.50.1` on the runner's Node.
- The release step on a real tag (above).
- `ProcessHardeningTests`, which skips off Linux: it has been seen neither failing nor passing, and its proof by
  revert needs a Linux run, CI's or the NAS's.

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

`ProcessTerminator` is tested on real processes (`ProcessTerminatorTests`, 0.9.0): SIGTERM ends a child with the exit
code .NET reports for it, 143; a process that already ended is left alone (without its exit check, the call itself throws
on `ESRCH`, seen by removing it; a stop is not at stake, since its callers check the exit first and `StopSiteAsync`
takes an `IOException` as stopped); and a refused signal throws its `IOException`, tested on init
only once a signal-0 probe shows the kernel refuses it, so never as root. `SystemProcessHandle` is tested only through
`ProcessRunnerTests` (its tree kill and its `Exited` event with the exit code, on real processes, 0.9.0); its graceful
stop, which logs and calls `ProcessTerminator`, runs in no test. `DownloaderService` is tested for its lookup
deadline, the file name it downloads to, the streamed write and the idle timeout, and, behind a fake server in
`RuntimeServiceTests`, the SHA-512 check. Its release lookup runs against a hand-trimmed copy of Microsoft's index
in the release library's schema (`Tools/Runtime/Releases/` in the tests: three channels, a preview one among them),
served on loopback because the library fetches with an HttpClient of its own: the channels and a channel's
releases sorted newest first from an index that lists them out of order, a release candidate kept, the chosen, configured or newest channel (the newest is the preview
channel when the index lists one), the file and hash taken for the machine's runtime identifier among musl and other
architectures, and a missing version failing before any download. No test reaches Microsoft's servers, by the
maintainer's choice, so a schema change upstream would show first in the product; on a machine with `http_proxy` or
`https_proxy` set, these tests send even loopback through the proxy, the library's HttpClient being out of reach.
The controllers and `AuthorizeSessionAttribute` are gone since 0.9.0 (`98e26c3`); the three access
checks that replace the attribute are tested (`AppRedirectTests`, the `Routes_*` tests in `ComponentRenderingTests`,
`CircuitActivityGateTests`), including the router rendering nothing for a navigation the guard refused
(`Routes_RendersNoPage_*`), and so is the log archive endpoint's own check (`LogEndpointsTests`). The models'
validation rules are tested directly (`WebSiteConfigurationTests`, `LoginCredentialsTests`, `ValidationMessageTests`),
and the forms' through `ComponentRenderingTests`. The forwarded-header trust that keys the throttles is tested through
the real pipeline (`ForwardedHeadersTests`), and the request body limit on Kestrel itself (`RequestBodyLimitTests`,
the only tests that run the application's host on Kestrel; one reaches Blazor's internal `CircuitIdFactory` by reflection, so a
framework update that renames it fails loudly). `ProcessHardening` is covered on Linux only (`ProcessHardeningTests`,
never run yet). `ProcessRunner` and `ErrorEndpoints` gained tests in PRs #32 and #33. Component rendering tests exist since
the FluentUI 5 migration (`ComponentRenderingTests`, with bUnit): Login and its validation, Home, NotFound, every
dialog (website, licenses, releases, file selection, and .NET versions over a runtimes folder of the package's shape),
the environment variables field, and the message boxes.

`ResourceCompletenessTests` checks key parity and empty values for every culture it finds a satellite `.resx` for
(only `fr-FR` today), so a translation dropped in is checked with no test change; finding none fails the run.

## Prerequisite for a roadmap feature

### Extract a user-supplied archive into a folder of its own

The README roadmap includes deploying an application from a compressed package. `RuntimeService` extracts
runtimes with `TarFile.ExtractToDirectory`, which refuses an entry or a link that would leave the target, but stops at
the refused entry and leaves every entry extracted before it on disk. Measured on .NET 10 during the review of the
fix (2026-12-18). A user-supplied archive should therefore go into a fresh folder that is deleted when extraction
fails, never straight into a site's folder.

## Notes

**Not a repository issue.** `src/Askyl.Dsm.WebHosting.Analyzers.Tests/` holds only gitignored `obj/`
output. Nothing in it is tracked, so no commit can remove it — it is local clutter, cleared with `rm -rf`.
The assessment listed it as a repository problem.

**Features live in the README roadmap:** health checks and real liveness, per-site log separation,
auto-restart on assembly change, bUnit component tests, `DownloaderService` integration tests,
configuration migration, certificate management, Web Station integration, and Package Center submission.

# Blazor Server Migration — Design

Approved by the maintainer on 2026-12-17, section by section. It moves the admin UI from Interactive WebAssembly to
Interactive Server and ships as one pull request, version 0.8.7. The implementation plan derived from this document was
executed on the migration's branch and has since been removed (the migration pull request's commits keep it); where
the code later disagrees with this design, the design is the one to correct.

## Why

The README roadmap asked for an evaluation against the product's criterion: the least RAM, CPU and disk on the NAS.
A spike (the smallest change serving the UI from the server with the real services) was measured on the disposable
vDSM against 0.8.6, the same procedure on both builds, one run each:

| Measurement | 0.8.6 WebAssembly | Spike, Interactive Server |
|---|---|---|
| Admin process RSS, idle, 3 min after a restart | 130.3 MB | 121.1 MB |
| after the first page loads | 168.2 MB | 162.0 MB |
| one signed-in tab, after 10 min | 182.4 MB | 179.5 MB |
| three tabs, after 5 min | 196.0 MB | 186.0 MB |
| no page open, 5 min later | 197.6 MB | 192.7 MB |
| SPK size | 168,096,256 bytes | 149,691,392 bytes |
| `admin-ui` unpacked | 59.6 MiB | 27.4 MiB |
| First visit, empty cache | 3,991 KiB, 107 requests, 1.6 s | 198 KiB, 16 requests, 1.2 s |
| Transport through DSM's nginx | none | `wss://…/adwh/_blazor`, `101`, no long polling |
| Package restart with a page open | nothing shown; the next click lands on the login page | reconnect modal at 1 s, automatic reload, login page at 8 s |

Gaps of 3 to 10 MB are within Server GC noise; the RSS does not fall when circuits expire. The conclusion is that a
circuit per tab costs no more than the WebAssembly client's API calls, while disk and network shrink sharply. Repeat
visits could not be compared: with the vDSM's self-signed certificate, Chrome caches nothing.

The spike also found defects that any migration must avoid: `DsmSession` kept the `HttpContext` (Kestrel recycles
it for later requests); clearing a cookie inside a circuit throws, which made the router guard fail open; and a
circuit-level gate refused the sign-out's own answer, which arrives after the SID is revoked.

## Scope

In: render mode, project structure, session, access control, culture, log download, removal of the Web API and
MVC, tests, vDSM acceptance, documentation. Out: anything else on the roadmap; long polling (refused on purpose,
below).

## 1. Architecture

- **One project.** `Askyl.Dsm.WebHosting.Ui.Client` is merged into `Askyl.Dsm.WebHosting.Ui`: components under
  `Ui/Components/{Layout,Pages,Dialogs,Controls,Patterns}` (namespaces `Ui.Components.*`), the remaining UI-level
  services under `Ui/Services`, one `wwwroot`. The client project leaves the solution.
- **Render mode.** `Routes` and `HeadOutlet` use `new InteractiveServerRenderMode(prerender: false)`: no
  prerendering today either, and no page runs twice.
- **Transport: WebSockets only.** The client sets `{ transport: WebSockets }` in
  `configureSignalR`, negotiation kept (skipping it made every reconnection attempt against a restarting server show
  Blazor's error bar, which only a failed negotiation avoids); the server, whose hub mapping offers no transport option, refuses any non-WebSocket request on
  the hub's exact path in a middleware after `UseWebSockets`. A proxy that blocks WebSockets gets a clear failure
  rather than a second, unmeasured transport.
- **What stays HTTP:** the host page (`App.razor`, statically rendered), the minimal endpoint `session/rotate`
  (section 2), the two existing minimal error endpoints, static assets.
- **What goes:** the seven controllers, `AddControllers`/`MapControllers`, `AuthorizeSessionAttribute`,
  `AddSession` and the distributed memory cache, the rate-limiter middleware (its two limits move into services),
  the client HTTP proxies, `AcceptLanguageHandler`, the UI's named HTTP clients, the `Constants/WebApi` routes, the
  WebAssembly packages, `'wasm-unsafe-eval'` in the CSP.
- **What stays:** the `Data/Contracts` interfaces, now implemented once (bUnit tests mock them), `DsmApiClient`
  and the DSM services, `WebSiteHostingService`, the `/adwh` path base.

## 2. Session

- **Cookie.** `__Host-ADWH.Session`: 32 random bytes, `HttpOnly`, `Secure`, `SameSite=Strict`, no expiry (lost when
  the browser closes, as today). It exists only after a successful sign-in.
- **Table.** A singleton `SessionStore`, over the already registered `IMemoryCache`, maps the identifier to an entry:
  SID, user name, DSM language and date and time formats. Sliding expiry of `SessionTimeoutMinutes` (30) on activity, as today. In memory: a package restart
  signs everyone out, as today.
- **Sign-in.**
  1. The login form, inside the circuit, calls `DsmSession.ConnectAsync`, under the login limit (5 per minute per
     client address, the circuit connection's address), now enforced in the service.
  2. On success the server stores the pending entry under a **one-shot ticket valid 30 s**, in the same cache with
     an absolute expiry, so nothing has to purge expired tickets.
  3. The component renders a hidden `method="post" action="session/rotate"` form holding the ticket and submits
     it with one line of JavaScript: the ticket never appears in a URL, so not in the browser history nor in
     nginx's access log. The ticket doubles as the endpoint's CSRF token.
  4. The endpoint **consumes the ticket atomically**, issues a **fresh identifier** (overwriting any cookie a third
     party planted), sets it with `ADWH.Device`, and redirects to the home page.
  5. That reload opens a new circuit, already in the user's language (section 4).
- **Inside a circuit.** When the circuit opens (`OnCircuitOpenedAsync`, which .NET 10 runs before the first render
  reaches the inbound activity pipeline), a circuit handler reads the cookies from the connection, when Microsoft
  documents the `HttpContext` as valid, and copies the identifier into the circuit-scoped `CircuitSession`. A
  reconnection does not re-read them: the table is the truth, and a new sign-in reloads the page anyway. Nothing in a circuit touches the `HttpContext` after
  that. `DsmSession` takes its SID and user from the entry; the DSM validation (cached `SessionValidationTtlMinutes`,
  failing closed) is unchanged.
- **Reload, new tab, reconnection** find the same entry.
- **Sign-out** revokes the SID on DSM, removes the entry (every tab loses it at its next activity) and reloads the
  login page. The remaining cookie maps to nothing and is overwritten at the next sign-in. The signing-out circuit is
  marked signed out, so what it still receives before the reload runs nothing and is not refused as an attack would be.
- **Removed:** `ADWH.Binding` and the binding logic; the rotation at sign-in replaces it.
- **Concurrency.**

  | Race | Answer |
  |---|---|
  | One ticket presented twice (double submission, replay) | atomic consumption: `Interlocked.Exchange` on the ticket entry's consumed flag; one request wins, the others are refused and sent to the login page |
  | Sign-out while another tab acts | atomic removal; the other tab finds no entry at its next activity; an operation already started completes, like an in-flight request today |
  | Sliding expiry written by two tabs | harmless: every write is "now" |
  | Double click on the login button | a circuit's events run one at a time, and the existing `IsWorking` guard drops the second |
  | Concurrent DSM validation | `DsmSession`'s existing lock and the shared cache; at worst one DSM call per circuit, as today per request |

  No `SemaphoreLock`: the exclusion concerns a single value, and a lock would queue every administrator's sign-in
  behind the others for the same guarantee.
- **Unchanged limit.** Cookies ignore ports: a hostile service on the same host name, another port, can read or
  plant cookies for ADWH, as it can today. `__Host-` stops subdomains, and the rotation defeats a planted cookie.
  Binding the ticket to the browser was considered and left out: it costs one more cookie against an attack that
  already requires a malicious DSM administrator.

## 3. Access control

Three checks, one source of truth: `CircuitSession` (entry present, SID confirmed by DSM through the cache).

1. **HTTP, before any circuit.** `App.razor` redirects any non-public page to `/login` when the cookie maps to no
   valid session; a session DSM refuses is removed from the table on the way.
2. **Router guard, on every internal navigation's destination**, before the page renders: the existing
   `AuthenticationNavigationGuard`, which now denies on any exception, not only on no answer; since folded into
   `Routes.razor` as a private check.
3. **Circuit gate, on every inbound activity** (first render, browser event, JS-to-.NET call, navigation), through
   `CircuitHandler.CreateInboundActivityHandler`: on a non-public page, an invalid session is refused.

Check 3 alone is not enough: it judges the **current** page, so a navigation from `/login` to the home page is
still seen as `/login`. Check 2 closes that gap, provided the router renders nothing for a navigation it refuses:
on the server its forced reload cancels nothing (found in the final review, fixed before merge).

- **Refusal:** the activity is not run and the browser reloads the login page, instead of Blazor's raw error bar.
  If the redirection itself fails, the circuit is torn down: fail closed.
- **Public pages:** `/login` only, in a constant. The not-found page is not public, and its button to the home page
  goes through the checks.
- **At least as strict as today:** a protected service is reachable only through a component rendered on a
  protected page, Blazor rejects events for handlers it has not rendered, and every inbound activity passes check 3
  as every request passed `[AuthorizeSession]`.

## 4. Culture

- **Rule unchanged.** Before sign-in: DSM's system language, otherwise the browser's. After sign-in: the DSM user's
  language and date and time formats. Never chosen in the UI.
- **Fixed per circuit, at its start.** Both changes of language, at sign-in and at sign-out, go through a reload,
  hence a new circuit: no switch while a circuit runs.
- **Resolution.** A circuit-scoped `CircuitCulture` computes it when the circuit opens, next to the cookie read:
  the session entry's language, then DSM's system language, then the connection's `Accept-Language`. The existing
  logic is reused: matching a neutral language ("fr") to a supported culture ("fr-FR"), cloning the culture with
  DSM's formats. `App.razor` uses the same resolution for the page's `lang` and `dir`.
- **Application.** The gate's inbound activity handler sets `CurrentCulture` and `CurrentUICulture` to the circuit's
  culture before every activity; renders and timers started from it inherit it through the execution context, which
  should cover the two components rendering from a timer (`LoadingOverlay`, `AspNetReleasesDialog`). The request
  localization middleware is not used for this: its providers return culture names, which would drop DSM's
  formats. **Never `DefaultThreadCurrentCulture`**: only the process default set at startup stays DSM's system
  language, for the logs.
- **Removed:** the WebAssembly `CultureManager` and its three environment variables, the `InitializeFromLogin` and
  `ResetToSystem` calls, and `ICultureManager` if nothing else uses it.

## 5. Log download and other adaptations

- **Log download.** The home page's button calls `ILogDownloadService.CreateLogZipStreamAsync`, which already
  returns a `Stream`, sends it through the circuit as a `DotNetStreamReference`, and a small JavaScript function
  saves it under today's file name. It passes the gate like any activity: no second authorization path.
- **Licenses** are read from `wwwroot/licenses` on the server.
- **DSM diagnostic** on the login page calls the service directly; the re-check's rate limit moves into the
  service, partitioned by the connection's client address, its own bucket as today.
- **HTTPS link** for a login page opened over HTTP: DSM's port is read on the server, per circuit, so a moved port
  is followed.
- **Long operations** (site stop or update, up to 145 s). No HTTP timeout any more; if the circuit drops, the
  operation completes in `WebSiteHostingService`, which already serializes it, and a reload shows the real state.
  **No component-bound cancellation token may reach these operations**, or a dropped connection would cancel a
  stop half way: checked during the plan. The client-only timeouts (`HttpClientTimeoutSeconds`,
  `SiteOperationTimeoutSeconds`) go.
- **Reconnection.** Blazor's default behaviour (modal, automatic reload, measured) stays; the modal's English text
  is replaced by the .NET 10 template's `ReconnectModal` component, translated with the application's resources.
- **JavaScript.** `tree-navigation.js` stays; two small functions are added: submitting the rotation form, saving a
  streamed file.
- **Logs.** Component logs used to go to the browser console; they now reach the package's log files. Their volume
  and what `compare-logs.sh` reports are checked after the vDSM installation.

## 6. Delivery, tests, verification, documentation

**Commits**, each one formatted, built and tested green, starting from `main` (the spike is not reused):

1. Merge `Ui.Client` into `Ui` and switch to Interactive Server; the client HTTP proxies go here already, since on
   the server they cannot be registered next to the services they proxy.
2. Session: table, cookie, ticket and endpoint, `CircuitSession`, `DsmSession` without `HttpContext`; then the three
   access checks.
3. Per-circuit culture.
4. Streamed log download, rate limits in the services, translated reconnect modal.
5. Removal of the Web API, MVC and the ASP.NET session.
6. Documentation and version (0.8.7, set in `<Version>` of `src/Directory.Build.props`, its only place since).

**New tests**, each proven by reverting what it guards: atomic ticket consumption (N concurrent attempts, exactly
one success); the rotation endpoint (valid ticket gives a fresh cookie, replayed or expired ticket is refused, a
planted cookie is overwritten); `App.razor`'s redirections; the three access checks (circuit gate: no session on a
protected page never runs the activity, `/login` does, a valid session does; router guard: protected destination
without a session redirects, an exception redirects); culture resolution and execution in the circuit's culture;
both rate limits; the streamed download. Tests needing a successful sign-in get a fake for two DSM APIs only
(`SYNO.API.Auth` login and `SYNO.Core.User.get`) in `ApplicationHostFactory`, replacing `DsmApiClient`'s message
handler, as AGENTS.md §9 prescribes.

**Adapted:** the bUnit component tests, `ApplicationStartupTests`, `UiSourceAuditTests`' audited projects.
**Removed:** the tests of the HTTP proxies, `AcceptLanguageHandler`, the WebAssembly `CultureManager`, and
`WebAssemblyOutputTests`.

**Verification:** full vDSM acceptance with an adapted `accept.mjs` (sign-in and sign-out, log download, the gate
scenario with its control, two browsers in two languages at once, the site lifecycle, ASP.NET installation, restart
and upgrade with a page open, frozen DSM); `compare-logs.sh` against 0.8.6; `measure.mjs` against 0.8.6, to learn
what removing MVC saves; independent review on the final head (the `ponytail-review` skill in a fresh agent, and
OCR in delegate mode).

**Documentation:** `technical-architecture.md` and `open-technical-items.md`; the wiki (first visit, language,
reconnection, Known Limitations); the README roadmap line ticked; AGENTS.md §2 and §11, shown to the maintainer as a
diff before committing.

**Delivery:** everything stays on the local branch; pushing and opening the pull request wait for the maintainer.

## Settled while planning

The four points this design left open were settled in the task-by-task plan, executed on the migration's branch and
then removed (the migration pull request's commits keep it): the WebSocket restriction
(section 1 above); the cookie read once, when the circuit opens (section 2 above); a refusal sending
`location.replace` without awaiting it, since `RemoteJSRuntime` needs no renderer dispatcher; and the circuit's
culture in renders and timers, which a test and the two-browser acceptance check rather than assume.

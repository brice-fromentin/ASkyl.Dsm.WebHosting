# ASkyl.Dsm.WebHosting - Technical Architecture Document

**Target Framework:** .NET 10 (net10.0)

---

## Table of Contents

1. [Executive Summary](#executive-summary)
2. [Solution Overview](#solution-overview)
3. [Project Architecture](#project-architecture)
4. [Design Patterns & Principles](#design-patterns--principles)
5. [Technical Stack](#technical-stack)
6. [Data Models & API Integration](#data-models--api-integration)
7. [UI Architecture](#ui-architecture)
8. [Security Considerations](#security-considerations)
9. [Globalization & Localization](#globalization--localization)
10. [Performance Optimization](#performance-optimization)
11. [Request Tracing](#request-tracing)
12. [Deployment & Packaging](#deployment--packaging)
13. [Build and Release Pipeline](#build-and-release-pipeline)
14. [Configuration Management](#configuration-management)
15. [Appendix](#appendix)

---

## Executive Summary

**ASkyl.Dsm.WebHosting** is a comprehensive web-based management solution for .NET web applications on Synology DSM 7.2+ devices. The application provides:

- Web application lifecycle management (start/stop/restart)
- Reverse proxy configuration via Synology's API
- File system operations through FileStation API
- Framework/runtime installation and management
- Centralized logging with Serilog
- Immutable C# record types with `init` setters for the DSM API models, except the three classes listed under
  `Data/DsmApi/Models/`

The solution follows modern .NET 10 best practices, using a Blazor Web App with the Interactive Server render mode, FluentUI components, and a clean layered architecture pattern.

**Key Architectural Decisions:**

- **Interactive Server Rendering:** statically server-rendered host page, all interactivity in one circuit per tab over a
  WebSocket; components call the services in-process, with no Web API between them
- **Result Pattern:** Strongly-typed success/failure results instead of exceptions for control flow
- **C# Records (init setters):** DSM API model classes converted from source-generated clone methods to immutable records,
  all but three
- **Named Constants:** every magic string or number is named, as a constant of its only user or, when classes share
  it, in the `Constants/` folder
- **Background Service:** WebSiteHostingService orchestrates website instances; per-site process lifecycle delegated to SiteLifecycleManager (SIGTERM graceful shutdown, then a kill; a process that
  exits on its own is logged with its exit code and restarted after 5 s, at most 3 times within 10 minutes)
- **One DSM account per site:** each site runs as a disabled DSM account of its own, which one root task of DSM's Task Scheduler
  hands to systemd; the package keeps every decision and gives its orders through named pipes (_Site Accounts and Keepers_)

**Current Status:**

- ✅ Interactive Server rendering, without prerendering for `Routes` and `HeadOutlet` alike, over WebSockets only
- ✅ DSM API integration (Authentication, FileStation, ReverseProxy)
- ✅ Website lifecycle management with process control
- ✅ JSON-based configuration persistence
- ✅ Infrastructure services refactored to DI-based architecture
- ✅ Installed runtimes read from their version folders (RuntimeService: no process, no cache)
- ✅ `CancellationToken` on every async service contract except `RuntimeService.GetInstalledVersionsAsync()`;
  the website lifecycle path accepts one without forwarding it (see `open-technical-items.md`)
- ✅ Side-effecting infrastructure behind injectable services for testability. Besides extension, constant and
  logging classes, a few static classes remain — `PosixCalls`, `SiteFile`, the two
  converters, `ErrorEndpoints`, `SessionEndpoints`, `LogEndpoints`, `PageAccess` and `LoginRateLimitPolicy`
- ✅ Critical security issues resolved (all security phases complete)
- ✅ Hosted sites isolated from the interface and from each other, each under its own DSM account
- ✅ Unit test implementation
- ✅ LoggerMessage migration — source-generated `[LoggerMessage]` methods across all services
- ✅ Runtime detection — `AssemblyRuntimeDetector` parses `*.runtimeconfig.json`
- ✅ Session validation — every circuit activity on a protected page is checked against DSM, with a 1-minute TTL cache
- ✅ Certificate choice for a site's reverse proxy rule, among those DSM holds
- ⏳ Automated certificate handling for reverse proxy
- ⏳ Multi-language end-to-end testing

**Status:** Beta — `src/spk-project/INFO` declares `beta="yes"`, which is the authoritative label.

---

## Solution Overview

### Solution Structure

```text
Askyl.Dsm.WebHosting.slnx
├── Askyl.Dsm.WebHosting.Tests              # Unit tests (xUnit, Moq), referencing Ui only
└── Askyl.Dsm.WebHosting.Ui                 # Blazor app: host page, components, session, services
    ├── Constants/                          # Shared constants & enums
    ├── Data/                               # Core data layer, API definitions, services
    ├── Globalization/                      # Localization resources and keys, localizer, validation messages
    └── Tools/                              # Utility tools & DSM API client
```

The four folders were projects of their own, each with a single consumer, as was `Logging`, whose log
methods now sit beside the class that logs (see [Logging](#6-logging)). A namespace is its folder's, everywhere:
`Askyl.Dsm.WebHosting.Ui.Data.Contracts` for `Data/Contracts/` (`UiSourceAuditTests`).

### Key Characteristics

- **One application project** with clear separation of concerns by folder and namespace, plus the test project
- **Code standards enforced by tooling**: .NET and Roslynator analyzers configured in `src/.editorconfig` (see
  [Build Configuration](#build-configuration))
- **Source generators** for reducing boilerplate code (`[LoggerMessage]` methods from Microsoft.Extensions.Logging;
  Serilog is the backend they are written through)
- **Interactive Server render mode** — WebSockets only; no WebAssembly package is left
- **Background services** for long-running operations
- **Centralized versioning** via Directory.Build.props

### Test Project (`Askyl.Dsm.WebHosting.Tests`)

**Purpose:** Unit tests for domain models, globalization, tools, and UI services, plus one in-memory
startup test class: `ApplicationStartupTests` (fourteen tests) boots the real `Program.cs` through `ApplicationHostFactory`
(`WebApplicationFactory<App>`) and asserts on the served host page, its CSP without the WebAssembly grant, the security
headers, the 404 page, no HSTS over HTTP or HTTPS behind the proxy, the shared rate limiter's buckets and the login
failures' hourly window through the real registrations, the host's shutdown timeout, the site list in the var folder, a start
without synoinfo.conf, the browser's language when DSM gives none, a developer's `ADWH_DSM_URL` ignored, and the
anonymous diagnostic over loopback. More classes go through the same host: `AppRedirectTests` (the HTTP redirect
to the login page, asserted whole as a browser reaches it through nginx, DSM's port included, and the circuit gate
registered for every circuit), `BlazorHubTransportTests` (long polling refused on the hub's path, its negotiation and
a WebSocket without negotiation still served from the page's own origin and refused from any other or none, the
negotiation refused once the server is stopping), `ForwardedHeadersTests` (a startup filter sets the peer address:
from loopback, the address nginx appended keys the throttle; from any other peer, the header is ignored) and
`LogEndpointsTests` (the log archive refused without a session DSM confirms, streamed with one).
`RequestBodyLimitTests` is the only class to run the application's host on Kestrel (`UseKestrel(0)`, a loopback port of its own),
which the in-memory server's lack of a body limit requires: the ticket's form, Blazor's disconnect beacon with a real
circuit id, and the hub's negotiation, each within and past the 4 KB limit.

**Frameworks:** xUnit, Moq, coverlet (code coverage), bunit (BunitContext), Microsoft.AspNetCore.Mvc.Testing,
AngleSharp.

**Test organization by subsystem:**

Tests mirror source structure: Data/Domain (model classes and their validation rules), Globalization (culture
management, localization, validation messages),
Tools (converters, diagnostics, extensions, infrastructure services, network client, certificate policy and root-listener
probe, runtime detection, threading; `ProcessHardeningTests` runs on Linux only and is skipped elsewhere),
Packaging (the SPK scripts run over a fake package, the alias, `adwh.sc` and the linker as text, the alias in a
real nginx where one is installed, `NginxAliasTests`, and the wizard's steps in Node.js where it is, `WizardStepTests`, both
skipped elsewhere; CI has all three and fails on a skipped test, `xUnit.FailSkips`),
Ui (startup, the HTTP redirect, the hub's transport, the forwarded headers, the request body limit, the DSM client's
TLS wiring, component rendering, the UI source audit), Ui/Components/Controls (the environment variables field),
Ui/Authorization (the circuit gate, the public pages), Ui/Endpoints (error, session rotation and log archive endpoints),
Ui/Infrastructure, Ui/Sessions (store and context), and Ui/Services (DSM session, authentication, file system, website
hosting, configuration and lifecycle, framework and version management, log download, reverse proxy, the connection
diagnostic and its checks, the DSM.json watcher, plus the UI-level services: license files, tree content, navigation
guard, circuit culture, diagnostic re-check and HTTPS endpoint). `LogEventIdTests` sits at the project root.

**Design:** components call the `Data/Contracts` services in-process, and `RuntimeService` without an interface; the
services are tested directly, and the bUnit tests mock the same interfaces (`RuntimeService` is real there, over a
mocked `IDownloaderService`). Two UI test classes cover what the build cannot see (see
[FluentUI 5 Notes](#fluentui-5-notes)):

- `ComponentRenderingTests` renders the pages, `Routes`, `LoadingOverlay`, `DsmDiagnosticPanel`, every dialog
  (website, licenses, releases, file selection, .NET versions) and the message boxes with bUnit and the real FluentUI
  services.
- `UiSourceAuditTests` reads the `.razor`, `.css` and `.js` sources and rejects:
  - an attribute that is not a parameter of its component;
  - a CDN-backed component;
  - a message box shown without the plain-text helpers;
  - a FluentUI 4 token or element, in the `.razor.cs` code-behinds too;
  - a colour written as a value in a stylesheet, which FluentUI's light and dark themes cannot switch;
  - a grid column without a `ColumnId`;
  - a `@code` or `@functions` block in a `.razor` file: a component's code lives in its `.razor.cs`, and a direct
    logger call is looked for in both;
  - an `@inject` in a `.razor` file: a component takes its services through its code-behind's primary constructor,
    one without other code included;
  - in the `.cs` files of the UI project, an interface member without a `<summary>`;
  - in the `.cs` files of the UI and test projects, a namespace other than its folder's;
  - in the same files, a `const` or `static readonly` field outside its own type's
    `#region Constants`, or in a region that some other member of the type precedes (nested types included). Files made
    of constants only are exempt by name, and a test checks, by reflection over the compiled assembly, that each holds
    nothing but `const` and `static readonly` fields; a member starting mid-line, after a type's `{` or a previous
    member's end, is read too; the components' `.razor.cs` code-behinds are checked like any other `.cs` file;
  - in the `.cs` files of the UI project, a `[LoggerMessage]` method outside its own type's `#region Logging`, or
    anything but the type's closing brace after that region, which comes last.

### Build Configuration

All projects share common build settings from `Directory.Build.props`:

```xml
<EnableNETAnalyzers>true</EnableNETAnalyzers>
<AnalysisLevel>latest</AnalysisLevel>
<EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>
<RunAnalyzersDuringBuild>true</RunAnalyzersDuringBuild>
<TreatWarningsAsErrors>true</TreatWarningsAsErrors>  <!-- a removed FluentUI component is only warning RZ10012 -->
```

No `EnablePreviewFeatures`: it was set for C# 14's `extension` blocks, which are not a preview feature on `net10.0`,
and it put every project in the next C# preview, marked every assembly `RequiresPreviewFeatures`, and let the formatter
introduce preview syntax (collection expression `with` arguments).

**SDK:** `global.json` at the repository root pins the .NET 10 SDK band (`10.0.100`, `rollForward: latestFeature`,
no previews): every command, from the root or from `src/`, takes the newest installed 10.0.x, as CI does
(`setup-dotnet` `10.0.x`). Without it, a machine with a newer SDK silently builds with it — measured with 11.0.100
installed: the local build diverged from CI, and a WebAssembly output left by the other SDK failed
a test (`WebAssemblyOutputTests`, gone with the WebAssembly client) until `dotnet clean`. Raise it with the move to .NET 11, together with the `setup-dotnet`
version. The Web SDK references `Microsoft.AspNetCore.App.Internal.Assets` (`blazor.web.js`) itself, at the patch its
own bundled versions list; the Ui project names it (`PrivateAssets="all"`), so its version follows the project
file and `update-nuget.sh`, and a newer SDK in CI does not fail the locked restore (measured locally by raising the
SDK's pack version: NU1004 before, a clean restore and a byte-identical lock file after). Move it with
`Microsoft.AspNetCore.Mvc.Testing`. The alternative, an exact SDK pin in `global.json` (`rollForward: disable`) that
every machine would then have to match, was not taken.

**Analyzer Packages:**

- **Roslynator.Analyzers** - Enhanced code style enforcement
- **Roslynator.Formatting.Analyzers** - Formatting rules (the only one the test project references, for the blank-line rules)

**.editorconfig rules** (`src/.editorconfig`; severities set as `dotnet_diagnostic.<id>.severity`):

| Rule | Severity | Runs in | Purpose |
|------|----------|---------|---------|
| IDE1006 | warning | build | Naming: PascalCase types, members, constants and static readonly fields; `_camelCase` private fields; camelCase parameters and locals; `I` on interfaces |
| IDE0011 | warning | build | Braces on every control-flow statement |
| IDE0028, IDE0300–IDE0305 | error | build | Collection expressions |
| IDE0290 | warning | build | Primary constructors |
| IDE0090 | warning | build | Target-typed `new()` |
| IDE0048 | warning | build | Parentheses for clarity in arithmetic and relational expressions |
| IDE0016 | warning | build | Throw expressions; silent on a nullable parameter, by design |
| IDE0055 | warning | build | Formatting |
| IDE0280 | warning | build | `nameof` for parameter names in attribute arguments |
| CA1303, CA1309, CA1826 | warning | build | Literals passed as localizable text, ordinal string comparison, indexer over LINQ |
| RCS0008, RCS0063 | error | build | Blank lines: one after a block followed by a statement; none before `else`, `catch` or `finally`, at either end of a block or type body, or doubled |
| IDE0049 | warning | dotnet format | `string` for types, `String.` (and `Int32.`) for static members |
| IDE0005 | warning | dotnet format | Unused usings |

Every row was made to fire on a known violation on 2026-10-24, the RCS rows on 2026-12-18. Until then the file declared its rules as
`IDE0005 = warning`, a key Roslyn does not read, and enforced none of them. IDE0005 and IDE0049 need
XML documentation files to run at build, which the projects do not generate: the mandatory `dotnet format` fixes
them and the CI lint gate rejects them. `NoWarn` silences `EnableGenerateDocumentationFile`, the warning saying
so. Deliberately not enforced, as measured at the end of the file: `var`, accessibility modifiers, and the `T`
prefix on type parameters.

### Nullable Reference Types

All projects have `<Nullable>enable</Nullable>`. Blazor `@inject` and constructor-injected services do NOT require null-forgiving operators (`!`) — DI container guarantees non-null instances.

**Standardized Build Command:**

```bash
dotnet build /nr:false ./src/Askyl.Dsm.WebHosting.slnx
```

---

## Project Architecture

Sections 1 to 4 and 6 describe folders of `Askyl.Dsm.WebHosting.Ui`, each named after its namespace; section 5, the
rest of that project.

### 1. Askyl.Dsm.WebHosting.Ui.Constants

**Purpose:** The constants and enums that two or more classes share. A value one class uses is a constant of that
class instead (`private const`, `internal const` when tests read it; `Program.cs` keeps its own in a `partial class
Program`), so a reader finds it beside its use. Every literal still has a name.

**Organization by domain:**

- **Application/** — the routes several components and endpoints share (path base, home, login, not-found, the Blazor
  hub's relative path), the DSM HTTP client's name and login budget, the channel setting's key, the session and device
  cookie names, the rotation route and its form field, the rate-limit policy names and the unknown-client partition
  (`ApplicationConstants`); the logs folder (`LogConstants`); the site process timeouts, the default HTTPS public port
  and the reserved port range (`WebSiteConstants`)
- **DSM/API/** — the DSM API names and methods more than one parameters class uses
- **DSM/FileStation/** — the separator of DSM share paths
- **DSM/System/** — `def`, the language code with which DSM follows the browser
- **Globalization/** — default culture
- **JSON/** — static `JsonSerializerOptions` cache (camelCase, ignore nulls)
- **Network/** — protocol type enum (HTTP/HTTPS)
- **Runtime/** — .NET framework type strings
- **UI/** — the releases dialog's width, the form spacing steps, `location.replace` (`JsFunctions`)

**Rule:** A literal one class uses is a named constant of that class; one that several classes use lives here. New
domain? Add a subdirectory.

### 2. Askyl.Dsm.WebHosting.Ui.Data

**Purpose:** Core data layer, API definitions, domain services, and result types

**Complete Service Contracts Inventory:**

| Interface | Key Methods | Implemented By |
|-----------|-------------|----------------|
| **IAuthenticationService** | LoginAsync(), LogoutAsync(), IsAuthenticatedAsync() | Ui.Services |
| **IFileSystemService** | GetSharedFoldersAsync(), GetDirectoryContentsAsync(), GrantSiteAccessAsync(), RevokeSiteAccessAsync() | Ui.Services |
| **IGlobalizationSettings** | SupportedCultures, SystemCulture | Ui.Infrastructure.GlobalizationSettings |
| **IReverseProxyManagerService** | CreateAsync(), UpdateAsync(), DeleteAsync(), GetCertificatesAsync(), AssignCertificateAsync() | Ui.Services |
| **ISiteAccountService** | PrepareAsync(), LaunchAsync(), MoveAsync(), RemoveAsync() | Ui.Services |
| **IWebSiteHostingService** | GetAllWebsitesAsync(), AddWebsiteAsync() | Ui.Services |
| **IDownloaderService** | DownloadVersionToAsync(), GetAspNetCoreReleasesAsync(), GetAspNetCoreChannelsAsync() | Tools.Runtime (Singleton) |
| **IAssemblyRuntimeDetector** | Detect() | Tools.Runtime (Singleton) |
| **IDsmSession** | ConnectAsync() (returns the sign-in ticket), ValidateSessionAsync(), ExecuteAsync(), DisconnectAsync(), Disconnect(); property: HasSession | Ui.Services.DsmSession |
| **IDsmSettingsService** | Server, Port, Language, Reload() | Tools.Infrastructure |
| **IDsmConnectionDiagnosticService** | GetReportAsync(), RecheckAsync() | Ui.Services (Singleton) |

One UI-only interface lives in `Ui/Interfaces/`, not in Data: **ILicenseService** (`GetLicensesAsync()`, implemented by
`LicenseFileService` in `Ui/Services`, which reads `wwwroot/licenses` on the server). `TreeContentService`
(`LoadChildDirectoriesAsync()`, also in `Ui/Services`) is injected as a class: no test replaces it.

**Structure:**

- **Contracts/** — the application's service interfaces, each implemented once, in Ui or Tools; the bUnit tests mock
  them. They define the boundary between Data (contracts) and Ui/Tools (implementations). The table above lists each interface's key methods; the interfaces
  themselves hold the full signatures. A thin seam over the operating system, which exists only so tests can fake it
  (`ISiteKeepers`, `ISiteKeeper`, `IProcessHandle`, `IFileReader`, `IRootListenerProbe`), stays in Tools beside its
  implementation instead.
- **Domain/** — model classes organized by subsystem: Authentication (login credentials), FileSystem (FsEntry),
  Licensing (license info), Runtime (.NET framework/release models),
  Diagnostics (the connection report, its check results, statuses and failures),
  WebSites (website configuration, instances, running state). New domain? Add a subdirectory.
- **DsmApi/** — DSM API integration layer:
  - **Models/** — immutable C# records with `init` setters for the DSM API payload types, organized by API namespace
    (Auth, Core/Acl, Core/Certificate, Core/User, Core/UserSettings, FileStation, ReverseProxy). The exceptions are classes:
    `ApiInformation` (mutable `set` properties) and `ApiInformationCollection` (contents swapped by `DsmApiClient`
    via `Replace()`) for the `SYNO.API.Info` handshake, `ReverseProxyUuids` and `CertificateServiceSettings` (each derives
    from `List<T>`), and `CertificateEntry` with its subject, whose services stay raw `JsonObject`s, sent back unchanged
  - **Parameters/** — request parameter classes mirroring Models structure; inherit from `ApiParametersBase` or implement
    `IApiParameters`; includes `Info/` (SYNO.API.Info queries), `Core/AppPortal/ReverseProxy/` (proxy CRUD params),
    `Core/Certificate/` (certificate list, service assignment);
    `ToContent()` builds the request body: a form field per property, its strings quoted as JSON for a class that sets
    `QuotesStrings` (the task's, an account's `get` and `create`, a permission task's `status` and `stop`: raw, DSM takes
    a text that begins as a number for one, and refuses it), or the whole payload as one JSON field for a class that
    names it in `JsonParameterName` (the proxy's create, update and delete, a certificate's assignment)
  - **Responses/** — response wrappers per API endpoint inheriting from `ApiResponseBase<T>` with embedded error model;
    includes `Core/AppPortal/ReverseProxy/` (proxy list response), `Core/Certificate/` and, at the root, `ApiInformationResponse`
    (API info response).
- **Results/** — success/failure types replacing exceptions for control flow: `ApiResult` (success, message, error
  code) and `ApiResult<T>`, which adds the value (a sign-in's is its session ticket). No named subclasses, and nothing
  deserializes them.
  Saving a site succeeds once it is saved, whatever its runtime: its value, a `SavedWebSite`, carries the instance and
  a `RuntimeWarning` saying what that runtime lacks (`FrameworkMissing`: the dialog offers the installation;
  `DetectionFailed`: it warns), never the message, which the dialog used to test as a flag. On the result, not on the
  instance, which every circuit shares. Its `StartFailure` says why the start that followed failed: the dialog shows it,
  instead of closing on a site left stopped.

### 3. Askyl.Dsm.WebHosting.Ui.Globalization

**Purpose:** Localization resources and keys, the localizer, and `ToMessage`, which joins a model's refusals into one
message. Culture
management lives elsewhere: `CircuitCulture` in `Ui/Services`, `GlobalizationSettings` in `Ui/Infrastructure`.

**Structure:**

- **Resources/** — `SharedResource.resx` (English default) + culture-specific variants (`fr-FR`, etc.).  
  Adding a new culture = dropping a `.resx` file;  
  SDK auto-generates satellite assemblies; zero code changes needed.  
  `SharedResource.cs` stands beside the `.resx` files, and the SDK names them after it,
  `Askyl.Dsm.WebHosting.Ui.Globalization.Resources.SharedResource`, which `Localizer` asks for by that text. Each culture's satellite is
  `<culture>/Askyl.Dsm.WebHosting.Ui.resources.dll`.
- **Validators/** — `ValidationResultExtensions.ToMessage()`, joining a model's refusals into the one message a service
  returns. The rules live on the models (`IValidatableObject` on `WebSiteConfiguration` and `LoginCredentials`),
  worded through `Localizer` when they run, so the culture current then applies.
- **Localizer.cs** — `ILocalizer` abstraction wrapping `ResourceManager`; returns `string` directly,  
  reads `CurrentUICulture` at call time (not cached at construction like `IStringLocalizer<T>`).
- **LocalizationKeys.cs** — strongly-typed resource keys (`LK.WebSiteConfiguration.*`, `LK.LoginCredentials.*`)

**Key design decisions:** the models' rules are the single source of truth — the forms show them through
`ModelValidator` and the services run them again through `Validator.TryValidateObject`; no validation attributes
(their messages cannot be localized at runtime), but `IValidatableObject`, whose messages are worded when the rule
runs. One message per field: each field's rules are an `if`/`else if` chain, the first refusal wins.

**Validation is explicit, not model-bound.** The services call `Validator.TryValidateObject` themselves and answer a
refusal as a failure result carrying the joined, localized message; nothing is registered for it. No model binding is
left since the controllers went: the components hand the services typed values. FluentValidation, its DI
extensions and Blazilla went too: three packages for two validators of about ten rules.

**The forms validate through `ModelValidator`** (`Components/Controls`), a component of the project's own: the whole
model on submit, a single field when it changes, so the real-time fields keep their behaviour. Blazor's
`DataAnnotationsValidator` runs `IValidatableObject` on submit only (its field path reads attributes alone), which
silenced a field left wrong: with it, `WebsiteDialog_ValidatesAFieldWhenItIsLeft_NotWhileTyping` and
`WebsiteDialog_ANameClearedAndLeft_SaysItIsRequired` fail (measured). The rules are synchronous; a check that needs
the other sites or DSM belongs in the service, as the name and address checks do.

### 4. Askyl.Dsm.WebHosting.Ui.Tools

**Purpose:** Utility services, DSM API client, and runtime management tools.

**Structure:**

- **Converters/** — format/language converters: DSM 3-letter language code → .NET culture name, PHP date/time tokens → .NET format strings.
- **Extensions/** — a classic `IsValid()` extension on `ApiResponseBase<T>` (success/data validation).
- **Infrastructure/** — core utilities: the sites' keepers (`ISiteKeepers`, `ISiteKeeper`, `IProcessHandle`, _Site Accounts and Keepers_),  
  bounded reads of files a site can write (`SiteFile`), file system abstraction (`IFileReader`/`SystemFileReader`),  
  DSM settings service (DSM endpoint from `DSM.json` or `ADWH_DSM_URL`, language from `/etc/synoinfo.conf`).
- **Network/** — `DsmApiClient`: centralized HTTP client for all DSM API calls;  
  singleton with lazy-initialized `ApiInformations`,  
  compile-time generic constraints, a body each parameter class builds (`ToContent()`).
- **Diagnostics/** — `ApplicationVersion`: the version this build carries, for the UI and the logs.
- **Runtime/** — .NET runtime management: binary downloads streamed to disk through the application's
  `IHttpClientFactory`, ended only by 60 s without a byte (`DownloadIdleTimeoutSeconds`) or the caller's token, the
  archive's SHA-512 checked against the release index before any extraction (Microsoft's library buffered the
  whole archive within `HttpClient`'s 100 s), release lookups bounded by a 20 s
  deadline (`ReleaseLookupTimeoutSeconds`; Microsoft's library takes no token, so the wait is abandoned, never the
  request), the release file picked for this machine's runtime identifier, assembly runtime detection from
  `*.runtimeconfig.json`, judged against the installed releases by .NET's roll-forward rule for the policy it declares
  (`rollForward`, `Minor` when absent or unknown), or the site's own `DOTNET_ROLL_FORWARD`, which overrides it as .NET's
  host does (`RuntimeService.CanRun`, `AssemblyRuntimeDetector`)

**Infrastructure Services:**

| Service | Interface | Lifetime | Key Features | Dependencies |
|---------|-----------|----------|--------------|--------------|
| **DownloaderService** | `IDownloaderService` | Singleton | Streamed .NET runtime downloads (60 s idle timeout, SHA-512 checked), bounded release lookups, the release file for this machine's OS and architecture; the only part of runtime management the tests fake | IConfiguration, TimeProvider, IHttpClientFactory |
| **SiteKeepers** | `ISiteKeepers` | Singleton | The sites' folders and their access, DSM's local accounts, each site's log | ILogger, what opens a site's log, the var folder |
| **SiteKeeper** | `ISiteKeeper` | Not registered | The package's end of one keeper's pipes, opened by `SiteKeepers`; its runs are `IProcessHandle`s, known only by what the keeper reports | The site's own log |
| **DsmSettingsService** | `IDsmSettingsService` | Singleton | DSM endpoint (loopback on the port of DSM.json, or ADWH_DSM_URL) read via IFileReader at startup and on Reload(); language (synoinfo.conf), read once at startup | ILogger, IFileReader, IConfiguration |

**DsmApiClient Key Features:**

- Singleton, a private `SemaphoreSlim` for thread-safe lazy `ApiInformations` initialization
- `ExecuteAsync<R>` with compile-time `where R : IApiResponse` constraint (no reflection)
- Sends the body `IApiParameters.ToContent()` builds, without knowing its encoding
- Structured logging: request timing, auth failures, API errors via `[LoggerMessage]` methods. A refused call
  (`LogApiError`, 2000002) is logged at Debug with the API's name: each caller reports the outcome at the level it
  deserves, since a wrong password, a non-administrator or an expired session is expected. Logged as an error, every
  typo counted as one in a log review
- `ProbeAsync` sends `SYNO.API.Info` for the connection diagnostic without touching the handshake cache, through the
  handshake's own request path (`QueryApiInformationAsync`), so the request log times it like any other call
- `ConfirmDsmAsync` re-runs the handshake whatever the cache holds; a login calls it before sending the password, so
  a listener that took DSM's port since the cached handshake and does not answer as DSM never receives it
- Uses its own named client (`DsmHttpClientName`) whose handler (`DsmCertificatePolicy.CreateHandler`) never uses a proxy,
  never follows redirects and keeps no cookie (one client serves every browser: a kept cookie container once sent the last
  login's DSM cookies with everyone's calls, `dsm-api-notes.md`, Transport), and applies `DsmCertificatePolicy`: default validation everywhere except a loopback IP
  literal whose port a root-owned listener holds (`IRootListenerProbe`, reading `/proc/net/tcp`, IPv4 only); a name, even
  `localhost`, never gets the exception. For local debugging only, it also accepts the one certificate whose SHA-256
  fingerprint `ADWH_DSM_CERT_SHA256` names
- A second named client (`DsmFromNetworkHttpClientName`, `DsmCertificatePolicy.CreateHandlerFromNetwork`) makes the same
  calls to the same loopback destination under the same policy, but from the NAS's own network address (its first IPv4
  address that is not loopback): DSM lets only a session opened so create accounts (_Authentication Flow_)
- Loopback only on the NAS: `DsmSettingsService` targets `127.0.0.1` on the `ssl.port` of DSM's web configuration
  (`/usr/syno/etc/www/DSM.json`, key `DsmSettings:WebConfigPath`), or DSM's default 5001 when the file cannot give
  one, so no hostname or trusted certificate is needed and a wrong port fails closed on the root-listener rule.
  `DsmWebConfigurationWatcher` (a hosted service) reloads the settings whenever that file changes, since Control
  Panel moves DSM's port with an nginx reload that restarts no package. A developer machine sets `ADWH_DSM_URL` instead (see _Direct Configuration Access Pattern_). The connection
  diagnostic uses the same policy

**Output draining (do not remove):** `SiteKeeper` reads each site's `output` pipe for as long as it is open, one log
line per line written, cut when endless (event 2500002, in the site's own file, see _Serilog Configuration_). This is
not a logging nicety: a pipe nobody reads fills the OS buffer (64 KB on Linux) and blocks the site on its next write,
permanently, while it still reads as running. Since every ASP.NET Core application logs to console by default, this
affects the primary use case.

---

### 5. Askyl.Dsm.WebHosting.Ui

**Purpose:** The application. Entry point, DI registration, middleware pipeline, the Razor components rendered as
Interactive Server, the server-side session, and the services implementing the Data contracts. The former
`Askyl.Dsm.WebHosting.Ui.Client` (WebAssembly components and HTTP proxies) was merged into it, and so were
the five support projects, now the folders of sections 1 to 4 and 6.

**Structure:**

- **Authorization/** — `CircuitActivityGate`, the `CircuitHandler` that copies the browser's session cookies when a
  circuit opens and checks every inbound activity; `PageAccess`, the pages a visitor without a session may open (the
  login page only). See _Authentication & Session Management_.
- **Components/** — `App.razor` (the statically rendered host page, which also runs the first access check),
  `Routes.razor`, and the folders below.
- **Endpoints/** — minimal endpoints: `MapErrorEndpoints()` maps `/Error` and `/not-found` to HTML pages
  (`/not-found` takes its status from the query only within 400-599, otherwise 404, since it also answers direct
  requests); `MapSessionEndpoints()` maps `POST session/rotate`, the session's only HTTP endpoint;
  `MapLogEndpoints()` maps `GET logs/archive`, the log archive: it runs the circuit gate's session check itself and
  zips the logs straight into the response.
- **Extensions/** — globalization (`ApplyDsmSystemCulture()`, `UseGlobalizationRequestLocalization()`) and the UI
  extensions below.
- **Infrastructure/** — `GlobalizationSettings`: discovers supported cultures from satellite assemblies at construction;
  `LoginRateLimitPolicy`: the one partitioned limiter every throttle draws from (login, DSM re-check, ticket redemption,
  and the once-a-minute refusal logs), a bucket per window and client address, and the client address they are keyed by.
- **Interfaces/** — the UI-only service interface `ILicenseService` (GetLicensesAsync).
- **Sessions/** — `SessionStore` (sessions and sign-in tickets), `SessionContext` (one scope's copy of the browser's
  cookies, address and languages), `SessionEntry`, `RedeemedTicket`.
- **Services/** — implementations of the Data contracts: authentication façade, connection diagnostic, file system
  operations, runtime management (`RuntimeService`: lists `runtimes/shared/<framework>/<version>` on every call, installs
  through `IDownloaderService` and `TarFile`, extracting on the thread pool inside its lock, never on the circuit's
  thread, uninstalls three version folders unless the interface runs on that version
  or the configured channel would lose its last release, failing closed; both refusals answer
  `Error_RuntimeKeptOnPurpose`, and the releases dialog's uninstall question names the sites of a channel that would
  lose its last stable release), reverse proxy CRUD, website hosting orchestrator (BackgroundService with
  ConcurrentDictionary), per-site lifecycle manager (one lock per site, SIGTERM graceful shutdown, automatic restart
  of a process that died), log
  archive (`LogDownloadService`, registered as itself and used by `LogEndpoints`), DSM session (SID in the session
  store, 1-min TTL validation cache); and the UI-level services listed below.
- **wwwroot/js/** — `tree-navigation.js`, `session.js` (see _JavaScript interop_).
- **Program.cs** — host entry point: services, middleware pipeline, Razor components with the Interactive Server render
  mode.

**Components** (from the former client project):

- **Code-behind** — a component with code keeps it in `<Name>.razor.cs`, its services in that class's primary
  constructor (Blazor injects through the constructor since .NET 9); the `.razor` keeps the markup and the directives.
  A component that only injects services, such as `MainLayout` and `ReconnectModal`, has a code-behind holding just its
  primary constructor: no `@inject` is left in any `.razor` file.

- **Components/Controls/** — custom UI controls: `AutoDataGrid` (generic data grid with sorting, reload, row click/double-click;
  it never renders after its own events, `IHandleEvent`: the caller's callback renders it, and both at once made
  FluentDataGrid build every cell anew, which took the list back to its top; items that come back as new objects need an
  `ItemKey` for the same reason),
  `LoadingOverlay` (full-screen overlay for WorkingState disposable pattern: its spinner, message and counter on a
  `FluentCard` over the dimmed page, the message a polite `role="status"` region that labels the spinner; once a
  wait passes `LoadingElapsedThresholdSeconds`, 5 s, it adds a "Still working... N s" line outside that region, so
  a 10 to 25 s wait never looks frozen and is not read out every second),  
  `DsmDiagnosticPanel` (the login page's connection diagnostic: the checks, their remedies, Re-check),
  `InsecureConnectionPanel` (the card offering HTTPS when the page was opened over plain HTTP),
  `RealTimeNumberField` and `RealTimeTextField` (numeric/text input bound on every keystroke). Both wrap
  `FluentTextInput` without binding it, so they tell the enclosing `EditForm` themselves (`FieldValidation`): a
  field is validated when left, and an error already shown follows the typing. Without that, messages appeared on
  submit and stayed, even under a corrected value (measured). The number field deliberately avoids
  `FluentNumberInput`, which loads IMask from unpkg.com on first render and is refused by the CSP.
  `EnvironmentVariablesField` (a site's variables as text in a `FluentTextArea`, one `NAME=value` per line, blank lines
  skipped, order kept, validated as the real-time fields are; a name that would override the package's address or
  environment is refused under the field) and `ModelValidator` (the models' `IValidatableObject`
  rules under their fields: all on submit, one field when it changes).
- **Components/Dialogs/** — FluentUI dialog wrappers: AspNetReleases (channel selection, version grid, install/uninstall;
  uninstalling a channel's last stable release first names the sites that need it),  
  DotnetVersions (installed frameworks display), FileSelection (dual-pane file browser with lazy loading),  
  Licenses (tabbed viewer of the files `LicenseFileService` reads), WebSiteConfiguration (add/edit website form: the application
  path is read-only behind **Browse…**, as only the file browser knows its real path; HSTS and the
  certificate grey out over HTTP, where neither reaches DSM (_A site's certificate_), and auto start while the site is disabled;
  switching protocol moves a default public port between 443 and 80;
  one sentence says every field is required but the environment variables, Fluent's own `Required` mark adding a message that doubled the validator's; the environment variables are one multi-line field;
  adding a site opens on an information bar saying that the site gets a DSM account of its own, which reaches its own
  folder only; a
  `NameInUse` refusal shows under the name and an `AddressInUse` one under the host name, each until its own field
  changes; editing
  shows the assigned internal port, and both modes the public address. A fixed 1000px, `Home`'s `WidthWebsite`:
  a share of the window stretched a port or a timeout across the screen. The application and the reverse proxy sit side
  by side (`form-columns` in `app.css`), one column having pushed the buttons off a laptop's screen, and go one under
  the other when the window leaves either less than 400px. Short fields share a row, and spacing comes
  from the stacks alone, 12px inside a section and 24px between sections, see _FluentUI 5 Notes_).
- **Components/Layout/** — `MainLayout`: `FluentLayout` with header and content `FluentLayoutItem`s, the
  global providers (Toast, Dialog, Tooltip), and `ReconnectModal`, the .NET 10 template's reconnection dialog with
  its texts taken from the application's resources and its colours from FluentUI's dialog tokens, so it follows the
  dark theme (`ReconnectModal.razor.js` drives it).
- **Components/Pages/** — Home (dashboard with website grid), Login (authentication form), NotFound (404 handler).
- **Icons/Regular/** — the Fluent icons the interface shows, a folder per size, as classes generated by `src/scripts/generate-icons.cs`
  from the icon package, which the project does not reference: four variants of thousands of icons, it put 21.6 MiB on
  every NAS. Using another icon means running the script again (`dotnet run src/scripts/generate-icons.cs` from the
  repository root); `UiSourceAuditTests` refuses the package back. The script's `#:package` pins follow the UI's
  FluentUI version by hand: `update-nuget.sh` never sees them.
- **Components/Patterns/WorkingState/** — `WorkingStateBase` (abstract base): `IsWorking` and `Message` for the
  overlay, and a protected `CreateWorkingState()` that shows it until the scope it returns is disposed; `ShowStep()`
  replaces the message meanwhile, the counter going on. A site's save and deletion tell their steps so (`IProgress<string>`,
  already in the caller's language): DSM can take 15 s over a proxy rule. No interface.
- **Extensions/** — C# 14 scoped extensions: `List<FsEntry>`/`FsEntry` → TreeViewItem conversion with lazy loading;
  `AddFluentUIComponentsWithDefaults()`, the one FluentUI registration (both `Program.cs` and the rendering tests),
  which restores FluentUI 4's 10px `FluentStack` gap; and the `Show*TextAsync` message boxes. FluentUI 5 renders a
  message box's text as sanitized HTML and throws on an angle bracket, so the helpers encode it and every call goes
  through them (enforced by `UiSourceAuditTests`).
- **UI-level services** (in `Services/`, Scoped, so one set per circuit): `CircuitCulture` (the circuit's culture,
  see _Globalization & Localization_), `DiagnosticRecheck` (the login page's DSM re-check, throttled per client
  address), `DsmHttpsEndpoint` (whether the page came over plain HTTP on a host that drops Secure cookies, and its
  HTTPS URL on DSM's port, read per circuit so a moved port is followed by the next page), `TreeContentService`
  (LoadChildDirectoriesAsync for FluentTreeView lazy loading);
  `LicenseFileService` (Singleton, the license texts from `wwwroot/licenses`) and `FluentUILocalizer` (FluentUI's
  built-in strings from SharedResource `FluentUI_*` entries, English fallback).
- **Routes.razor** — Router with OnNavigateAsync auth guard, a private check of its own. The guard's wait shows a
  `LoadingOverlay` placed outside the layout: the Router's own `Navigating` content replaces `MainLayout`, and with it
  the toast provider, so a toast raised just before a navigation would vanish

**JavaScript interop:** FileSelectionDialog calls `selectChildItem` (`wwwroot/js/tree-navigation.js`) for tree
navigation after a folder double-click; the login page posts the sign-in ticket through `adwhSession.rotate`
(`session.js`); `CircuitActivityGate` sends the browser's own `location.replace` towards the login page
when it refuses an activity. Each name is a constant of its caller, but `location.replace`, which two use, in
`Constants/UI/JsFunctions`. The `lang` and `dir` attributes are rendered by `App.razor`; no script sets them.

**Middleware pipeline:** DSM system culture read at startup → path base `/adwh` → forwarded headers → session
capture (`SessionContext`) → request localization → error handling (non-dev) → status
code pages → security headers → WebSockets → hub refused while stopping (503) → hub transport check (WebSockets only
on `/_blazor`) → hub origin check (the page's own origin only, on `/_blazor` and its negotiation) → routing → error,
session and log endpoints → antiforgery → static assets → Razor components with the Interactive Server render mode.
Kestrel accepts request bodies of 4 KB at most (`Program.MaxRequestBodyBytes`, _Security Considerations_).

**Forwarded headers are load-bearing, not cosmetic.** DSM's nginx proxies `/adwh` over loopback, so every
request otherwise reports `127.0.0.1` — which would collapse the per-client login and re-check throttles, keyed by the
address the circuit's connection came from, into a single shared bucket. `XForwardedFor` and `XForwardedProto` are
processed, and only from the loopback
`KnownProxies`. `ForwardLimit` stays at its default of 1: nginx uses `$proxy_add_x_forwarded_for`, which
appends the real peer _after_ anything the client sent, so reading only the last entry is what makes a
forged header harmless. Raising `ForwardLimit` would reintroduce spoofing. `XForwardedProto` is just as
load-bearing: nginx terminates TLS, so without it `Request.Scheme` is always `http` and the hub's origin check refuses
every page served over HTTPS. `ForwardedHeadersTests` pins the trust in `X-Forwarded-For`.

The alias forwards the browser's own `Host` (`$http_host`, port included; `$host` when it is empty, as over HTTP/3).
The HTTP redirect to the login page is absolute and built from it, and the hub's origin check compares against it;
`$host` dropped the port and sent the browser to 443, where `/adwh` is not served. Only `Host`, `Cookie`,
`X-Forwarded-For`, `X-Forwarded-Proto` and the WebSocket pair are set: `X-Real-IP` and `X-Forwarded-Host` were read by
nothing (`ServiceConfigurationTests`).

### 6. Logging

**Purpose:** source-generated `[LoggerMessage]` log methods, inside each class that logs. They used to live
apart, in the `Askyl.Dsm.WebHosting.Logging` project and then folder, behind one `ILog{ClassName}` category interface
per class and a registry of EventId ranges; both are gone, and so are the `{ClassName}Log` extension classes that
followed them beside each class.

Enforced by the built-in `CA1848`, at error in `src/.editorconfig` — no direct `ILogger.LogXxx()` calls allowed —
and, in the markup of `.razor` files, which no analyzer sees, by `UiSourceAuditTests`; a component's code-behind is
plain C#, where `CA1848` fires (measured). The custom ADWH03001 it replaced never fired
on real code: `LogInformation` and its kin are extensions in `LoggerExtensions`, not members of `ILogger`, and its tests
passed on a stub `ILogger` that declared them.

**Key features:** compile-time message validation, zero-allocation logging for performance-critical paths, the
class's own type as the `ILogger<T>` category.

**Placement and naming:** a class that logs injects `ILogger<ClassName>` and is `partial`; its log methods sit in its
own `#region Logging`, the last region of the type, as `private partial void Log{Name}(...)` without a logger
parameter: the generator takes the primary constructor's `ILogger<ClassName>`, and a call reads
`LogSiteStarted(name)`. Code that runs without an instance calls `private static partial void Log{Name}(ILogger
logger, ...)` instead, in the same region, one form per method: `DsmSettingsService` and `GlobalizationSettings`, whose
static helpers run before the instance exists, `DsmApiClient`'s static error check, and the classes below. A component
does the same in its code-behind (`FileSelectionDialog.razor.cs`): the generator never sees a `.razor` file. An event's
name in the log line is its method's, `LogSiteStarted`. Four classes borrow another type's category:

- `Program` sits in the global namespace, outside the `Askyl.Dsm` level override: its static methods, in the
  `public partial class Program` of `Program.cs`, take the `ILogger<App>` the top-level code resolves, and name
  `Microsoft.Extensions.Logging.ILogger` in full because the file also imports Serilog's
- `SessionEndpoints`, a static class, logs under `SessionStore`, whose tickets it redeems
- `LogEndpoints`, a static class, logs under `LogDownloadService`, whose archive it sends, with ids in a block of its
  own (7700001, 7700002)
- `GlobalizationExtensions`, a static class, logs under `GlobalizationSettings`, whose system culture it sets

Every category is therefore the full name of a type under `Askyl.Dsm`, which the Serilog override below covers.

**EventId management:** every `[LoggerMessage]` carries an inline literal that never changes once shipped:
`compare-logs.sh` matches events across versions by id, and names each id's owner from the class that declares it:
the class declared nearest above the id and less indented, in any `.cs` file of the UI project, so a nested class
declared earlier in the body is passed over. Each class's ids sit in a block of their own, normally 100,000 apart
(`FileSystemService` from 1100001, `SiteLifecycleManager` from 1600001); the classes that once shared a category
interface kept their ids and share its block (`DsmSession`, `SessionStore`, `SessionEndpoints` and
`CircuitActivityGate` in 29000xx; `SessionStore`, the category of `SessionEndpoints`' events, took the revocation's
2900005-2900007 from `DsmSession`, and its own 2900016 beside them).
A new log method takes the next number no method uses in its class's block; a new class opens the next free block.
`LogEventIdTests` fails if two methods share an id, or if a method sits where `compare-logs.sh` would credit it to
another class.
All services use `[LoggerMessage]` methods — zero CA2254 warnings.

**Serilog Configuration:**

- Configured in code at the top of `Program.cs`, with only the packages it uses: `Serilog.Extensions.Hosting`,
  `Serilog.Sinks.File` and `Serilog.Sinks.Console`; no `appsettings*.json` carries a `Serilog` section, so a level
  can no longer be changed by editing a file or setting an environment variable
- Production and Testing: `logs/adwh-.txt` under the var folder `ADWH_VAR_DIR` names (_Data Persistence_; the test
  host names its throwaway directory), else relative to the working directory, rolled daily and at 10 MiB, 7 files
  kept, flushed to disk every second; `Information` by default, `Microsoft` and `System` from `Warning`, `Askyl.Dsm`
  from `Debug`. Development: `logs/log-.txt` with the same rolling, `Debug` by default, `Microsoft` from
  `Information`, and the console from `Information` as well. The log folder is made owner-only (700) before the first
  line, except on Windows
- All a site's keeper logs, the site's output above all (event 2500002), goes to a logger of its own (`OpenSiteLog`),
  closed with the keeper's pipes: `logs/sites/<account>-.txt`, in both environments, opened at its first line, rolled
  daily and at 2 MiB, 5 files kept. A verbose or hostile site rotates only its own lines away. The worst case on disk
  is 70 MiB for the application and 10 MiB per site; a deleted site's files go with it (`SiteKeepers.DeleteFolderAsync`)
- Output template: `{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [EventId:{EventId}] {Message:lj}{NewLine}{Exception}`
  (`ApplicationLogFileTests` checks it, with the file's place and name, on the lines the test host writes)
- Graceful flush: the host owns its logger (`UseSerilog(logger, dispose: true)`) and disposes it with its services,
  after every hosted service, the sites included, has stopped: a flush on `ApplicationStopping`, which fires before
  any hosted service stops, once lost every site-stop line. No static `Log.Logger`: test hosts run in parallel, and
  one stopping closed the logger the others shared
- In `Testing` the file sink runs `shared`: a test class's host and those its tests derive from it
  (`WithWebHostBuilder`) write the same day's file in one process, and two plain sinks interleaved lines in it
  (measured: 2 in 518 lines over three runs, none after). On the NAS one host writes alone, unshared
- Activity correlation: not rendered. The only enricher is `FromLogContext` (three enrichers no referenced package
  provided were removed), and the output template does not render the `TraceId`/`SpanId` Serilog captures on its own
- Package stop: Kestrel stops before the hosted services, within the same 125 s budget; a request still running then
  (a site stop from the interface, a runtime installation) delays the sites' SIGTERM by its own length. Written for
  the Web API: those operations now run in a circuit, and whether an open circuit delays the stop the same way
  is not measured

---

## Design Patterns & Principles

### 1. Dependency Injection (DI)

**Patterns Used:**

- **Singleton:** DsmApiClient, DsmCertificatePolicy, IRootListenerProbe, DsmConnectionDiagnosticService, DownloaderService,
  RuntimeService (the Singleton IAssemblyRuntimeDetector depends on it), WebSiteHostingService, IAssemblyRuntimeDetector,
  SessionStore, the shared rate limiter and the four keyed throttles drawn from it
- **Scoped** (a scope is one circuit, or one HTTP request): SessionContext, DsmSession, CircuitCulture, UI services, and
  `CircuitActivityGate` as the circuit's `CircuitHandler`
- **Background Service:** WebSiteHostingService implements IHostedService; DsmWebConfigurationWatcher is a second one,
  reloading the DSM settings when DSM.json changes

**Architectural Trade-off — Singleton `DsmApiClient`:**

`DsmApiClient` is a pure HTTP client with no per-session state (SID passed per-call via `HttpRequestMessage` cookie). Singleton because:

1. **Shared `ApiInformations`:** API metadata cached via lazy-init under a private `SemaphoreSlim` — fetched lazily, and again before
   every login (`ConfirmDsmAsync`)
2. **`HttpClient` reuse:** Named client with connection pooling
3. **`BackgroundService` anchor:** `WebSiteHostingService` (Singleton) calls services using `DsmApiClient`, passed by its callers

**Mitigation:** `DsmApiClient` keeps no SID at all. `ExecuteAsync` takes the SID as a parameter and `ExecutePostAsync`
attaches it as DSM's `id` cookie to each `HttpRequestMessage`, with, on a login, the browser's device token as DSM's
`did` cookie; the handler keeps no cookie of its own. Session validation cache: 1-minute TTL.

Note: `DsmApiClient` is consumed by the Scoped `IDsmSession`, which finds its SID in the `SessionStore` through the
identifier its scope captured. Components use neither directly: each calls `Data/Contracts` service interfaces, and
the implementations that reach DSM (`AuthenticationService`, `FileSystemService`, `ReverseProxyManagerService`,
`SiteAccountService`) inject `IDsmSession`.

**Service Lifetime Hierarchy:**

```text
Singleton
├── DsmApiClient
├── AssemblyRuntimeDetector
│   └── RuntimeService (stateless)
│       └── DownloaderService
├── DsmConnectionDiagnosticService
├── DsmCertificatePolicy
├── IRootListenerProbe (ProcNetTcpRootListenerProbe)
├── SessionStore (sessions and sign-in tickets)
└── WebSiteHostingService (BackgroundService)
    └── SiteLifecycleManager (per-instance)

Scoped (per circuit, or per HTTP request)
├── SessionContext
│   ├── DsmSession
│   └── CircuitCulture
├── AuthenticationService
└── LogDownloadService
```

### 2. Result Pattern

Strongly-typed success/failure results instead of exceptions for control flow. Eliminates null checks, provides cleaner UI error handling.

### 3. Repository/Service Facade Pattern

```text
Contracts (Data layer)          →  Implementations (Ui.Services)
─────────────────────────          ───────────────────────────┬───────
IWebSiteHostingService            WebSiteHostingService       │
IAuthenticationService            AuthenticationService        │ (Server-side)
IReverseProxyManagerService       ReverseProxyManagerService   │
IFileSystemService                FileSystemService            │
                                                                        ↓
                                                              DsmApiClient (Infrastructure)
```

### 4. Background Service Pattern

```text
WebSiteHostingService (BackgroundService, Singleton)
├── Orchestrates instances via ConcurrentDictionary<Guid, SiteEntry>
├── SiteEntry pairs WebSiteInstance + SiteLifecycleManager
├── Loads configurations from JSON on startup
├── Detects required framework on init (sets RequiredFramework — not persisted)
├── Refuses an add while websites.json holds sites it did not load at startup (unreadable then, repaired since)
├── Assigns a new site the first port of 64001–64099 no site holds, nothing listens on and no other DSM rule forwards
│   to; an edit keeps it
├── Refuses a name another site has before any DSM call (ValidateNameNotShared, ApiErrorCode.NameInUse), beside the
│   address check; the persisted check stays as the backstop
├── Refuses to start a disabled site, the Start button included; a requested start prepares the site's account first,
│   under the lock of the adds, edits and removals: an edit may be moving it
├── Stops a running site before an edit moves its application, since its account then loses the previous folder, and its
│   keeper too when that account was deleted in DSM, since it gets a new folder of pipes; a failed edit starts it again
├── Listens for the keeper of a site added without a start: the start of another site brings one all the same
├── Stops a deleted site whatever it reads as, which also cancels a pending automatic restart; decides an edit's
│   restart from the lifecycle manager's live state, never the instance's cached IsRunning
└── Delegates per-site process management to SiteLifecycleManager

SiteLifecycleManager (Per-instance, Thread-safe)
├── Starts/stops its site through the site's keeper (ISiteKeeper, unit-testable)
├── Has DSM bring the keeper when an administrator starts the site, and waits for it 30 s; without a session (the
│   package's start, an automatic restart) starts the site once it arrives
├── Validates framework compatibility on start
├── Configures environment variables (ASPNETCORE_URLS, ASPNETCORE_ENVIRONMENT, custom vars), none of which may
│   override the first two: WebSiteConfiguration refuses ASPNETCORE_URLS, URLS, DOTNET_URLS, ASPNETCORE_ENVIRONMENT,
│   DOTNET_ENVIRONMENT and any endpoint of Kestrel's configuration (Kestrel__Endpoints__*, or with ':', with or
│   without the ASPNETCORE_/DOTNET_ prefix), in any case (measured on ASP.NET Core 10: each overrides the package's
│   value; the *_PORTS names and Kestrel__EndpointDefaults__* do not). A site's own appsettings.json can still fix
│   its address (open-technical-items.md)
├── Graceful shutdown: SIGTERM to the site's whole process group
├── Async WaitForExitAsync with linked cancellation token + timeout
├── Force kill fallback, of the whole process group
├── Exit nobody asked for (WaitForExitAsync ends, no requested stop; the keeper says it, or is gone, which is looked at
│   every 5 s): logged with its code (1600023); an enabled site
│   restarts after 5 s (1600024), at most 3 times within 10 minutes (TimeProvider), else is left stopped with a warning
│   (1600025); a requested start or stop, a disposal or a disabling edit cancels a pending restart, and a requested
│   start that starts the process clears the count of automatic restarts
├── Thread-safe via a SemaphoreSlim per site: one start, stop, disposal or automatic restart at a time (no TOCTOU race)
└── Running state read without the lock, so a stop in progress never delays the home grid
```

#### Site Accounts and Keepers

A hosted site is the part of the package exposed to the internet by design. It runs as a DSM account of its own,
disabled from its creation (nobody can sign in with it) and named `adwh-<site>-<4 hex>`, which reaches the site's
folder and nothing else of the NAS that DSM lets one close, but for a subfolder of its own shared folder to which
someone gave the users an entry of its own. The package has no root and no way to start or signal another account's
process. One task of DSM's Task Scheduler has: "ASkyl DSM Web Hosting", root's, which the installation wizard has the
administrator create. It hands each site's keeper (`target/bin/site.sh`) to systemd, as that site's account. The keeper
decides nothing: the package keeps the whole lifecycle (`SiteLifecycleManager`) and gives orders.

```text
Administrator's session                  Package (own account)                    Site's account
SiteAccountService ── DSM API ──►  account, permissions
        └── run ──►  DSM's task (root) ──► systemd ───────────────────────►  site.sh ──► dotnet <application>
                                   SiteLifecycleManager                        ▲  │
                                     └─ SiteKeeper ── orders ──────────────────┘  │
                                                   ◄── events, output ────────────┘
```

- **The task**: one line, which runs `scripts/start-sites.sh`. DSM runs it when the NAS starts, and when `LaunchAsync` asks
  with an administrator's session. The script gives systemd the template `scripts/adwh-site@.service`, whose instance
  name is the account, and starts one instance for each folder `var/sites/adwh-*` named after a DSM account; one already
  running is left alone. The start of one site also brings the keepers of the stopped ones, which are sent away at once.
  An instance whose folder is gone is killed: a removal runs the task for that, since the site's code can freeze its
  keeper (`SIGSTOP`), which no order then reaches
- **What root trusts**: `/var/packages/<package>/scripts/`, which DSM keeps root's, folder and files, and where the
  package's own account is refused (measured on DSM 7.2.2; the same owner and modes on 7.4). `target/` and `var/` are
  that account's: root runs nothing from them, and takes only names from `var/sites`. An installation or an upgrade
  replaces the script without asking for the password again, which the maintainer accepted: installing a package this way
  is an administrator's act, in Package Center
- **Why root's**: a task owned by the site's account needs no password, but DSM opens the task's script and output as its
  owner. With the Task Scheduler's option that saves the results in a shared folder, which the account is refused, the
  task ended before its first line, at each start (`dsm-api-notes.md`)
- **The wizard** (`spk-project/wizard/`, built into `WIZARD_UIFILES` by `build-spk.sh`): its step runs in the
  administrator's Package Center. It asks DSM for the task and passes by itself when it is there as this version writes
  it; otherwise it has DSM confirm the password, and creates or replaces the task with the token DSM answers. The field is
  emptied as soon as a button of the step is pressed, and when the step passes by itself, since DSM hands every field to
  the package's scripts (`WizardStepTests`). The uninstall's step deletes the task. `INFO` allows no silent installation,
  upgrade or uninstall, which would skip these steps. An installation by `synopkg` shows no wizard: without the task,
  **Start** says how to get it
- **What systemd adds**: a group of its own for each site, so whatever the site started ends with its keeper, and
  nothing of DSM's web service comes along, neither its priority nor the administrator's session (measured). A keeper
  killed by a full memory or by `kill -9` comes back by itself (`Restart=on-failure`), and its site with it; after a plain
  `kill`, which systemd takes for a normal end, **Start** brings it back. When the NAS shuts down, systemd stops
  the package first, whose own unit each site's is ordered before (`Before=`), and the package gives each site its stop
  timeout. Without that order systemd killed a site at once, whatever `TimeoutStopSec` said (both measured)
- **The channel**: `var/sites/<account>/`, made by `SiteKeepers.CreateFolderAsync`: the pipes `orders`, `events` and
  `output`, the `command` file (the site's folder, program, argument and variables, NUL-separated, so no other account
  reads them in a command line; `:` in a variable's name becomes `__`, but one whose name no shell can export, with a
  `.` for instance, does show there for an instant at each start) and `home/`, the site's `HOME`. DSM's own access control opens it to the package and
  that account; the account writes in `home/` and through the pipes, and can neither replace a pipe nor `command`
- **Orders** `start <run>`, `stop`, `kill`, `end`; **events** `ready <pid>`, `exit <run> <code>`. The package numbers
  each run, so a site writing its own "events" cannot end the next one; anything else is logged and dropped. A "ready" of
  a process that is not there is one of those, and of one gone by the time its site starts counts as an automatic restart
- **Nothing is waited for without a limit**: the site's code runs as the account that owns the keeper, and can stop it
  and fill the pipes. An order waits 1 s, after which that keeper counts as gone; the uninstall's farewell
  (`dismiss_site_keepers`), 2 s; the deletion of a site's folder, 30 s, what is left of it going at the package's next
  start (`start-stop-status`), on its own: a site can leave millions of files, or a folder nobody can delete. The
  events are read ten times a second, 64 bytes at a time, the output with a pause of 1 ms, and each pipe away from the
  thread that opens it. The folder is deleted with `rm`, which a folder swapped for a link meanwhile leads nowhere;
  .NET's `Directory.Delete` followed it (both measured)
- **The package gone**: the package holds the pipes open, so the end of `orders` means that it is gone. The keeper stops
  its site, waits for the package's return, then runs itself again from the file an upgrade may have replaced. A
  restart of the package therefore brings its sites back without DSM and without a session
- **The NAS starting**: DSM runs the task as well as the package, in no set order. A keeper found or arriving
  for a site to start gets its order; one for a site left stopped, disabled, past its restarts or whose start failed is
  sent away. A stopped site costs no process, a running one less than 1 MB for its keeper (PSS, measured)
- **The account's rights** (`SiteAccountService.PrepareAsync`, in this order): the account, its channel, DSM's "No
  access" on every shared folder but its own (every DSM account is in `users`, to which shared folders are often open),
  the entries on its own share (_Site Folder Permissions_). A removal deletes the channel first, or the start of another
  site would bring a keeper back, then runs the task, and deletes the account after its permissions, which would otherwise stay in DSM naming nobody
- **Repairs**: every start asked for, and every save of an enabled site, prepares the account again. What an
  administrator can undo in DSM or File Station is therefore mended by **Start**: an account deleted by hand, a
  shared folder created since, or an encrypted one locked at the time (a warning in the log names it), an application deployed by replacing its folder, whose permissions went with the old one.
  The task itself takes a password, so a new installation. The channel of an account deleted
  by hand is open to that one alone: it is moved out of the way and deleted before the account is made again

A site of a local run has no account and does not start: `SiteKeepers.IsAvailable` is false outside DSM. Nor is its file
looked for, its path being the NAS's: the exception, though handled, stopped the debugger at each launch. The tests run
the real `site.sh` against the package's end of the pipes, as the account running them (`SiteKeeperTests`), and the
task's script against folders of their own (`SitesTaskTests`): what
separates the accounts is DSM's, and is measured on the Virtual DSM.

### 5. Request Body

`DsmApiClient.ExecuteAsync<R>` posts whatever `IApiParameters.ToContent()` returns. `ApiParametersBase` always sends
`application/x-www-form-urlencoded` with `api`, `version` and `method` first; the payload follows as a field per
property, or as one URL-encoded JSON field when the class sets `JsonParameterName` (`DsmRequestWireFormatTests` pins
the bytes of every class).

### 6. Request Timing

`DsmApiClient` times each DSM request with `Stopwatch.GetTimestamp()` and logs it (`LogApiRequest`, event 2000001)
in a `finally`, success or exception, in whole milliseconds as `compare-logs.sh` reads them. The log reads a
captured status rather than the response, because the response is disposed first.

---

## Technical Stack

| Component | Technology | Purpose |
|-----------|------------|---------|
| **Runtime** | .NET 10 | Application framework |
| **UI Framework** | Blazor Web App (Interactive Server) | Server-rendered host page, interactivity in a SignalR circuit over WebSockets |
| **UI Components** | FluentUI Blazor 5 | Fluent 2 component library (web components v3) |
| **Logging** | Serilog | Structured logging |
| **HTTP Client** | Microsoft.Extensions.Http | HttpClient factory |
| **.NET Releases** | Microsoft.Deployment.DotNet.Releases | Version detection |
| **Analyzer Rules** | Roslynator.Analyzers + Formatting.Analyzers | Code style enforcement |

---

## Data Models & API Integration

### Core Domain Models

- **WebSiteConfiguration** — main config model (name, path, port, SSL, environment variables) and its validation rules
  (`IValidatableObject`)
- **WebSiteInstance** — runtime instance wrapping configuration + running state

### DSM API Integration

#### Authentication Flow

The login form runs inside the circuit, which cannot set a cookie: a successful sign-in ends with a one-shot ticket
the browser redeems over HTTP for the session cookie.

```text
1. Login form (in the circuit) → AuthenticationService.LoginAsync(login, password, otpCode): the login throttle per
   client address (the address the circuit's connection came from): twenty failed sign-ins an hour, checked without
   spending one, then five attempts a minute; only an attempt that does not sign in, a timeout included, spends one of
   the hour, and each window's refusal says its own wait. Then the credentials' own rules (`LoginCredentials`,
   `IValidatableObject`)
2. DsmSettingsService → endpoint read at startup, on each diagnostic run and whenever DSM.json changes; language read
   once at startup. Endpoint: 127.0.0.1 on
   the HTTPS port of DSM.json (default 5001), or the host and port of ADWH_DSM_URL when set; the language from
   DsmSettings:ConfigPath (default /etc/synoinfo.conf), falling back to the default when the file is missing
3. DsmApiClient.ConfirmDsmAsync() → SYNO.API.Info re-run before every login under its lock (other calls use the
   lazy EnsureInitializedAsync())
4. DsmSession.AuthenticateAsync() → auth.login API call, presenting the browser's `ADWH.Device` cookie (copied by
   SessionContext), once checked to be base64 text, as DSM's `did` cookie: DSM's Account Protection trusts a client
   by it, so a browser that signed in before keeps signing in while wrong passwords lock the account for unknown
   clients (measured, `dsm-api-notes.md`). The `did` DSM answers travels with the ticket and replaces the cookie at
   step 8 (HttpOnly, Secure, Strict, 365 days, kept across sign-outs).
   On a NAS the login is made twice (`DsmSession.OpenFromNetworkAsync`): from loopback, without the verification code,
   to check the password; then, only once DSM took it, from the NAS's own network address, with the code, for the
   session that is kept. DSM refuses to create an account (`105`) to a session opened from loopback, and its Auto Block
   counts the wrong passwords of the network address, never those of loopback; a code serves only once (all measured,
   `dsm-api-notes.md`). A wrong code (`404`) ends the sign-in there: sent again from loopback, each mistake counted
   twice towards DSM's lock of the account. Refused otherwise from that address, the administrator is signed in with the
   loopback session all the same (2900017, 2900018): only adding a site then fails
5. Administrator check (see Session Validation) → non-administrators are refused, and the SID DSM just
   issued them is revoked rather than abandoned
6. SYNO.Core.UserSettings.get (best effort) → the user's language, date and time formats
7. SessionStore.IssueTicket() → the session entry (SID, user name, language, formats) waits under a fresh 32-byte
   ticket, redeemable once within 30 s (`SessionTicketLifetimeSeconds`, checked against the clock); one never redeemed
   has its SID revoked on DSM when those 30 s end (a one-shot timer, event 2900016, then 2900005-2900007)
8. The login page posts the ticket to `session/rotate` through a hidden form (`session.js`): never in a URL, so
   never in the history or nginx's access log. The ticket doubles as the endpoint's CSRF token
9. SessionEndpoints, after its own throttle (ten redemptions a minute per client address, refused before the form is
   read, refusals logged once per address and minute, events 2900011 and 2900015; a form past the 4 KB body limit or
   malformed is refused too) → SessionStore.Redeem() consumes the ticket atomically (`Interlocked.Exchange` on its
   flag: one request, or the ticket's expiry, wins; a replayed or expired ticket goes back to the login page), opens
   the session under a fresh 32-byte
   identifier, sets it as `__Host-ADWH.Session` (HttpOnly, Secure, SameSite=Strict, Path=/, no expiry) and redirects
   to the home page: a new circuit, already in the user's language
   Both cookies are `Secure`, which browsers refuse to store over plain HTTP, so the login page shows a
   "connection not secure" card with a link to the HTTPS version instead of the form, except on a loopback host, where
   browsers keep Secure cookies (`DsmHttpsEndpoint`, DSM's HTTPS port read from the DSM settings for each circuit)
```

The fresh identifier at each sign-in replaces the former `ADWH.Binding` cookie: an ASP.NET Core session key could not
be rotated, so a cookie planted before its owner signed in would have carried their SID afterwards. A planted
`__Host-ADWH.Session` is now simply overwritten, and the `__Host-` prefix stops a subdomain from setting one. A refused
login never receives a ticket. Unchanged: cookies ignore ports, so a hostile service on another port of the same
host name can read or plant cookies for ADWH. Binding the ticket to the browser was left out: one more cookie against
an attack that already requires a malicious DSM administrator. What no longer
needs a malicious administrator is driving the interface from such a page: the hub and its negotiation answer 403
unless `Origin` is the page's own, so script on another port of the NAS's name (an XSS in a hosted site)
cannot open a circuit with the administrator's cookie. And whatever holds port 64000 receives only the package's own
cookies, never DSM's session (_Nginx Reverse Proxy Integration_).

A login that throws before DSM answers re-runs the connection diagnostic; when DSM is unreachable the result
carries `ApiErrorCode.DsmUnreachable` and the login page shows the diagnostic. An administrator check that fails
without DSM's answer after DSM issued the SID (a transport error, a status other than 200, no answer within its
budget) revokes it first, as a refused one does, the revocation within a budget of its own; only the caller's own
cancellation revokes nothing, since it would cancel the revocation too. `AuthenticationService` catches
anything from `ConnectAsync` except the caller's own cancellation; `DsmSession` gives each DSM call of the sign-in
its own `DsmLoginTimeoutSeconds` (10 s each: the `SYNO.API.Info` handshake, the login, the administrator check, the
preferences, a revocation), so that a slow but alive DSM signs in and one that
never answers still ends on the diagnostic after one call's budget, while the overlay counts the seconds
(`DsmSessionTests`). A DSM answering every call just inside its budget makes a sign-in last about 40 s (reasoned). DSM takes seconds to refuse a wrong password, which bounds the budget from below. There
is no HTTP timeout between the page and the service any more. The navigation guard denies on any exception:
one that escaped it read to Blazor as a cancelled task, which `ComponentBase` drops, so the Router rendered the page
anyway (measured in Chrome on the WebAssembly client, the home page shown to a visitor who never signed in).

`ConnectAsync` returns an `ApiResult<string>` (the ticket) rather than a bool so the caller can distinguish invalid credentials
(`ApiErrorCode.Unauthorized`) from a valid non-administrator (`ApiErrorCode.Forbidden`) and localize each.

#### Session Validation

`DsmSession.ValidateSessionAsync()` decides whether a scope's browser holds a live session:

1. Find the entry of the identifier the scope captured (`SessionStore.Find`, which slides its 30-minute expiry,
   `SessionTimeoutMinutes`); none → false
2. Check the 1-minute TTL validation cache, keyed by SID
3. If expired: call `SYNO.Core.User.get` with the entry's user name
4. Anything other than an explicit success → false; no response at all (a status other than 200, nginx's 502 while
   DSM restarts its services for one) is no answer, and throws
5. Cache result for 1 minute (absolute, so a session revoked on the NAS is not kept alive by clicks)

`AuthenticationService.IsAuthenticatedAsync()` wraps it for the HTTP check and the router guard: a browser whose
session DSM refuses loses it (`Disconnect`: the entry is removed and its cache entry evicted). The circuit gate and the
log archive endpoint call one check, `CircuitActivityGate.IsSessionValidAsync`, and refuse.

The DSM call gets one budget, `DsmLoginTimeoutSeconds`, as each call of a sign-in does. A DSM that takes connections and never answers
used to hold every navigation until the browser gave up. Past the budget, on any failure before DSM answers, or on
a status other than 200, `IsAuthenticatedAsync` refuses like step 4 (event 1000008,
`LogSessionValidationTransportFailed`) but keeps the session, which DSM never refused, and re-runs the connection
diagnostic, so the login page opens on it; the gate fails closed the same way (`LogCircuitSessionCheckFailed`).

**API Choice:** `SYNO.API.Auth` only has `login`/`logout`. `SYNO.Core.User.get` is the lightest API that validates session state.

#### Session Revocation

`DisconnectAsync` calls `SessionStore.RevokeAsync` (`SYNO.API.Auth.logout`) for the current SID, then removes the
session entry, which ends the
session for every tab holding its identifier at their next activity, and evicts its validation cache entry; the home
page then reloads the login page, a new circuit in the system or browser language. The cookie left behind maps to
nothing and is overwritten at the next sign-in. A captured identifier cannot be replayed, nor the SID against the NAS.
`Disconnect` is the local-only
variant, correct only where the SID is already known to be dead — session validation failing, for
instance. Revocation failures are logged and swallowed: clearing the local session must succeed even
when the NAS is unreachable, or an outage would leave users unable to log out. EventIds 2900005-2900007
distinguish revoked, refused and unreachable, which is how the call is confirmed against a real NAS —
the DSM Core APIs are undocumented, so the log is the evidence.

The same revocation ends the SID of a sign-in ticket never redeemed, 30 s after it was issued, after event 2900016.
A redemption and the expiry consume the ticket atomically, so only one acts; the timer's work runs in an
async method, so nothing it throws reaches the timer's thread. A ticket still pending when the process stops is not
revoked: its timer dies with it.

**Why it fails closed:** `SYNO.Core.User.get` is admin-only, so this check is also the application's
administrator gate — a non-administrator receives a permission error and is rejected. An earlier version
accepted every outcome except error `-4`, which admitted exactly those users. `ConnectAsync` runs the same
check at login so non-administrators are refused there rather than on their next request.

#### Connection Diagnostic

`DsmConnectionDiagnosticService` (Singleton, `Ui/Services/`) runs three checks in order and stops at the first
failure: DSM answers on its HTTPS port, the connection is trusted, `SYNO.API.Info` answers. The checks themselves
are stateless (`DsmConnectionChecks`) and connect to `IDsmSettingsService.Server` and `Port`.

- **Bounded steps:** each network step is bounded by `DsmDiagnosticStepTimeoutSeconds` (3). The await itself is
  bounded with `WaitAsync`, since a name lookup (only with `ADWH_DSM_URL`) ignores its token on Linux and macOS;
  the `SYNO.API.Info` probe is bounded the same way.
- **Observe, never bypass:** the trust check runs a real handshake under `DsmCertificatePolicy`, the policy of the
  DSM client, so it accepts exactly what the application would. A refusal is `NotTrusted` — on the NAS, DSM does
  not hold the loopback port; from a developer machine, the certificate fails validation — and its
  `SslPolicyErrors` go to the log (event 3100004). A handshake that breaks without a refusal is `HandshakeFailed`.
  Its exception, like that of a failed `SYNO.API.Info` probe, goes to the log at Debug (event 3100005), and the
  line reporting the failed check (3100002) carries the HTTP status the API answered with: a frozen DSM, an nginx
  502 and another service answering no longer log the same line.
- **Cached, serialized, coalesced:** every run starts with `Reload()`, which re-reads `DSM.json`, so a port changed
  in DSM is picked up. Runs are serialized, and a caller that queued behind a run started after it asked reuses
  that run. Runs ignore the caller's token, so a cancelled request cannot poison the shared result.
- **Always a report:** a catch-all turns anything a check does not classify — a `Reload()` that throws included —
  into `DsmCheckFailure.Unexpected` (event 3100003), so a run ends in a cached report, never an error.
- **Triggers:** the first login-page visit computes the report; the Re-check button, a failed login and a session
  validation DSM never answered recompute it. A login page that receives an unhealthy report asks for one re-check
  before showing it, since the failure may be over. It asks whether the browser is still signed in only once the
  report is not unhealthy, so a hanging DSM costs it no second timeout, and re-reads the report after a no, which a
  check that never reached DSM refreshed. Both re-checks from the page go through `DiagnosticRecheck`, five
  a minute per client address in a bucket of their own (the login's is separate); a refused re-check leaves the kept
  report and says so.
- **What anonymous visitors see:** a healthy report reaches the login page as nothing but `IsHealthy` and `CheckedAt`.
  `Login.razor` shows `DsmDiagnosticPanel` (a non-dismissible error bar whose remedies name the port and DSM's own
  _Control Panel > Login Portal > DSM_ setting, in English and French) in place of the form while the report is
  unhealthy. An unhealthy report carries DSM's port and every check, never the address checked, which only the
  log names.

#### FileStation Operations

`SYNO.FileStation.List` (`list_share`, `list`) backs the directory browser, and `SYNO.Core.ACL` (`get`, `set`,
`status`, `stop`) backs the site access grant. No upload, download, delete, mkdir, move or copy operation is implemented.
An entry whose answer lacks its real path or modification time is logged (event 1100021) and left out, rather than
failing the whole listing.

**Site Folder Permissions:** `GrantSiteAccessAsync` writes, with the administrator's session, what a site needs on its
shared folder's path, each folder the way DSM's own editor does (`get`, every explicit entry sent back with the new
ones, `set`, `status` until finished, `stop`; `dsm-api-notes.md`):

- on the shared folder: a refusal to read and write, inherited by all it holds, and passage for this folder only;
- on each folder in between: passage only;
- on the site's folder, inherited by all it holds: everything but changing the permissions, so that the site writes its
  own logs or its database there. The entry set there wins over the inherited refusal.

The package itself gets passage, and Read on the site's folder, to detect the application's framework. Nobody is asked:
the administrator chose the application, and nothing else is opened. `RevokeSiteAccessAsync` takes the site's entries
back when it moves or goes. Refused before anything is written there, and said on the dialog:

- an application at the root of its share, whose folder is the share itself;
- a path whose real path does not end with its share path, a home folder (`/home` is `/volume1/homes/<user>`) or a USB
  share: each folder's real path is derived from the share path;
- a folder under Linux permissions (`is_acl: false`, as a copy over SSH leaves it): writing an ACL there converts it with
  entries DSM derives from the mode bits, and the files inside stay unreadable;
- a folder another site uses, above or below it: each site writes in its own (`ValidateFolderNotShared`).

An ACL answer without an entry `level` or `is_inherited` is refused before any write: `set` would otherwise drop the
folder's own entries or its inheritance. Every folder is read before any is written. A site writes in its folder, so the
package reads the files there within bounds of size and time, and never a pipe (`SiteFile`): one in place of a file would
block it, and a link to another site's would take what that site's keeper wrote.
Starting a site opens its file first, so an unreadable one is reported as such (event 1600021) rather than as missing.

---

## UI Architecture

### Rendering Strategy

**Render mode:** `AddRazorComponents().AddInteractiveServerComponents()` — Interactive Server only (it
was Interactive WebAssembly before). `App.razor` renders `Routes` and `HeadOutlet` with
`new InteractiveServerRenderMode(prerender: false)`: no page runs twice, and nothing interactive renders before the
circuit opens. `App.razor` itself renders statically on the server, once per HTTP request.

**Why:** the product's criterion is the least RAM, CPU and disk on the NAS. Measured on the Virtual DSM against
0.8.6, one run each, on the migration's final pre-release build: admin process RSS lower at every step (116.0 MB idle
against 130.3, 174.0 MB with one tab against 182.4, 183.3 MB with three tabs against 196.0, 188.2 MB once the tabs
closed against 197.6; gaps of this size are close to Server GC noise), each further circuit about 4.6 MB, an SPK of
149,658,112 bytes against 168,096,256 (11 % smaller), `admin-ui` 27.4 MiB against 59.6, and a first visit of 201 KiB
in 17 requests and 0.85 s against 3,991 KiB in 107 and 1.6 s. Repeat visits could not be compared: with the Virtual
DSM's self-signed certificate, Chrome caches nothing.

**Transport: WebSockets only.** The host page starts Blazor with `configureSignalR` set to
`{ transport: WebSockets }`, negotiation kept (skipped, every reconnection attempt against a restarting server
showed Blazor's error bar, which only a failed negotiation avoids), and a middleware after `UseWebSockets` answers 400 to any
non-WebSocket request on the hub's own path (`/_blazor`, trailing slash included, which routing matches too); the
negotiation and the other paths below it stay reachable (`BlazorHubTransportTests`). A proxy that blocks WebSockets gets a clear failure rather than long polling, a
second transport nobody measured. DSM's nginx passes the upgrade (`Connection $connection_upgrade`, see _Nginx
Reverse Proxy Integration_), and its 150 s `proxy_read_timeout` stays above twice SignalR's 15 s keep-alive, or
nginx would close an idle circuit (`ServiceConfigurationTests`). The CSP no longer grants `'wasm-unsafe-eval'`.

**Origin check.** A second middleware answers 403 on the hub's path and its negotiation, trailing slash included,
unless `Origin` equals the request's own origin as this process sees it after the forwarded headers
(`X-Forwarded-Proto`'s scheme, the browser's `Host` with its port); a missing `Origin` is refused too. Seen
over HTTP, the HTTPS origin of the same host and port is accepted too: a proxy that ends TLS in front of DSM reaches
it over HTTP, and only it serves HTTPS on that authority; never the reverse, which would be a downgrade.
`Host` carries no port for 80 and 443, so those two are not told apart: harmless, the `Secure` session cookie never
travels over `ws://` and browsers block an HTTPS page's `ws://`. Browsers always send `Origin` on a WebSocket
handshake and on a POST; a refusal is logged with the client address and both origins, each cut to 128 characters
(`MaxLoggedOriginLength`), at most once per client address and minute (EventId 3000004). The disconnect beacon
and the initializers below `/_blazor` are left alone. A proxy in front of DSM that rewrites `Host` still has its
circuits refused (reasoned, not measured): the application cannot tell its upstream name from a foreign one without
trusting a header DSM's nginx does not forward.

**What stays HTTP:** the host page, `POST session/rotate`, `GET logs/archive`, the two error endpoints and static
assets. Everything else goes through the circuit. The log archive left it in the fresh review: the circuit carried it whole, in
memory on both sides and within Blazor's one-minute JavaScript call limit. `LogEndpoints` now zips the logs straight
into the response (`ZipArchive.CreateAsync`, one file at a time), with `Cache-Control: no-store` and the usual name,
after the circuit gate's own check: DSM's confirmation within `DsmLoginTimeoutSeconds`, and no session, a refusal, no
answer or a failure all redirect to `/login` (`LogEndpointsTests`), the refusal logged at most once per client
address and minute. .NET 10's zip entry stream still disposes
synchronously, so that response alone allows synchronous IO: about 10 KB per file, measured (a `shortcut:` comment in
`LogEndpoints`). The home page's button is a `FluentAnchorButton` with `ForceLoad`, whose same-origin navigation
FluentUI hands to `Blazor.navigateTo(…, forceLoad)`: a real browser navigation, which the attachment answers without
leaving the page (read from FluentUI's script, not measured in a browser).

**Components call the services.** A component injects a `Data/Contracts` interface and awaits it in-process, with no
Web API in between: one implementation per contract, the same interfaces the bUnit tests mock. Long operations (a
site stop may wait for its whole shutdown timeout) have no HTTP timeout any more, and the components pass them no
cancellation token, so a dropped circuit cannot cancel a stop half way: `WebSiteHostingService` completes it, and a
reload shows the real state.

**Reconnection.** Blazor's own behaviour stays: the reconnection dialog (`ReconnectModal`, from the .NET 10
template, its texts translated, one message at a time: the countdown replaces the first attempt's message, since
Blazor keeps both classes on while it retries), retries, and a reload once the server rejects the circuit, as after a
package restart. Measured on the spike with Blazor's default dialog: a restart with a page open showed the dialog
after 1 s and, after the automatic reload, the login page after 8 s; 0.8.6 showed nothing until the next click landed
on the login page.

A stopping server answers 503 on the hub's path, its negotiation included. SignalR closes every circuit as the stop
begins and the browser reconnects at once; a negotiation the stopping server still accepted ended in a refused
WebSocket, which Blazor shows as its error bar, since blazor.web.js stays quiet only when the negotiation itself fails
(`BlazorHubTransportTests` negotiates during a stop). Measured on the Virtual DSM, ten package stops with the login
page open: the error bar in five before, every stop that took 2 s (the other five took 32 s, an accepted WebSocket
holding the shutdown), and in none after, every stop then taking 2 to 3 s. A restart with a signed-in page still
shows no bar and lands on the login page after 7 s.

### Component Hierarchy

```text
App.razor (Root — statically rendered host page; FluentUI 5 follows the system theme by default)
└── Routes (InteractiveServer, no prerendering)
    └── MainLayout.razor (FluentLayout with Header/Content items, ReconnectModal)
        ├── Home.razor (Dashboard with website grid)
        ├── Login.razor (Authentication)
        └── NotFound.razor (404)

Dialogs (Overlay)
├── WebSiteConfigurationDialog.razor
├── FileSelectionDialog.razor
├── DotnetVersionsDialog.razor
├── AspNetReleasesDialog.razor
└── LicensesDialog.razor
```

### State Management

- **Process:** `SessionStore` (sessions by opaque identifier, in `IMemoryCache`: a package restart signs everyone
  out), `WebSiteHostingService` singleton, `WebSitesConfigurationService`
- **Circuit:** the scoped services (`SessionContext`, `DsmSession`, `CircuitCulture`), local component state, FluentUI
  Dialog state, WorkingStateBase disposable pattern (no interface — abstract base class handing out a disposable scope)
- **Browser:** the session cookie and the DSM device token, nothing else

### FluentUI 5 Notes

The UI moved from FluentUI 4.14.5 to 5.0.1. Version 5 is a rewrite, and most of what it changed
compiles. What the move established, for whoever touches the UI or the next major:

- **The build cannot tell.** A removed component compiles to an inert element with warning RZ10012, fatal
  only because warnings are. A removed parameter is captured as an HTML attribute with no diagnostic at
  all. `UiSourceAuditTests` checks every attribute against the component's parameters.
- **Trust the assembly, not the migration guide.** The guide disagreed with 5.0.1 in several places.
- **CDN loaders.** `FluentNumberInput`, `FluentTextInput` with `MaskPattern`, and `FluentSortableList` load
  IMask or Sortable from unpkg.com at runtime. The CSP refuses them, so `RealTimeNumberField` wraps
  `FluentTextInput` instead.
- **Message boxes** render their text as sanitized HTML and throw on a stray `<`. Use the `Show*TextAsync`
  helpers.
- **Defaults that changed.** These are restored in `AddFluentUIComponentsWithDefaults()`, the CSS or the markup:
  - `FluentStack` has no gap of its own.
  - A vertical `fluent-divider` is 84px tall, because its empty-divider rule never matches.
  - A `FluentButton` with a child `FluentIcon` needs `IconOnly`.
  - Icons take `currentColor` instead of the accent colour. That one was kept on purpose.
  - Every input field with a visible label carries a 12px vertical margin of its own
    (`DefaultStyles.FluentFieldClass`, `my-3-o`; a field without a label, such as the releases toolbar's channel
    select, never had it), and `reboot.css` puts 0.75rem under every heading. Added to a stack's gap they spaced a
    form's rows unevenly, 10, 22 or 34px depending on what sat on each side (measured in the site dialog). Every form
    follows one model instead: the field margin is turned off, a form heading carries the `form-heading` class, and
    the stacks space everything, `LayoutConstants.FieldGap` (12px) between fields and `SectionGap` (24px) around
    sections and buttons (the site dialog and the login page, measured). `EveryForm_LeavesTheSpacingToTheStacks`
    refuses any margin class or inline margin on their fields.
- **Dialogs.**
  - A `Width` of `"auto"` makes a dialog fill the screen; without a width it is 600px. Fixed widths are constants of
    the component that opens the dialog; `DialogConstants` keeps the one two components share.
  - `ShowDialogAsync` completes when the dialog closes. In bUnit, start it from a statement lambda, or the
    test awaits a dialog that never closes.
- **Overlay.** Without `FullScreen`, `FluentOverlay` centres its content on its parent, which inside a dialog
  is a 0x0 box in a corner of the screen. Its content sits in a native `<dialog>` that gives text the
  browser's own colour, so `LoadingOverlay` puts it on a `FluentCard`, which sets the theme's background and
  foreground, and its texts keep `Color.Default`.
  - **Its dimming comes from a scoped stylesheet.** FluentUI 5.1.0's `fluent-overlay` drops any background it is
    given: its `background` setter writes an empty attribute, which its attribute callback then removes, so
    `Opacity` and `BackgroundColor` never apply, and it always dims at its default, 40 % of
    `--colorBackgroundOverlay`, a token translucent already. At that strength a dialog and the page around it were
    1.18:1 apart on the dark theme, and the form stayed sharp under the message. `LoadingOverlay.razor.css` sets the
    host's `--overlayBackground` to the token whole, `!important` over the web component's inline default, as
    FluentUI's dialogs and `ReconnectModal` dim. Measured on the Virtual DSM: the backdrop's alpha is 0.5 on the dark
    theme and 0.4 on the light one, and a dialog's pixels under it went from 33 to 20 (dark) and from 214 to 153
    (light). The rule is scoped because `MainLayout` links `app.css`, while the router's overlay shows before the
    layout on the first navigation; the bundle `App.razor` links carries it, and it reaches the overlay and the card
    through `::deep` from a `display: contents` element the component renders. A `shortcut:`, with its removal
    condition in `open-technical-items.md`.
  - **A live region needs the open dialog.** Full screen, the web component opens its dialog with `showModal()`,
    two animation frames after `Visible` (its 5.1.0 source): until then the content is not displayed, and from
    then on everything outside the dialog is inert. A region outside it would fall silent, and one inside would
    appear together with its text, which screen readers often skip. The message therefore enters its region once
    `VisibleChanged` reports the dialog open, or a tick into the wait at the latest: the web component raises it
    from the native `toggle` event, which browsers fire at a dialog from Chrome and Edge 132, Firefox 133 and
    Safari 26 only. In a tab hidden during the wait the tick fills the region before the dialog opens, so the
    message shows but is not announced when the user comes back (reasoned). The re-render on `VisibleChanged` also pins the overlay's `Visible` to `IsWorking`: an open
    event arriving after the wait would otherwise show it again, with nothing to dismiss it (bUnit).
  - **Nothing but the end of the work closes it.** A wait stands for an operation that a click or Escape does not
    cancel, so `LoadingOverlay` sets `CloseMode` to `Manual`: the web component then ignores clicks and marks its
    dialog `closedby="none"` (its 5.1.0 source), which stops Escape in Chrome and Edge 134, Firefox 141 and
    Safari 27.3 onwards. A browser without `closedby` (Chrome and Edge before 134, Firefox before 141, Safari
    before 27.3) still closes it on Escape, and it then stays closed for the rest of the
    wait, its `visible` attribute unchanged (bUnit). With FluentUI's default `CloseMode`, `All`, a click
    anywhere closed the overlay, and the elapsed counter's next render brought it back over any dialog opened after
    it, measured on the Virtual DSM with the site dialog's overlay over the framework releases dialog, uncovered
    for 4 s, covered from the counter on.
  - **End a wait before any message or question it leads to.** A message box opened during a wait sits above the
    overlay only if the overlay opened first, and it opens two animation frames after `Visible`, which a hidden
    tab does not run: a box shown from a hidden tab would end up under an overlay nothing dismisses.
    `WebSiteConfigurationDialog`, the framework install and uninstall, and `FileSelectionDialog`
    therefore close their working state before showing the outcome.
- **Toasts.** Moq cannot stand in for `INotificationService` (Castle cannot implement one of its setters): a
  bUnit test renders a `FluentToastProvider` and reads its markup. `ShowErrorToastAsync` says it waits for the
  close result, yet a page's overlay was gone while its error toast still showed, in bUnit and in Chrome.
- **Tabs.** `fluent-tab` reserves the width of its bold label from `--textContent`. It reads that value
  before Blazor inserts the label, so the dialog sets it through `HeaderStyle`
  (`LicensesDialog.TabLabelProperty`).
- **Grid.** `FluentDataGrid` restores its column order by key. A column without `ColumnId` is keyed by its
  localized title, so changing the language reordered the columns.
- **Built-in strings** (confirmation buttons, validation, grid states) ship in English only.
  `FluentUILocalizer` translates them from `FluentUI_*` resource entries. A test requires a French entry for
  every key the rendered screens ask for; strings no test renders, such as the grid's column menu, may still
  show in English.
- **Stale webcil, gone with the WebAssembly client.** A package upgrade could serve the WebAssembly client's old assembly to the browser,
  since the SDK reconverted a DLL to webcil only when newer than the previous output. Interactive Server ships no
  webcil, so the class is gone.
- **CSP.** `style-src 'unsafe-inline'` is still required: `FluentLayout` emits a `<style>` element. The v5
  bundle has no `eval`, and `default-fuib.css` loads from `_content/` at runtime. `'wasm-unsafe-eval'` left with
  WebAssembly (`Application_HostPage_CarriesACspWithoutTheWebAssemblyGrant`).
- **Browser baseline.** The `FluentSelect` dropdown and tooltips use CSS anchor positioning, which needs
  Chrome 125, Firefox 147 or Safari 26. The loading overlay's message waits for the dialog's `toggle` event,
  fired from Chrome and Edge 132, Firefox 133 and Safari 26; below that it shows a second into the wait. Escape
  leaves the overlay open from Chrome and Edge 134, Firefox 141 and Safari 27.3 (`closedby`).

---

## Security Considerations

### Authentication & Session Management

Three checks, one source of truth: the session entry the browser's cookie maps to, and DSM's confirmation of its SID
through the shared validation cache (_Session Validation_). The one protected HTTP endpoint, `GET logs/archive`, which no page guard sees, runs the gate's
check itself (item 4).

1. **HTTP, before any circuit** — `App.razor`, rendered per request, redirects any page but the public ones to
   `/login` when `IsAuthenticatedAsync()` fails; a session DSM refuses is removed from the store on the way
   (`AppRedirectTests`)
2. **Router guard, on every internal navigation's destination** — `Routes.razor`'s own check, through
   `<Router OnNavigateAsync>`, runs before the page renders, denies on any exception, and sends a refusal to the
   login page with a forced reload. The router then renders nothing: on the server a forced reload only asks the
   browser and cancels nothing, so the router would still render the refused page, and a client ignoring the reload
   would receive it. A verdict counts only for the location it was given for, and a cancelled navigation's is
   dropped, because the router renders the new location before that one's guard has run; and when two navigations
   queue behind a cancelled one, the router never cancels the earlier, whose verdict then arrives while the later's
   location is current (`Routes_RendersNoPage_*` in `ComponentRenderingTests`). It closes the gap the gate leaves:
   the gate judges the current page, so a navigation from `/login` to the home page is still seen as `/login`
3. **Circuit gate, on every inbound activity** — `CircuitActivityGate.CreateInboundActivityHandler` (first render,
   browser event, JS-to-.NET call, navigation): on a page `PageAccess` does not list as public, the activity runs only
   if `ValidateSessionAsync()` confirms the session within `DsmLoginTimeoutSeconds`. Any failure is a refusal: the
   gate sends `location.replace` towards the login page without awaiting it (the browser's answer would be one more
   activity, refused in turn), then throws, which tears the circuit down. Fail closed. The
   refusal is logged at most once per client address and minute (2900012); Blazor's own log of the thrown
   exception is not (see `open-technical-items.md`). One exception: a circuit whose
   own user signed out (`SessionContext.SignedOut`) runs nothing either but neither logs nor throws, and sends
   `location.replace` once, in case the sign-out's reload was lost with the connection; a client that ignores both
   keeps an inert circuit until its connection closes, as an open login page does. Blazor also rejects events for
   handlers it has not rendered, so a protected service is reachable only through a component rendered on a
   protected page, past this gate
4. **Log archive endpoint, outside the circuit** — `LogEndpoints.DownloadArchiveAsync` (`GET logs/archive`)
   calls the gate's own check, `CircuitActivityGate.IsSessionValidAsync` (one fail-closed method for both, with its
   own tests in `CircuitActivityGateTests`): any failure a redirect to `/login`, logged as 7700001 at most once per
   client address and minute, after 7700002 when the check failed instead of answering (`LogEndpointsTests`).
   `PageAccess` does not list it

Public pages: `/login` only (`PageAccess`). The not-found page is not public, and its button to the home page
navigates through the checks.

- **Server-side session storage** — `SessionStore`, a Singleton over `IMemoryCache`, maps an opaque 32-byte
  identifier to the session entry (SID, user name, DSM language, date and time formats), with a sliding expiry of
  `SessionTimeoutMinutes` (30); the browser holds only the identifier, in `__Host-ADWH.Session` (HttpOnly, Secure,
  SameSite=Strict, Path=/, no expiry), set at the rotation (_Authentication Flow_) under a fresh identifier at every
  sign-in. A package restart empties the store and signs everyone out, as the ASP.NET session did
- **Captured once per scope** — `SessionContext` copies the cookies, the client address and `Accept-Language`: at the
  start of every request (a middleware), and when a circuit opens (`CircuitActivityGate.OnCircuitOpenedAsync`, which
  .NET 10 runs before the first render reaches the inbound activity pipeline, while the connection's `HttpContext` is
  valid). Values only: nothing in a circuit keeps or touches the `HttpContext` afterwards, which Kestrel recycles for
  later requests (the spike's `DsmSession` kept it). A reconnection does not re-read the cookies: the store is the
  truth, and a new sign-in reloads the page anyway
- **Passed explicitly to the singleton** — `WebSiteHostingService` (Singleton) holds no session and creates no scope:
  adding, editing and removing a site, its only DSM calls, take the caller's own `IReverseProxyManagerService`, which
  the calling component injects from its circuit's scope, so DSM's rule changes with that circuit's session and no
  other (`CallerSessionTests`: two circuits, two sessions). A scope nobody captured holds no session, never another's:
  DSM answers it 119 (no SID). The service used to create its own scopes, which the `HttpContext` accessor
  silently gave the caller's session. Starting a site calls DSM with the session of the administrator who asked, through
  the `ISiteAccountService` handed over the same way; the package's start, an automatic restart and a stop never do. A site's start and
  stop run in their caller's flow, their result localized in that caller's culture; what watches the site's
  exit outlives the call, so `SiteLifecycleManager` subscribes to it with the flow suppressed: it keeps neither the
  session nor the culture of the administrator who started the site
- **Sign-out ends the session for every tab** — the entry is removed; every tab holding its identifier is refused at
  its next activity, while an operation already started completes. The signing-out circuit itself is marked signed
  out (`SessionContext.SignedOut`): what it still receives before the reload (that reload's interop answer, a render
  acknowledgement) runs nothing, without the refusal's exception and warning (step 3 above). Before, a debugger
  stopped on that exception at every sign-out, and each sign-out logged one or two `CircuitActivityRefused` warnings.
  The reload is asked with an unobserved `location.replace`, not `NavigateTo`: the framework's navigation would wait on
  the answer the circuit drops and, the circuit still kept a minute later, log `NavigationFailed` as an error
- **CSRF Protection** — `UseAntiforgery()` covers the Razor component endpoints. `POST session/rotate`, the only
  state-changing HTTP endpoint, opts out: its one-shot ticket, secret and seconds long, is its CSRF token. Every other
  action runs inside a circuit, whose session comes from the `SameSite=Strict` cookie of the connection that opened it
- **Hosted sites kept apart** — each site runs as its own DSM account, so the kernel and DSM's permissions keep it out of
  the interface's files, memory, configuration and logs, and out of the other sites' (_Site Accounts and Keepers_;
  measured on the Virtual DSM from a site's account, with its shared folder open to every user). What it keeps: the
  network, and what every DSM account can read outside the shared folders
- **Memory closed to the interface's own account** — in production the admin UI marks itself not dumpable at startup
  (`ProcessHardening`, `prctl(PR_SET_DUMPABLE, 0)`, logged as 3000002), DSM's kernel having no Yama: administrators' DSM
  session ids stay out of a core dump and of any process that would run as the package, which hosted sites do not
  (`ProcessHardeningTests` checks it on Linux, skipped elsewhere)
- **No HSTS** — the package sends none. `/adwh` shares DSM's host name, and HSTS covers that name on every
  port (RFC 6797 §8.3), so one visit switched DSM over HTTP and every HTTP-only service of the NAS to HTTPS in that
  browser, for 30 days. DSM's own HSTS setting decides (`Application_NeverSendsHsts_OverHttpOrHttps`). There is
  deliberately no `UseHttpsRedirection()` — nginx terminates TLS and owns the redirect, and nothing in
  this process binds an HTTPS port for the middleware to redirect to
- **Request body limit** — Kestrel's `MaxRequestBodySize` is 4 KB (`Program.MaxRequestBodyBytes`) instead of about
  30 MB. The bodies read are the ticket's form (about 70 bytes) and Blazor's disconnect beacon (394 bytes,
  measured with a real circuit id). The limit never applies to upgraded connections (Kestrel's documentation, not
  measured over a WebSocket), so circuits stay uncapped (`open-technical-items.md`, _No cap on anonymous circuits_)

### Service Security

1. **Authorization Coverage** — every inbound circuit activity on a protected page passes the gate; the login page and its DSM diagnostic are public by design
2. **Input Validation** — Path traversal prevention (`IsPathValid()` rejects `..`), version format validation, environment variable limits
   (a name required, 256 key, 4096 value; `WebSiteConfiguration`'s rules)
3. **Rate Limiting** — enforced in the services, since no middleware sees a circuit's actions, and in the one
   anonymous endpoint that writes:
   - login: 5 attempts a minute and 20 failed sign-ins an hour per client address (`AuthenticationService`):
     the hour is checked first without spending a permit, the minute spends one per attempt, and only an attempt that
     does not sign in, a timeout or a cancellation included, spends one of the hour; each window's refusal says its own
     wait
   - DSM re-check: 5 a minute per client address, in a separate bucket (`DiagnosticRecheck`)
   - ticket redemption: 10 a minute per client address, checked before the form is read, refusals logged once per
     address and minute (`SessionEndpoints`)
   - every refusal anyone can repeat is logged once per address and minute, each in a bucket of its own
     (`LoginRateLimitPolicy.MayLog`): the redemption's, the hub's origin check (3000004), the log archive
     (7700001), the sign-in's and the re-check's throttles (1000009, 3100006) and the circuit gate (2900012)
   - all draw from one partitioned limiter, `LoginRateLimitPolicy.CreateLimiter()`, with a bucket per window and
     address, so one replenishment timer; each of the four throttles is a keyed view of it (`For`), and a refusal log
     takes its window's bucket from it directly (`MayLog(limiter, window, address)`). The address is the one
     `SessionContext` captured, after the forwarded headers
4. **Error Handling** — Generic messages to the browser; full details server-side via `[LoggerMessage]`.
   Deliberate exception: a login refused for lack of administrator rights returns a distinct localized
   message, since the user must be told the application is admin-only rather than retry valid credentials.
5. **No Client-Side Secrets** — every DSM call runs on the server; the browser holds the opaque session identifier
   and DSM's device token, nothing else

### File System Security

- A site's account reaches its own folder, and no other shared folder (see _Site Folder Permissions_)
- Path traversal rejection via `IsPathValid()` — rejects empty paths and any `..`; there is no allow-list of
  directories. A path reaches the service through the circuit, never URL-decoded, and DSM gets it form-encoded once,
  so a percent sequence such as `%2e` is part of a name and is listed (the URL-decoding checks, written for the Web
  API, went with it)
- `websites.json` and the `logs/` folder are owner-only (_Data Persistence_)

---

## Globalization & Localization

### Architecture Overview

Culture is **DSM-controlled** and **fixed per circuit**, resolved once, when the circuit opens. No runtime switching:
signing in and signing out both reload the page, hence a new circuit in the new language.

### Culture Flow

1. **Server discovers cultures** — `GlobalizationSettings` scans satellite assembly directories at construction
2. **Server reads DSM's system language** — `ApplyDsmSystemCulture()` reads `language` from synoinfo.conf, converts
   it via `DsmLanguageToCultureConverter`, and keeps it in `IGlobalizationSettings.SystemCulture`
3. **Each scope captures the browser** — `SessionContext` copies the session cookie and `Accept-Language` from the
   request, or from the connection when a circuit opens
4. **`CircuitCulture` resolves once per scope** — the session entry's DSM language (if supported) → DSM's system
   culture (if supported) → the language subtag of the browser's first `Accept-Language` tag matched to a supported
   culture (`fr-CH` gives `fr-FR`) → that language's neutral culture → `en-US`. With a session, the result is a clone
   carrying DSM's date and time formats
5. **Applied to every activity** — `CircuitActivityGate`'s inbound activity handler sets `CurrentCulture` and
   `CurrentUICulture` to the circuit's culture before every activity; renders and timers started from it inherit them
   through the execution context (`LoadingOverlay` and `AspNetReleasesDialog` render from timers)
6. **Never process-wide** — nothing sets `DefaultThreadCurrentCulture`, which every administrator would share, so the
   process keeps the operating system's culture (`CircuitActivityGateTests` holds the default unchanged)
7. **Plain HTTP requests** — `RequestLocalization` still sets the culture of the requests themselves (host page,
   error pages) from `Accept-Language`. Circuits do not use it: its providers return culture names, which would drop
   DSM's formats

**html lang:** rendered by `App.razor` from the same `CircuitCulture`, resolved in the request's scope; the same
culture drives `dir` through its `TextInfo.IsRightToLeft`.

### Date/Time Format Flow

1. At sign-in, the server fetches `SYNO.Core.UserSettings.get` (best-effort, post-auth) — extracts `Personal.dateFormat`, `Personal.timeFormat`
2. The session entry keeps them, so they follow the session into every circuit
3. `PhpFormatToDotNetConverter` converts PHP tokens to .NET format strings
4. `CircuitCulture` clones the `CultureInfo` and overrides both date and both time patterns, never on the shared instance
5. UI uses `Format="d"` / `Format="g"` — automatically respects user patterns

**Defensive:** a DSM language with no supported culture falls back to the system culture and logs
`LogUserCultureUnsupported` (7600006); only cultures `GlobalizationSettings` found, or a neutral culture .NET lists,
are ever used.

### Culture Resolution Priority

**Before sign-in (login page, after sign-out):** DSM system culture (if supported) → browser culture matched to a
supported culture → the browser language's neutral culture → `en-US`
**After sign-in:** the DSM account's language (if supported) → the same chain, with DSM's date and time formats

### Adding a New Culture

1. Add `SharedResource.<culture>.resx` to `Globalization/Resources/`
2. Build — SDK auto-generates satellite assembly
3. `GlobalizationSettings` discovers it at startup
4. **Zero code changes needed**

### Key Design Decisions

- **One culture per circuit, fixed at its start** — both changes of language go through a reload, so no switch
  happens while a circuit runs
- **Set per activity, never per process** — the inbound activity handler, not `DefaultThreadCurrentCulture`, carries
  each administrator's culture
- **`DsmLanguageToCultureConverter` returns `null` for `"def"`** — Means "use browser default", not English
- **`GlobalizationSettings` as singleton in Ui/Infrastructure/** — Discovers the cultures once, from the files
  beside the assembly
- **`IRequestCultureFeature` doesn't match neutral languages** (`fr` → `fr-FR`) — `CircuitCulture` parses the header directly
- **No culture code in the browser** — the WebAssembly `CultureManager`, its environment variables and its
  `Accept-Language` handler went with the client

---

## Performance Optimization

### Response Time Targets

- Component actions targeting <200ms typical response time for local DSM operations
- FileStation list operations may exceed target depending on directory size
- Framework installation and runtime download are long-running operations with progress feedback via WorkingState disposable pattern

### Memory Usage Guidelines

- Long-running hosting service (`WebSiteHostingService`) maintains per-site state in `ConcurrentDictionary<Guid, SiteEntry>`
- Each site entry holds a `SiteLifecycleManager` instance with its own lock (a `SemaphoreSlim`)
- Memory footprint scales linearly with number of managed websites; typical deployment manages <10 sites

### Connection Pool Sizing

- Two named `HttpClient` instances for DSM API calls, held by `DsmApiClient` (Singleton): one for every call, one for the
  sign-in from the NAS's network address
- Default connection pool sizing from .NET runtime defaults (`MaxConnectionsPerServer` is unlimited — `int.MaxValue`)
- The first one's primary handler is the `HttpClientHandler` from `DsmCertificatePolicy.CreateHandler()` (no proxy, no
  redirect, the certificate policy); pool sizing stays at the defaults. The other's is a `SocketsHttpHandler`
  (`CreateHandlerFromNetwork()`), the only one that can choose the address it calls from; it keeps no connection, as that
  address can change

### Caching Strategy

- **ApiInformations Cache:** Lazy-init with double-checked locking on a private `SemaphoreSlim` in `DsmApiClient`; fetched again before
  every login, so a listener that took DSM's port never receives a password
- **Session Validation Cache:** 1-minute absolute TTL, held in `IMemoryCache` keyed by SID. It must be
  shared, not instance state: `IDsmSession` is Scoped, so fields reset with every scope (each request once
  paid a DSM round trip while the log claimed the result was cached); every circuit and request of one session
  shares the entry.
- **Session Store:** the sessions in the same `IMemoryCache`, sliding 30 minutes; sign-in tickets beside them, with an
  absolute expiry, so nothing has to purge them, and a one-shot timer each that revokes an unredeemed ticket's SID
- **Instance Cache:** In-memory `ConcurrentDictionary` for website instances
- **Configuration Cache:** JSON file read on startup, in-memory during runtime

---

## Request Tracing

### Trace Identifiers

No trace identifier reaches the log output today. `Program.cs` enriches with `FromLogContext` only, and every
output template renders only timestamp, level, `EventId`, message and exception. No request ID is set or echoed
either: component actions travel over the circuit's WebSocket, not as HTTP requests, so one would not reach them.

**Pipeline Flow (when Activities are active):**

1. Incoming HTTP request creates `Activity` via ASP.NET Core hosting
2. No Activity enricher is configured. Serilog 4 still stamps `TraceId`/`SpanId` on
   each event from `Activity.Current` by itself (its documented behaviour, not measured here)
3. Outgoing DSM API calls inherit Activity scope via `HttpClient` diagnostics handler
4. No output template renders those identifiers; adding `{TraceId}` to the templates would surface them without a
   new package

**For Support Correlation:** Currently relies on timestamp + EventId correlation.

---

## Deployment & Packaging

### Build Pipeline

The SPK build pipeline (`src/scripts/build-spk.sh`) assembles the Synology package through four phases:

1. **Pre-flight Checks:** Verifies availability of `curl`, `tar`, `dotnet`, `jq`, `awk`, `pigz`
2. **.NET Runtime Download:** Reads `ChannelVersion` from `appsettings.json`, fetches Microsoft
   releases metadata, downloads aspnetcore-runtime for `linux-arm`, `linux-arm64`, `linux-x64`
   with SHA512 verification; the build fails if the release lists no file for any of them
3. **Application Publish:** Framework-dependent publish (`--self-contained false`) to `spk-project/package/admin-ui/`
4. **SPK Assembly:** Compresses via `pigz -2`, creates tar archive containing `INFO` (the tracked file plus the generated `version=` line), `package.tgz`, the wizard's steps,
   lifecycle scripts, configuration, and icons;
   `tar` runs with `COPYFILE_DISABLE=1`, so a Mac build adds no AppleDouble `._` entry (it added one per file carrying
   extended attributes, the NuGet DLLs among them)

### Runtime Selection Strategy

The SPK is a fat package containing runtimes for all three architectures. At install time, `postinst` (through
`install_dotnet_runtime` in `common-functions.sh`) detects the NAS architecture, extracts only the matching runtime
into `var/runtimes/` and records its version in `var/runtimes/bundled-version`. It then replaces the package's
`target/runtimes/` folder, which holds the three source archives in `downloads/`, with a link to `var/runtimes/`: the
start script, which runs `runtimes/dotnet` by its path, and the application (`../runtimes` from its own folder) go
through it, and so does `bin/dotnet`. DSM's `usr-local-linker` links only a real file of `target`: declared as
`runtimes/dotnet`, reached through the link, or as a link inside `target`, it logs success and creates nothing (DSM
7.2.2, measured). So `conf/resource` declares `bin/dotnet`, a script that runs `../runtimes/dotnet` from its own real
place, and `/usr/local/bin/dotnet` keeps `dotnet` on PATH over SSH. The start script runs `runtimes/dotnet` by its path,
never depending on that link; so does each hosted site (`SiteLifecycleManager`).
The archives the package used to keep, 144 MB (137.5 MiB) measured on 10.0.16, go with that folder.
The application downloads into `var/runtimes/downloads/` and deletes each archive once it is extracted.

### Nginx Reverse Proxy Integration

`adwh-alias.conf` provides reverse proxy from `/adwh` to `127.0.0.1:64000`. The configuration is injected into DSM's
built-in Nginx via the `web-config` resource declaration (`nginx-static-config`, type `dsm`) in `conf/resource`.
The alias is the only access path, enabling sub-path access without port conflicts: the application listens on
`127.0.0.1:64000` only, so a login always crosses the network inside nginx's TLS, never in clear to the port.
DSM keeps its own copy of the file, under `/usr/local/etc/nginx/conf.d-available/`; an upgrade refreshes it,
unlike the `port-config` copy (measured on DSM 7.2.2, moving `proxy_pass` from `7120` to `64000`).

**Only the package's own cookies reach the port**: `__Host-ADWH.Session`, `ADWH.Device` and
`.AspNetCore.Antiforgery.*`. DSM sets its session `id`, its device `did` and `_SSID` with `path=/`, so the browser sends
them to `/adwh` too, and the alias passed them to whatever held `127.0.0.1:64000` (measured on DSM 7.2.2 on
2026-12-20, `dsm-api-notes.md`): a hosted site's code that took the port would have received the DSM session of the
first administrator to open `/adwh` from a browser signed in to DSM (reasoned from that measurement). The file is included in a `server` block, where `map` is not allowed, so `set` and `if` with regex
captures build the `Cookie` header; an empty result sends none. Measured with the filter on DSM's nginx 1.23.1: only
the three reached a listener on the port, look-alike names and DSM's cookies stayed out, two HTTP/2 `cookie` headers
were merged first, and `nginx -t` passed with the final file. Not measured: values (only names were logged), the real
interface behind the filter, several antiforgery cookies. Only the first antiforgery cookie is forwarded; the
interface's own is scoped to `/adwh`, so browsers list it before a `/`-scoped one (RFC 6265 §5.4, reasoned).
`ServiceConfigurationTests` runs the alias's captures on a header carrying DSM's cookies and a look-alike, with the
antiforgery cookie's real name read from the host, and holds every line of the filter and of the `Host` fallback,
whatever the indentation (emptying one `set` passed every test before). `NginxAliasTests` runs the real alias
in a real nginx, where one is installed (CI's Ubuntu runner), in front of a listener on 64000, and checks the cookies
and the `Host` that arrive, the HTTP/1.0 no-`Host` fallback included; it has never run on the maintainer's Mac, which
has no nginx, and passes in CI. `Host` is the browser's (_Forwarded headers are load-bearing_).

**A site's certificate** is DSM's to remember: nothing is stored in `websites.json`. The site dialog lists the
certificates DSM holds, less those it flags broken (unless the site has one), and opens on the one bound to the site's
rule, or on DSM's default for a new site or one saved over HTTP. After a successful save over HTTPS, and only when
another certificate was chosen, it calls `ReverseProxyManagerService.AssignCertificateAsync`. A list left as it was
sends nothing: DSM gives a new rule its default, and a rule an uninstall left, or one changed in DSM meanwhile, keeps
the certificate it has, which the next opening shows. The service compares the choice with DSM's current binding, sends
`SYNO.Core.Certificate.Service` `set` only when they differ, then checks `err_settings`, since DSM answers success for a
setting it refused (`dsm-api-notes.md`). A refused assignment is a warning, not a failed save: the site is saved and
served with the certificate it had.

When DSM does not list its certificates, or not the rule of an HTTPS site at its saved address, the dropdown stays
greyed out, says the site keeps its certificate, and nothing is assigned; the service logs why. A site going to HTTP
loses its binding in DSM, and coming back to HTTPS proposes the default again. The same loss follows a switch to HTTP
undone because `websites.json` could not be written, and a rule created again after a failed removal: the site is back
on DSM's default without a message. Nothing guards against it; both need a failed disk write.

WebSockets go through both kinds of proxy. The alias sends `Connection $connection_upgrade`, DSM's own map in
`nginx.conf` (`upgrade` when the browser asks for one, `close` otherwise), rather than a literal `upgrade` on every
request. A site's rule is created with DSM's WebSocket pair in `customize_headers` (`Upgrade: $http_upgrade`,
`Connection: $connection_upgrade`), and an update adds it to an older rule, keeping the headers set in DSM
(`ReverseProxyManagerService`). An older rule is completed only when its site is saved: DSM's API needs an
administrator's session, which startup has not. A pair removed in DSM by hand comes back at the next save, while a
header of the same name set in DSM with another value is kept. Measured end to end through DSM 7.2.2 with an echo site: `400` from the site without
the pair, `101` and the echo with it (`dsm-api-notes.md`).

The worker links the configuration when the package starts and unlinks it when it stops, but never reloads nginx
(Synology's developer guide, _Web Config_). `INFO` asks DSM to, with `startstop_restart_services="nginx.service"`,
as File Station does. Measured with `synopkg` on the Virtual DSM (7.2.2) on 2026-10-27: DSM reloads nginx rather
than restarting it — same master process, new workers, File Station untouched — and `/adwh/` follows the package
through a fresh install, a stop, a start, an upgrade and an uninstall. Measured again on 2026-12-20: `synopkg start`
creates the link `conf.d/dsm.pkg-static.AskylWebHosting-<n>.conf` to DSM's copy, `synopkg stop` removes it and keeps
the copy, and while the package is stopped `/adwh` answers DSM's 404 and nginx forwards nothing to whatever holds
`64000`. Without the key, a fresh install answered
DSM's 404 until something else reloaded nginx. `instuninst_restart_services`, which the guide names for this kind
of configuration, reloads during the install, before the start creates the link, and a fresh install still
answered 404.

### Service Account and Permissions

- Dedicated system user `AskylWebHosting` created during installation
- Member of no group but its own and DSM's `synopkgs`
- Defined in `conf/privilege` within the SPK structure
- The interface and its file operations execute under this account; each hosted site under its own (_Site Accounts and
  Keepers_)

### Data Persistence

Everything the package keeps lives under `/var/packages/AskylWebHosting/var/` (`SYNOPKG_PKGVAR`), which DSM keeps
across upgrades: the logs (`logs/`: the scripts' `install.log` and `service.log`, the application's console output
`application.log`, its Serilog files `adwh-*.txt`, and each hosted site's output in `sites/`), the PID file,
`websites.json`, the folders shared with the sites' keepers (`sites/`), and the .NET runtimes
(`runtimes/`, linked from `target/runtimes`, _Runtime Selection Strategy_). `target`, which every upgrade replaces,
holds only what the package ships. `start-stop-status` gives the application the folder in `ADWH_VAR_DIR`
(`ApplicationConstants.VarDirectoryVariable`, read through `IConfiguration` in `Program.cs`). A local run has none: it
keeps `websites.json` beside the binaries and its log relative to the working directory. The test host names its
throwaway directory, so its hosts go through the same registrations as the package's.

`websites.json` is written owner-only (600, set on the temporary file's handle before the rename, which also closes a
temporary file a crash left behind) and the `logs/` folder is kept owner-only (700, by `postinst` on every install and
upgrade, which also closes an existing `websites.json`, and by `Program.cs` at startup). `var` itself
stays 755: every site's account goes through it, to its runtime and to its own folder, and `bin/dotnet` runs the runtimes
in it for SSH users (reasoned, not measured); the PID file stays 644.
Measured on the test NAS before the change: every log, `websites.json` and the PID file at 644 under 755 folders, so
`nobody`, `guest` and another package's user could read them all. A save writes the temporary file, flushes it to disk,
then renames it over `websites.json`. A file that is empty, whitespace only, `null` or invalid JSON is refused at load
(event 1900007, left untouched), and every save is refused until it is repaired: loaded as "no sites", as an empty or
`null` file once was (events 1900004 and 1900005, retired), the next save replaced the whole list.

An upgrade copies nothing. `preupgrade` stops the service and checks the port; the new package's `postinst` extracts
its bundled runtime into `var/runtimes/` and removes the previous bundled one, read from `bundled-version`, when the
new one is a later patch of the same channel: from another channel it stays, since its sites still need it. The
runtimes installed from the application stay where they are. Earlier versions, which kept this state in `target`, are
not migrated: an upgrade from one starts with no site and only the bundled runtime. The old sites' reverse-proxy rules
stay in DSM, their host names answering `502` while the interface lists no site, until a site added again at the same
host name, protocol and public port takes its rule back. Sites saved before each had its own account are not migrated
either: they stay listed and do not start, until they are deleted and added again.

An uninstall empties the folder (`postuninst`, on `SYNOPKG_PKG_STATUS` `UNINSTALL` only). DSM keeps it: Synology's
developer guide gives `var` no removal time, and the package's logs outlived an uninstall on DSM 7.2.2 (measured). The
runtimes installed from the application take hundreds of MB; `websites.json` went with `target` before, and the logs
left behind carried earlier installs' errors into a reinstall's archive. An upgrade runs the old package's
`postuninst` with `UPGRADE`, which leaves the folder alone.

The log archive (`GET logs/archive`, `LogDownloadService`) holds `var/logs/` as `logs/`, the sites' output included; a
local run's holds the `logs/` beside the binaries. `UpgradeScriptsTests` runs the real scripts over a fake package and var folder.

### Port Configuration

The package reserves TCP `64000`–`64099`. The application listens on HTTP `127.0.0.1:64000` only (`ADMIN_UI_PORT` in
`common-functions.sh`, used by `ASPNETCORE_URLS` in `start-stop-status`), proxied via Nginx `/adwh`; each site gets
one of `64001`–`64099` from `WebSiteHostingService` (_Background Service Pattern_). `WebSiteConstants` holds the
range, and `ServiceConfigurationTests` holds the scripts, the nginx alias and `adwh.sc` to it.

`adwh.sc` declares the whole range to DSM with `port_forward="no"`: the loopback binding already keeps the network
out, and DSM does not offer to forward it. Measured on DSM 7.2.2, a declared range makes `servicetool
--conf-port-conflict-check` report each of its ports, and DSM's reverse proxy then refuses a rule listening on one
(error 4155) while still accepting a rule forwarding to one: the sites' rules stay possible, a rule of the user's on
the range does not. The site's rules refuse such a public port before DSM does. DSM copies that file to
`/usr/local/etc/services.d/` at install only when it has none, so an upgrade kept the old copy; `postupgrade` asks the
`port-config` worker to reread it (`synopkghelper update`, allowed to the package user, measured on DSM 7.2.2).

DSM itself checks nothing at install. Measured on DSM 7.2.2 with another process holding the port: Package Center's
manual installation, through its interface, shows no warning, installs the package and starts it, as `synopkg` does,
and the host exits on `AddressInUseException`, written only to `application.log`. `servicetool` sees only the ports
`.sc` files declare (our own `adwh_http` once installed), not a process listening on one, and it answers the package
user. So `preinst` refuses a fresh install, and `preupgrade` an upgrade once our interface has stopped (DSM then starts
the old package again), while a listener holds `64000` (`/proc/net/tcp`) or another package declares it
(`servicetool`, our own `adwh_http` left out: absent before the range, present after an install). `INFO` sets `checkport="no"`: Synology documents that key as `yes`/`no`, checking only
`adminport`, which `INFO` does not set.

A start checks too: `start-stop-status start` refuses while anything listens on `64000`. All three name the account
holding it in their log (`admin_port_free` in `common-functions.sh`): a hosted site cannot stop the interface, but its
code can take the port while the package is stopped, and the scripts cannot stop another account's process. The start then
waits up to 60 s for the interface to listen and fails if its process dies first. DSM then reports the failed start, code `272`, rather
than a package running with nothing behind it (measured on DSM 7.2.2: port taken, assembly unreadable); a process
still alive at the deadline counts as started, a slow NAS's.

### Lifecycle Scripts

| Script | Purpose |
|--------|---------|
| `preinst` | Refuses a fresh install while another service holds port 64000 |
| `postinst` | On an install and an upgrade alike: makes `var/logs` owner-only (700) and an existing `websites.json` too (600), extracts the bundled .NET runtime for the architecture reported by `uname -m` into `var/runtimes/`, removes the previous bundled one when superseded by a patch of its channel, links `target/runtimes` to it, verifies it |
| `preupgrade` | Service stop; refuses the upgrade while another service holds port 64000 |
| `postupgrade` | Port registration refresh; does not start the service itself |
| `preuninst` | Service stop, PID file cleanup; on an uninstall only, sends the sites' keepers away, which would wait for the package's return (`dismiss_site_keepers`) |
| `postuninst` | On an uninstall only (`SYNOPKG_PKG_STATUS`), empties `var`: runtimes, sites and logs |
| `start-stop-status` | Service lifecycle management with PID tracking; gives the application `var` in `ADWH_VAR_DIR`. The PID file counts only while `ps -ww` shows its number running the interface's dll (unlimited width: DSM's `ps` cuts its output to `COLUMNS` even into a pipe), so a number reused by another process after a power cut is never taken for it; `status` only answers and deletes nothing; stopping a stopped interface succeeds, and so does starting a running one. Start refuses while anything holds port 64000, and fails when the interface dies before listening. Stop waits up to 130 s for the host, which stops every site at once within its own timeout and itself gives up after 125 s (`MaxProcessTimeoutSeconds` + `HostShutdownMarginSeconds`, `ConfigureHostOptions`); start appends to `application.log`, rotated to `.1` past 1 MB |
| `common-functions.sh` | Shared utilities: logging, runtime install/verify, its version record and the superseded runtime's removal, port registration refresh, the admin UI's port and its checks |

Every script runs under `set -euo pipefail`: a failing command stops it unless it says otherwise. Logging is
best effort (`preinst` runs before anything created `var/logs`), DSM's optional variables are read with a default,
and no pipeline stops reading early, since a writer's SIGPIPE fails it under `pipefail`.

### Version Management

`<Version>` in `Directory.Build.props` is the only place a version is edited: it sets the .NET assembly and
informational versions. The tracked `spk-project/INFO` carries no `version=` line; `build-spk.sh` reads `<Version>` from
MSBuild (`dotnet msbuild -getProperty:Version`) and writes it into the INFO it packages, so Package Center always shows
the build's number. Every pull request that changes the shipped package bumps it by hand (AGENTS.md §12).

The number alone names every build made between two bumps, so the application reports the full informational
version instead: the SDK appends the commit it was built from (`0.7.0+<sha>`, Source Link default).
`Tools/Diagnostics/ApplicationVersion` reads it once. `Program.cs` logs it in full at startup (`LogApplicationStarting`,
EventId 3000001), so every log archive names the build that wrote it. The `MainLayout` header shows the number,
followed by the 7-character commit in superscript, linked to the commit on GitHub, with the full hash as its
tooltip. A build made outside a git checkout carries no commit: the superscript disappears and nothing fails.
`ApplicationVersionTests` fails unless the application carries exactly the commit the test project's build found,
which that build records as the assembly metadata `SourceRevisionId` (target `RecordSourceRevisionId`): a source
archive without `.git` finds none, and the test then expects the number alone, so the suite passes there too.
A build from a tree with uncommitted
changes still reports the last commit, and the link stays a 404 until that commit is pushed.

---

## Build and Release Pipeline

### Current State

`.github/workflows/build.yml` runs on every pull request, on pushes to `main`, on `v*` tag pushes, and weekly on
`main` (Mondays 06:17 UTC: an unchanged `main` can break under the latest 10.0 SDK or runner image, and
an advisory published between two pushes reaches `vulnerable` within a week). The checks are parallel jobs:

| Job | Runs on | Steps |
|-----|---------|-------|
| `format` | Every trigger | `dotnet format --verify-no-changes` |
| `build-test` | Every trigger | Build, then tests |
| `lint` | Every trigger | `markdownlint` (`markdownlint-cli` pinned, on the version run locally) over tracked `.md` files; the infrastructure scan on pull requests only |
| `vulnerable` | Pushes (`main` and tags) and the weekly schedule | `dotnet list package --vulnerable`, fails on any hit |
| `release` | `v*` tags, once the four jobs above pass | `build-spk.sh`; fails unless the tag is `v` + the version in the SPK's `INFO`; then a GitHub release carrying the `.spk` and its `.sha256` |

Every restore in CI runs in locked mode (`RestoreLockedMode` in `src/Directory.Build.props`, set when `CI=true`, which
GitHub sets), implicit ones included: `dotnet format`, `dotnet build`, the `vulnerable` job's restore and the publish
inside `build-spk.sh`. `packages.lock.json` in each project pins every package, transitive ones included, and a
restore that would resolve anything else fails with NU1004. `update-nuget.sh` regenerates the lock files
(`dotnet restore --force-evaluate`); a package change committed without them fails every CI job. Measured locally
with `CI=true` set on the command; the first CI run proves it on the runner.

A local build remains possible: `build-spk.sh` writes the `.spk` to `dist/`, installed through Package Center.

### Artifact Strategy

- Release artifacts: the `.spk` and its SHA-256 file (`<spk>.sha256`, checked with `sha256sum -c` in the folder a
  download lands in), attached to the GitHub release
- Downloaded runtimes cached in the Actions cache, keyed by runner OS and a hash of `appsettings.json`, which
  carries `ChannelVersion`
- No workflow artifacts are uploaded; the release is the only published output

---

## Configuration Management

### appsettings.json Structure

| Location | Purpose |
|----------|---------|
| `Ui/appsettings.json` | Runtime download version, allowed hosts (Serilog is configured in `Program.cs`) |

The WebAssembly client's own `wwwroot/appsettings.json`, a browser-console Serilog sink, went with it: the
components' logs now reach the package's log files.

### Download.ChannelVersion Dual-Purpose Constraint

`Download.ChannelVersion` in the server `appsettings.json` serves two roles:

1. **Build-time:** `build-spk.sh` reads this value to determine which .NET runtime version to download and package
2. **Runtime:** The application uses it for version detection, and for release fetching via
   `Microsoft.Deployment.DotNet.Releases` when no channel is chosen; a channel the index lacks, chosen or configured,
   gets the newest

This coupling means the packaged SPK's bundled runtime version is determined by the same
configuration value the running application consults for available releases. Changing this value
requires a full rebuild to maintain consistency between bundled runtime and application expectations.

### Direct Configuration Access Pattern

No application setting is bound to an options class; the options pattern appears only for framework types such as
`ForwardedHeadersOptions`. Settings are read directly from the injected `IConfiguration`: `RuntimeService` and
`DownloaderService` read `Download:ChannelVersion`, and `DsmSettingsService` reads `DsmSettings:ConfigPath`.

**`DsmSettingsService`:** On the NAS, DSM is `127.0.0.1` on the `ssl.port` of `/usr/syno/etc/www/DSM.json`
(`DsmSettings:WebConfigPath`), or 5001 when that file cannot give one. The language comes from `/etc/synoinfo.conf`
(`DsmSettings:ConfigPath`), and falls back to the default (`def`, the browser's language) when the file is missing
or unreadable.

**Local debugging:** a developer machine has no DSM.json (its language comes from the gitignored `.local/synoinfo.conf`,
named in `appsettings.Development.json`), so it names DSM's URL in the `ADWH_DSM_URL` environment
variable (`DsmSettingsService.DsmUrlEnvironmentVariable`), read through `IConfiguration`, for example
`https://nas.example:5001`. The application then connects to that URL's host and port under the same certificate
policy — full validation for a name, the root-listener rule only for a loopback literal — so DSM needs a trusted
certificate for that name. A DSM still on its self-signed default is trusted instead by its SHA-256 fingerprint in
`ADWH_DSM_CERT_SHA256` (`DsmCertificatePolicy.DsmCertificateSha256EnvironmentVariable`, 64 hex digits): that one
certificate, whatever its name, issuer or dates. A value that is not an absolute `https` URL stops the start. VS Code's
two debug configurations read both variables from the gitignored `.local/debug.env`, one `KEY=value` line each
without `export`, and F5 does not start without that file (ENOENT). The test host hides a
developer's `ADWH_DSM_URL` (an in-memory `null` overrides the environment) and points both file paths at files it
controls, and `AGENTS.md` §13 requires the maintainer's approval before an assistant launches the application.

### Layered Configuration Merge

Standard .NET configuration layering applies: `appsettings.json` → `appsettings.{Environment}.json`
→ environment variables → command-line arguments. Only the base `appsettings.json` files are used in production.
`build-spk.sh` deletes `*Development.json*` from the publish output.

---

## Appendix

### A. HTTP Endpoints

There is no Web API. Below the `/adwh` path base: the host page for every page route (`App.razor`),
`POST session/rotate` (`SessionEndpoints`), `GET logs/archive` (`LogEndpoints`, signed in only), `/Error` and
`/not-found` (`ErrorEndpoints`), the Blazor hub at `/_blazor` (WebSockets only, from the page's own origin), and the
static assets. Kestrel accepts no request body over 4 KB.

### B. DSM API Reference

**Site accounts:** `SYNO.Core.User` `create`, `delete`; `SYNO.Core.Share.Permission` `list_by_user`, `set_by_user_group`;
`SYNO.Core.EventScheduler` `get`, `run`
**Authentication:** `SYNO.API.Auth` `login` (with an optional `otp_code` for two-factor accounts) and `logout`;
`SYNO.Core.User` `get` doubles as the administrator check
**FileStation:** `SYNO.FileStation.List` `list` and `list_share`; **ACL:** `SYNO.Core.ACL` `get`, `set`, `status`, `stop`
**ReverseProxy:** `SYNO.Core.AppPortal.ReverseProxy` `list`, `create`, `update`, `delete`
**Certificates:** `SYNO.Core.Certificate.CRT` `list`, `SYNO.Core.Certificate.Service` `set`
**User preferences:** `SYNO.Core.UserSettings` `get` (language, date and time format, read at login)
**Handshake:** `SYNO.API.Info` `query`

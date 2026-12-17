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
  the Data project's `Models/`

The solution follows modern .NET 10 best practices, using a Blazor Web App with the Interactive WebAssembly render mode, FluentUI components, and a clean layered architecture pattern.

**Key Architectural Decisions:**

- **Interactive WebAssembly Rendering:** statically server-rendered shell, all interactivity in WebAssembly; authentication and API work stay server-side behind controllers
- **Result Pattern:** Strongly-typed success/failure results instead of exceptions for control flow
- **C# Records (init setters):** DSM API model classes converted from source-generated clone methods to immutable records,
  all but three
- **Centralized Constants:** All magic strings/numbers extracted to dedicated Constants project
- **Background Service:** WebSiteHostingService orchestrates website instances; per-site process lifecycle delegated to SiteLifecycleManager (SIGTERM graceful shutdown, force kill fallback)
- **Cross-platform Process Termination:** `ProcessTerminator` sends SIGTERM on Unix/Linux/macOS (P/Invoke `libc.kill`) and CloseMainWindow on Windows — enables ~1-3 second graceful drain

**Current Status:**

- ✅ Interactive WebAssembly rendering (prerendering disabled for `Routes`; the framework `HeadOutlet` is given the
  stock `InteractiveWebAssembly` mode, which prerenders)
- ✅ DSM API integration (Authentication, FileStation, ReverseProxy)
- ✅ Website lifecycle management with process control
- ✅ JSON-based configuration persistence
- ✅ Infrastructure services refactored to DI-based architecture
- ✅ Smart caching strategy for expensive operations (VersionsDetectorService with lazy initialization)
- ✅ `CancellationToken` on every async service contract except `IVersionsDetectorService.GetInstalledVersionsAsync()`;
  the website lifecycle path accepts one without forwarding it (see `open-technical-items.md`)
- ✅ Side-effecting infrastructure behind injectable services for testability. Besides extension, constant and
  logging classes, a few static classes remain — `ProcessTerminator` (reached only through `IProcessHandle`), the two
  converters, `ErrorEndpoints` and `LoginRateLimitPolicy`
- ✅ Critical security issues resolved (all security phases complete)
- ✅ SIGTERM process termination fix (cross-platform `ProcessTerminator`)
- ✅ Unit test implementation
- ✅ IProcessRunner abstraction for SiteLifecycleManager — co-located interface + implementation
- ✅ LoggerMessage migration — source-generated `[LoggerMessage]` extension methods across all services
- ✅ Runtime detection — `AssemblyRuntimeDetector` parses `*.runtimeconfig.json`
- ✅ Session validation — async authorization filter validates against DSM server with 1-minute TTL cache
- ⏳ Certificate management for reverse proxy
- ⏳ Multi-language end-to-end testing

**Status:** Beta — `src/spk-project/INFO` declares `beta="yes"`, which is the authoritative label.

---

## Solution Overview

### Solution Structure

```text
Askyl.Dsm.WebHosting.slnx
├── Askyl.Dsm.WebHosting.Analyzers          # Custom Roslyn analyzers (ADWH01001-01004, 02001, 03001)
├── Askyl.Dsm.WebHosting.Constants          # Centralized constants & enums
├── Askyl.Dsm.WebHosting.Data               # Core data layer, API definitions, services
├── Askyl.Dsm.WebHosting.Globalization      # Localization resources and keys, localizer, validators
├── Askyl.Dsm.WebHosting.Logging            # Logging extensions (source-generated log methods)
├── Askyl.Dsm.WebHosting.Tools              # Utility tools & DSM API client
├── Askyl.Dsm.WebHosting.Tests              # Unit tests (xUnit, Moq)
├── Askyl.Dsm.WebHosting.Ui                 # Blazor host: shell, controllers, server services
└── Askyl.Dsm.WebHosting.Ui.Client          # Blazor WebAssembly client library
```

### Key Characteristics

- **Multi-project solution** with clear separation of concerns
- **Custom Roslyn analyzers** for enforcing project-specific code standards (String/String pattern, Logger calls, blank lines)
- **Source generators** for reducing boilerplate code (`[LoggerMessage]` methods from Microsoft.Extensions.Logging;
  Serilog is the backend they are written through)
- **Interactive WebAssembly render mode** — there is no `AddInteractiveServerComponents` registration
- **Background services** for long-running operations
- **Centralized versioning** via Directory.Build.props

### Test Project (`Askyl.Dsm.WebHosting.Tests`)

**Purpose:** Unit tests for analyzers, domain models, globalization, tools, and UI services, plus one in-memory
startup test class: `ApplicationStartupTests` (eleven tests) boots the real `Program.cs` through `ApplicationHostFactory`
(`WebApplicationFactory<App>`) and asserts on the served host page and the DSM HTTPS port it hands the client, the
security headers, the 404 page, HSTS behind the proxy, the session gate on the API, a start without synoinfo.conf,
a developer's `ADWH_DSM_URL` ignored, and the anonymous diagnostic over loopback with its own re-check throttle.

**Frameworks:** xUnit, Moq, coverlet (code coverage), bunit (BunitContext), Microsoft.AspNetCore.Mvc.Testing,
AngleSharp. Analyzer testing via Microsoft.CodeAnalysis.Analyzer.Testing ecosystem.

**Test organization by subsystem:**

Tests mirror source structure: Analyzers (blank lines, logger calls, string/static pattern), Data/Domain (model classes),
Data/Results (result types + serialization), Globalization (culture management, localization, validators),
Tools (converters, diagnostics, extensions, infrastructure services, network client, certificate policy and root-listener
probe, runtime detection, threading),
Ui (startup, the DSM client's TLS wiring, component rendering, the UI source audit, the WebAssembly output check),
Ui/Authorization, Ui/Endpoints, Ui/Infrastructure, and Ui/Services (server services — DSM session,
authentication, file system, website hosting, configuration and lifecycle, framework and version management, log
download, reverse proxy, the connection diagnostic and its checks, the DSM.json watcher — plus the client-side license,
tree-content, navigation-guard, connection-diagnostic and HTTPS-endpoint services). `LogEventIdRegistryTests` sits at
the project root.

**Design:** controllers are thin routing wrappers with no business logic — all behavior delegated to services which are tested directly.  
Three UI test classes cover what the build cannot see (see [FluentUI 5 Notes](#fluentui-5-notes)):

- `ComponentRenderingTests` renders the pages, `Routes`, `LoadingOverlay`, `DsmDiagnosticPanel`, the website and licenses
  dialogs and the message boxes with bUnit and
  the real FluentUI services. The other dialogs are not rendered by any test.
- `UiSourceAuditTests` reads the `.razor`, `.css` and `.js` sources and rejects:
  - an attribute that is not a parameter of its component;
  - a CDN-backed component;
  - a message box shown without the plain-text helpers;
  - a FluentUI 4 token or element;
  - a grid column without a `ColumnId`.
- `WebAssemblyOutputTests` compares every webcil assembly with the DLL the client compiled against.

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
introduce preview syntax (collection expression `with` arguments). Removed in 0.8.3.

**SDK:** `global.json` at the repository root pins the .NET 10 SDK band (`10.0.100`, `rollForward: latestFeature`,
no previews): every command, from the root or from `src/`, takes the newest installed 10.0.x, as CI does
(`setup-dotnet` `10.0.x`). Without it, a machine with a newer SDK silently builds with it — measured with 11.0.100
installed: the local build diverged from CI, and a WebAssembly output left by the other SDK failed
`WebAssemblyOutputTests` until `dotnet clean`. Raise it with the move to .NET 11, together with the `setup-dotnet`
version and the analyzer's Roslyn ceiling below.

**Analyzer Packages:**

- **Roslynator.Analyzers** - Enhanced code style enforcement
- **Roslynator.Formatting.Analyzers** - Formatting rules
- **Askyl.Dsm.WebHosting.Analyzers** - Custom analyzers (ADWH01001-01004, 02001, 03001)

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
| IDE0049 (+ ADWH02001) | warning | dotnet format | `string` for types, `String.` (and `Int32.`) for static members |
| IDE0005 | warning | dotnet format | Unused usings |

Every row was made to fire on a known violation on 2026-10-24. Until then the file declared its rules as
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

### 1. Askyl.Dsm.WebHosting.Analyzers

**Purpose:** Custom Roslyn analyzers for enforcing project-specific code standards

**Target:** `net10.0` (DevelopmentDependency, no build output)

**Roslyn ceiling:** `Microsoft.CodeAnalysis.*` stays at or below the compiler of the SDK CI installs (`setup-dotnet`
`10.0.x`; 10.0.402 ships Roslyn 5.9.0). Built against a newer Roslyn, the analyzer is refused with CS9057 — a warning
— and no ADWH rule applies, while the build stays green.

| Analyzer | ID | Severity | Purpose | Code Fix |
|----------|-----|----------|---------|----------|
| `BlankLineAnalyzer` | ADWH01001/01002 | Error | Missing blank line before/after control flow | ✅ |
| `BlankLineAnalyzer` | ADWH01003/01004 | Error | Extra blank line before `else` / `catch` | ✅ |
| `StringStaticMemberAnalyzer` | ADWH02001 | Error | `String.` for static, `string` for types | ✅ |
| `LoggerDirectCallAnalyzer` | ADWH03001 | Error | No direct `ILogger.LogXxx()` calls | ❌ |

**Files:** `AnalyzerConstants.cs`, `BlankLineAnalyzer.cs`, `BlankLineCodeFixProvider.cs`,
`StringStaticMemberAnalyzer.cs`, `StringStaticMemberCodeFixProvider.cs`, `LoggerDirectCallAnalyzer.cs`,
`Askyl.Dsm.WebHosting.Analyzers.cs` (assembly definition), `Resources.resx` + `Resources.Designer.cs`

### 2. Askyl.Dsm.WebHosting.Constants

**Purpose:** Centralized constants, defaults, and enums for the entire solution. Eliminates magic strings and numbers across all projects.

**Organization by domain:**

- **Application/** — app paths, URLs, HTTP client names, session keys (DsmSid, DsmUsername, SessionBinding), security headers,
  validation limits and path-traversal literals (the messages live in Globalization resources), website lifecycle defaults
- **DSM/API/** — DSM API names, methods, version ranges, error codes, PHP→.NET format token mappings, serialization formats (Form/Json enum)
- **DSM/FileStation/** — FileStation listing defaults, sorting, file type enum (File/Directory)
- **DSM/System/** — DSM 3-letter language code data; the synoinfo.conf and DSM.json paths and their override keys; the
  loopback address, the `/proc/net/tcp` constants and DSM's default HTTPS port (5001)
- **Globalization/** — default culture, text direction (LTR/RTL), environment variable names
- **JSON/** — static `JsonSerializerOptions` cache (camelCase, ignore nulls)
- **Logging/** — EventId `Base`/`Last` pairs per service for `[LoggerMessage]` extensions, held to the assembly by `LogEventIdRegistryTests`
- **Network/** — cookie headers, localhost addresses, MIME types, protocol type enum (HTTP/HTTPS)
- **Runtime/** — .NET framework type strings, architecture identifiers (x64/arm/arm64), OS identifiers (linux/osx/windows)
- **UI/** — dialog dimensions, byte calculation constants (KiB/MiB/GiB)
- **WebApi/** — route constants per controller (`/api/v1/authentication/*`, `/api/v1/websites/*`, etc.)

**Rule:** Any hardcoded string or number used in more than one place belongs here. New domain? Add a subdirectory.

### 3. Askyl.Dsm.WebHosting.Data

**Purpose:** Core data layer, API definitions, domain services, and result types

**Complete Service Contracts Inventory:**

| Interface | Key Methods | Implemented By |
|-----------|-------------|----------------|
| **IAuthenticationService** | LoginAsync(), LogoutAsync(), IsAuthenticatedAsync() | Ui + Ui.Client |
| **ICultureManager** | InitializeFromLogin(), ResetToSystem(); properties: CurrentCulture, CurrentUICulture | Ui.Client.Services.CultureManager |
| **IDotnetVersionService** | GetInstalledVersionsAsync(), GetChannelsAsync(), IsChannelInstalledAsync(), IsVersionInstalledAsync(), GetReleasesWithStatusAsync(), RefreshCacheAsync(), IsValidVersionFormat() | Ui + Ui.Client |
| **IFileSystemService** | GetSharedFoldersAsync(), GetDirectoryContentsAsync(), GrantSiteAccessAsync() | Ui + Ui.Client |
| **IFrameworkManagementService** | InstallFrameworkAsync(), UninstallFrameworkAsync() | Ui + Ui.Client |
| **IGlobalizationSettings** | SupportedCultures, SupportedCultureNamesJson, SystemCulture | Ui.Infrastructure.GlobalizationSettings |
| **ILogDownloadService** | CreateLogZipStreamAsync() | Ui.Services |
| **IReverseProxyManagerService** | CreateAsync(), UpdateAsync(), DeleteAsync() | Ui.Services |
| **IWebSiteHostingService** | GetAllWebsitesAsync(), AddWebsiteAsync() | Ui + Ui.Client |
| **IFileManagerService** | Initialize(), GetDirectory(), DeleteDirectory(), GetFullName() | Tools.Infrastructure |
| **IArchiveExtractorService** | Decompress() | Tools.Infrastructure |
| **IDownloaderService** | DownloadVersionToAsync(), GetAspNetCoreReleasesAsync(), GetAspNetCoreChannelsAsync() | Tools.Runtime |
| **IVersionsDetectorService** | GetInstalledVersionsAsync(), RefreshCacheAsync(), IsChannelInstalled(), IsVersionInstalled() | Tools.Runtime (Singleton) |
| **IAssemblyRuntimeDetector** | Detect() | Tools.Runtime (Singleton) |
| **IDsmSession** | ConnectAsync(), ValidateSessionAsync(), ExecuteAsync(), ExecuteSimpleAsync(), DisconnectAsync(), Disconnect(); properties: HasSession, UserLanguage, UserDateFormat, UserTimeFormat | Ui.Services.DsmSession |
| **IDsmSettingsService** | Server, Port, Language, Reload() | Tools.Infrastructure |
| **IDsmConnectionDiagnosticService** | GetReportAsync(), RecheckAsync() | Ui.Services (Singleton) + Ui.Client |

Two client-only interfaces live in `Ui.Client/Interfaces/`, not in Data: **ILicenseService** (`GetLicensesAsync()`)
and **ITreeContentService** (`LoadChildDirectoriesAsync()`), both implemented in `Ui.Client.Services`.

**Structure:**

- **Contracts/** — the application's service interfaces, most of them shared between server and WASM client and
  some server-only (`IDsmSettingsService`, `IGlobalizationSettings`). 17 interfaces defining the boundary between Data
  (contracts) and Ui/Tools (implementations). The table above lists each interface's key methods; the interfaces
  themselves hold the full signatures. A thin seam over the operating system, which exists only so tests can fake it
  (`IProcessRunner`, `IProcessHandle`, `IFileReader`, `IRootListenerProbe`), stays in Tools beside its
  implementation instead.
- **Domain/** — model classes organized by subsystem: Authentication (login credentials), FileSystem (FsEntry),
  Licensing (license info), Runtime (.NET framework/release models), System (DSM endpoint and language),
  Diagnostics (the connection report, its check results, statuses and failures),
  WebSites (website configuration, instances, process state). New domain? Add a subdirectory.
- **DsmApi/** — DSM API integration layer:
  - **Models/** — immutable C# records with `init` setters for the DSM API payload types, organized by API namespace
    (Auth, Core/Acl, Core/User, Core/UserSettings, FileStation, ReverseProxy). Three exceptions are classes:
    `ApiInformation` (mutable `set` properties) and `ApiInformationCollection` (contents swapped by `DsmApiClient`
    via `Replace()`) for the `SYNO.API.Info` handshake, and `ReverseProxyUuids` (derives from `List<Guid>`)
  - **Parameters/** — request parameter classes mirroring Models structure; inherit from `ApiParametersBase` or implement
    `IApiParameters`; includes `Info/` (SYNO.API.Info queries), `Core/AppPortal/ReverseProxy/` (proxy CRUD params);
    serialization format determined by `SerializationFormat` property (Form vs Json strategy pattern)
  - **Responses/** — response wrappers per API endpoint inheriting from `ApiResponseBase<T>` with embedded error model;
    includes `Core/AppPortal/ReverseProxy/` (proxy list response) and, at the root, `ApiInformationResponse`
    (API info response).
- **Results/** — strongly-typed success/failure types replacing exceptions for control flow.  
  Generic variants (`ApiResultData<T>`, `ApiResultItems<T>`) and domain-specific results (InstallationResult, WebSiteInstanceResult, etc.).
  Saving a site succeeds once it is saved, whatever its runtime: `WebSiteInstanceResult.RuntimeWarning` then says what
  that runtime lacks (`FrameworkMissing`: the dialog offers the installation; `DetectionFailed`: it warns), never the
  message, which the dialog used to test as a flag.
- **Exceptions/** — 4 custom exception types for unrecoverable failures: FileStationApiException, LastReleaseUninstallException, MissingChannelConfigurationException, ReverseProxyNotFoundException

### 4. Askyl.Dsm.WebHosting.Globalization

**Purpose:** Localization resources and keys, the localizer, shared validators, C# 14 scoped extensions. Culture
management lives elsewhere: `CultureManager` in `Ui.Client/Services`, `GlobalizationSettings` in `Ui/Infrastructure`.

**Structure:**

- **Extensions/** — C# 14 scoped `extension` methods: `CultureInfo.GetTextDirection()` for RTL support,
  `IServiceCollection.AddGlobalization()` for DI registration
- **Resources/** — `SharedResource.resx` (English default) + culture-specific variants (`fr-FR`, etc.).  
  Adding a new culture = dropping a `.resx` file;  
  SDK auto-generates satellite assemblies; zero code changes needed.
- **Validators/** — FluentValidation shared validators with deferred message resolution  
  (`WithLocalizedMessage()` resolves keys at validation time, not construction).  
  Covers login credentials and website configuration rules.
- **Localizer.cs** — `ILocalizer` abstraction wrapping `ResourceManager`; returns `string` directly,  
  reads `CurrentUICulture` at call time (not cached at construction like `IStringLocalizer<T>`).
- **LocalizationKeys.cs** — strongly-typed resource keys (`LK.WebSiteConfiguration.*`, `LK.LoginCredentials.*`)

**Key design decisions:** shared validators are the single source of truth — the client binds them to its
forms and the server runs the same rules; no DataAnnotations (cannot use runtime-localized messages).

**Validation is explicit, not model-bound.** Services resolve `IValidator<T>` and call `ValidateAsync`
themselves; `FluentValidation.AspNetCore`'s auto-validation is deliberately not used. Its author
deprecated it, and it short-circuited to a ProblemDetails 400 that bypassed the Result pattern, so a
rejection never carried a localized message the client could show. Validators are registered as
Singleton: they are stateless, and the Singleton `WebSiteHostingService` injects one, which a Scoped
registration would make a captive dependency. `[ApiController]` still returns 400 for genuine model
_binding_ failures — malformed JSON, wrong types — which is separate from these rules.

**No async rule in a shared validator while the forms use `OnValidSubmit`.** The client binds the validators
through Blazilla 3's `FluentValidator`. On .NET 8–10 `EditForm` validates synchronously before `OnValidSubmit`, and
Blazilla runs that validation in an `async void` handler: an async rule throws
`AsyncValidatorInvokedSynchronouslyException` there, the exception never reaches `EditContext.Validate()`, no
message is stored, and a filled form is declared valid and submitted without the rule (measured with a throwaway
`MustAsync` rule in the login validator, which also made its 9 unit tests fail). Field validation would also clear a
field's message, then restore it once the rule completes. Blazilla 2.4.3 had the same submit path. A form that needs
an async rule moves to `OnSubmit` + `await editContext.ValidateAsync()` (Blazilla's migration guide), or to
`OnValidSubmit` again on .NET 11, where `EditForm` awaits async validation. The server, which calls `ValidateAsync`,
applies every rule either way.

### 5. Askyl.Dsm.WebHosting.Tools

**Purpose:** Utility services, DSM API client, and runtime management tools.

**Structure:**

- **Converters/** — format/language converters: DSM 3-letter language code → .NET culture name, PHP date/time tokens → .NET format strings.
- **Extensions/** — C# 14 scoped `extension` blocks on `HttpClient` (JSON GET/POST/DELETE helpers) and `HttpContent`
  (`ReadFromJsonAsync`), plus a classic `IsValid()` extension on `ApiResponseBase<T>` (success/data validation).
- **Infrastructure/** — core utilities: archive extraction (tar.gz), file management with configurable root path,  
  platform detection, process lifecycle (`IProcessRunner`/`IProcessHandle` co-located with implementations for testability),  
  cross-platform termination (SIGTERM on Unix, CloseMainWindow on Windows), file system abstraction (`IFileReader`/`SystemFileReader`),  
  DSM settings service (DSM endpoint from `DSM.json` or `ADWH_DSM_URL`, language from `/etc/synoinfo.conf`).
- **Network/** — `DsmApiClient`: centralized HTTP client for all DSM API calls;  
  singleton with lazy-initialized `ApiInformations`,  
  compile-time generic constraints, Form vs JSON serialization strategy.
- **Diagnostics/** — `OperationTimer`: disposable scope timer (`struct`) that fires callback on Dispose (success or exception);  
  used only by `DsmApiClient`, to time each DSM request.
- **Runtime/** — .NET runtime management: binary downloads with cancellation, release lookups bounded by a 20 s
  deadline (`ReleaseLookupTimeoutSeconds`; Microsoft's library takes no token, so the wait is abandoned, never the
  request), version detection with smart caching (singleton), assembly runtime detection from `*.runtimeconfig.json`
- **Threading/** — `SemaphoreLock`: semaphore-based async locking utility for thread-safe lazy initialization

**Infrastructure Services:**

| Service | Interface | Lifetime | Key Features | Dependencies |
|---------|-----------|----------|--------------|--------------|
| **PlatformInfoService** | _(none)_ | Singleton | Platform detection, config loading | ILogger |
| **FileManagerService** | `IFileManagerService` | Scoped | Directory management, configurable root | ILogger, string rootPath |
| **ArchiveExtractorService** | `IArchiveExtractorService` | Scoped | tar.gz extraction | IFileManagerService |
| **DownloaderService** | `IDownloaderService` | Scoped | .NET runtime downloads with cancellation, bounded release lookups | PlatformInfoService, IFileManagerService, TimeProvider |
| **VersionsDetectorService** | `IVersionsDetectorService` | Singleton | Smart caching for dotnet --info (implements `ISemaphoreOwner` for the cache lock) | ILogger |
| **SystemProcessRunner** | `IProcessRunner` | Singleton | Spawns OS processes, drains their redirected output | ILogger, ILoggerFactory |
| **SystemProcessHandle** | `IProcessHandle` | Not registered | Wraps `Process`; created per process by `SystemProcessRunner` | ILogger<ILogSystemProcessHandle> |
| **DsmSettingsService** | `IDsmSettingsService` | Singleton | DSM endpoint (loopback on the port of DSM.json, or ADWH_DSM_URL) read via IFileReader at startup and on Reload(); language (synoinfo.conf), read once at startup | ILogger, IFileReader, IConfiguration |

**DsmApiClient Key Features:**

- Singleton, implements `ISemaphoreOwner` for thread-safe lazy `ApiInformations` initialization
- `ExecuteAsync<R>` with compile-time `where R : IApiResponse` constraint (no reflection)
- Strategy pattern for Form vs JSON serialization
- Structured logging: request timing, auth failures, API errors via `[LoggerMessage]` extensions. A refused call
  (`ApiError`, 2000002) is logged at Debug with the API's name: each caller reports the outcome at the level it
  deserves, since a wrong password, a non-administrator or an expired session is expected. Logged as an error, every
  typo counted as one in a log review
- `ProbeAsync` sends `SYNO.API.Info` for the connection diagnostic without touching the handshake cache
- `ConfirmDsmAsync` re-runs the handshake whatever the cache holds; a login calls it before sending the password, so
  a listener that took DSM's port since the cached handshake and does not answer as DSM never receives it
- Uses its own named client (`DsmHttpClientName`) whose handler (`DsmCertificatePolicy.CreateHandler`) never uses a proxy,
  never follows redirects and keeps no cookie (one client serves every browser: until 0.8.6 its container sent the last
  login's DSM cookies with everyone's calls, `dsm-api-notes.md`, Transport), and applies `DsmCertificatePolicy`: default validation everywhere except a loopback IP
  literal whose port a root-owned listener holds (`IRootListenerProbe`, reading `/proc/net/tcp`, IPv4 only); a name, even
  `localhost`, never gets the exception. For local debugging only, it also accepts the one certificate whose SHA-256
  fingerprint `ADWH_DSM_CERT_SHA256` names
- Loopback only on the NAS: `DsmSettingsService` targets `127.0.0.1` on the `ssl.port` of DSM's web configuration
  (`/usr/syno/etc/www/DSM.json`, key `DsmSettings:WebConfigPath`), or DSM's default 5001 when the file cannot give
  one, so no hostname or trusted certificate is needed and a wrong port fails closed on the root-listener rule.
  `DsmWebConfigurationWatcher` (a hosted service) reloads the settings whenever that file changes, since Control
  Panel moves DSM's port with an nginx reload that restarts no package. A developer machine sets `ADWH_DSM_URL` instead (see _Direct Configuration Access Pattern_). The connection
  diagnostic uses the same policy

**Process Lifecycle:** `SystemProcessRunner` requires `ILoggerFactory` to create correctly-typed child loggers for `SystemProcessHandle` instances (distinct closed generic types cannot be cast).

**Output draining (do not remove):** `SystemProcessRunner.Start` calls `BeginOutputReadLine`/`BeginErrorReadLine` for
whichever streams `ProcessStartInfo` redirects, forwarding each line to the log with the child's PID. This is not a
logging nicety: a redirected pipe that nobody reads fills the OS buffer (64 KB on Linux) and blocks the child on its
next write, permanently — while `HasExited` stays false, so the dashboard still reports the site healthy. Since every
ASP.NET Core application logs to console by default, this affects the primary use case. `SiteLifecycleManager` enables
both redirects, so the drain must run for every hosted site.

### 6. Askyl.Dsm.WebHosting.Ui

**Purpose:** Blazor host application. Entry point, DI registration, middleware pipeline, API controllers, and server-side business logic services.

**Structure:**

- **Authorization/** — `[AuthorizeSession]` attribute: session-based authorization for API controllers; validates against DSM server with 1-minute TTL cache.
- **Controllers/** — thin routing wrappers (Authentication, DsmDiagnostic, FileManagement, FrameworkManagement, LogDownload,  
  RuntimeManagement, WebsiteHosting). No business logic — all delegated to services.  
  Protected by `[AuthorizeSession]` except AuthenticationController and DsmDiagnosticController.
- **Endpoints/** — minimal API endpoints: `MapErrorEndpoints()` maps `/Error` and `/not-found` with JSON vs HTML content negotiation.
- **Extensions/** — server-side globalization extensions: `ApplyDsmSystemCulture()`, `UseGlobalizationRequestLocalization()`.
- **Infrastructure/** — `GlobalizationSettings`: discovers supported cultures from satellite assemblies at construction (server-only; avoids WASM file system API crashes).
- **Middleware/** — `RequestTrackingMiddleware`: echoes the caller's `X-Request-ID`, or a generated one, on every response.
  It also stores the value in `HttpContext.Items`, where nothing reads it.
- **Services/** — business logic implementations of Data.Contracts interfaces: authentication façade, connection diagnostic, file system operations,  
  framework management, reverse proxy CRUD, website hosting orchestrator (BackgroundService with ConcurrentDictionary),  
  per-site lifecycle manager (Channel-based command queue, SIGTERM graceful shutdown),  
  DSM session management (per-user, 1-min TTL cache).

**Middleware pipeline:** Culture setup → path base `/adwh` → forwarded headers → request localization →
X-Request-ID tracking → error handling/HSTS (dev: WASM debugging) → rate limiting → status code pages →
security headers → session → routing → controllers + error endpoints → antiforgery → static assets →
Blazor WASM render mode.

**Forwarded headers are load-bearing, not cosmetic.** DSM's nginx proxies `/adwh` over loopback, so every
request otherwise reports `127.0.0.1` — which would collapse the per-client login throttle into a single
shared bucket. `XForwardedFor` and `XForwardedProto` are processed, and only from the loopback
`KnownProxies`. `ForwardLimit` stays at its default of 1: nginx uses `$proxy_add_x_forwarded_for`, which
appends the real peer _after_ anything the client sent, so reading only the last entry is what makes a
forged header harmless. Raising `ForwardLimit` would reintroduce spoofing. `XForwardedProto` is just as
load-bearing: nginx terminates TLS, so without it `Request.IsHttps` is false and `UseHsts` writes no header.

### 7. Askyl.Dsm.WebHosting.Ui.Client

**Purpose:** Blazor WebAssembly client library (shared components and HTTP service proxies).

**Structure:**

- **Components/Controls/** — custom UI controls: `AutoDataGrid` (generic data grid with sorting, reload, row click/double-click),  
  `LoadingOverlay` (full-screen overlay for WorkingState disposable pattern; once a wait passes
  `LoadingElapsedThresholdSeconds`, 5 s, it adds a "Still working... N s" line, so a 10 to 25 s wait never
  looks frozen),  
  `DsmDiagnosticPanel` (the login page's connection diagnostic: the checks, their remedies, Re-check),
  `InsecureConnectionPanel` (the card offering HTTPS when the page was opened over plain HTTP),
  `RealTimeNumberField` and `RealTimeTextField` (numeric/text input bound on every keystroke). Both wrap
  `FluentTextInput` without binding it, so they tell the enclosing `EditForm` themselves (`FieldValidation`): a
  field is validated when left, and an error already shown follows the typing. Without that, messages appeared on
  submit and stayed, even under a corrected value (measured). The number field deliberately avoids
  `FluentNumberInput`, which loads IMask from unpkg.com on first render and is refused by the CSP.
- **Components/Dialogs/** — FluentUI dialog wrappers: AspNetReleases (channel selection, version grid, install/uninstall),  
  DotnetVersions (installed frameworks display), FileSelection (dual-pane file browser with lazy loading),  
  Licenses (tabbed viewer with parallel HTTP fetches), WebSiteConfiguration (add/edit website form: the application
  path is read-only behind **Browse…**, as only the file browser knows its real path; HSTS greys out over HTTP, where the
  server never sends it to DSM, and auto start while the site is disabled; switching protocol moves a default public port between 443 and 80; one sentence says every field is required, Fluent's own
  `Required` mark adding a message that doubled the validator's; an `AddressInUse` refusal shows under the host name; editing
  shows the assigned internal port, and both modes the public address. A fixed 640px, `DialogConstants.WidthWebsite`:
  a share of the window stretched a port or a timeout across the screen. Short fields share a row, and spacing comes
  from the stacks alone, 12px inside a section and 24px between sections, see _FluentUI 5 Notes_).
- **Components/Layout/** — `MainLayout`: `FluentLayout` with header and content `FluentLayoutItem`s, and the
  global providers (Toast, Dialog, Tooltip).
- **Components/Pages/** — Home (dashboard with website grid), Login (authentication form), NotFound (404 handler).
- **Components/Patterns/WorkingState/** — 3-class system: `WorkingStateBase` (abstract base),  
  `WorkingState` (disposable wrapper for start/stop transitions),  
  `WorkingStateExtensions` (`CreateWorkingState()` extension method). No interface.
- **Contracts/** — `INavigationGuard`: router navigation guard interface for async auth checks before component render.
- **Interfaces/** — client-side service interfaces: `ILicenseService` (GetLicensesAsync),  
  `ITreeContentService` (LoadChildDirectoriesAsync for FluentTreeView lazy loading).
- **Extensions/** — C# 14 scoped extensions: `List<FsEntry>`/`FsEntry` → TreeViewItem conversion with lazy loading;
  `Exception.IsNoAnswer`, the failures that mean the server never answered (the browser's timeout, an unreachable
  server), shared by the login page and the navigation guard;
  `AddFluentUIComponentsWithDefaults()`, the one FluentUI registration (both `Program.cs` and the rendering tests),
  which restores FluentUI 4's 10px `FluentStack` gap; and the `Show*TextAsync` message boxes. FluentUI 5 renders a
  message box's text as sanitized HTML and throws on an angle bracket, so the helpers encode it and every call goes
  through them (enforced by `UiSourceAuditTests`).
- **Services/** — HTTP client wrappers that call server API endpoints: authentication, connection diagnostic, file system, framework management,  
  runtime versions, website hosting. Stopping, editing and removing a site go through a second named client,
  `UiSiteOperation`, which waits 145 s (`SiteOperationTimeoutSeconds`: a stop may take a site's whole shutdown
  timeout) where the ordinary one gives up after 25 s; nginx waits 150 s on `/adwh`. Both are registered by
  `AddCultureAwareHttpClients()`, which the wiring tests call too. Plus `AcceptLanguageHandler` (DelegatingHandler attaches Accept-Language from ICultureManager),  
  `AuthenticationNavigationGuard` (Router OnNavigateAsync guard),
  `DsmHttpsEndpoint` (whether the page came over plain HTTP on a host that drops Secure cookies, and its HTTPS URL),  
  `CultureManager` (resolves culture at login, clones with date/time formats),
  `FluentUILocalizer` (FluentUI's built-in strings from SharedResource `FluentUI_*` entries, English fallback).
- **Routes.razor** — Router with OnNavigateAsync auth guard. The guard's wait shows a `LoadingOverlay` placed
  outside the layout: the Router's own `Navigating` content replaces `MainLayout`, and with it the toast
  provider, so a toast raised just before a navigation would vanish
- **Program.cs** — WASM entry point, service registration

**JavaScript interop:** two usages — FileSelectionDialog calls `selectChildItem` (`wwwroot/js/tree-navigation.js`) for
tree navigation after a folder double-click, and `CultureManager` sets the `lang` and `dir` attributes on
`document.documentElement` whenever the culture is applied.

### 8. Askyl.Dsm.WebHosting.Logging

**Purpose:** Logging extensions with source-generated `[LoggerMessage]` logger methods.

Enforced by `LoggerDirectCallAnalyzer` (ADWH03001) — no direct `ILogger.LogXxx()` calls allowed.

**Key features:** compile-time message validation, zero-allocation logging for performance-critical paths,  
namespace-level category interfaces (`ILogAuthenticationService`, etc.) for `ILogger<T>` categorization,  
server/client folder separation.

**Structure:**

- **Server/** — one extension file per service domain, organized by subsystem:
  - _Authentication/_ — AuthenticationService
  - _DsmApi/_ — DsmApiClient, DsmSession, DsmConnectionDiagnosticService
  - _FileManagement/_ — FileManagerService, FileSystemService, LogDownloadService
  - _Framework/_ — DotnetVersionService, FrameworkManagementService
  - _Infrastructure/_ — ArchiveExtractor, AssemblyRuntimeDetector, Downloader, DsmSettingsService, GlobalizationSettings, PlatformInfo, VersionsDetector
  - _ProcessLifecycle/_ — ProcessHandle, SiteLifecycleManager, ProcessRunner
  - _ReverseProxy/_ — ReverseProxyManagerService
  - _WebsiteHosting/_ — WebSitesConfigurationService, WebSiteHostingService
- **Client/** — `ClientLoggingExtensions.cs`: WASM-side logging for `CultureManager` (culture resolution and
  application), `LicenseService`, and JS interop failures in FileSelectionDialog

**Naming convention:** under `Server/`, one `{Domain}LoggingExtensions.cs` per service, declaring that service's
`ILog{ClassName}` category interface beside the extensions. The file name is often a shortened domain rather than the
class name: `ProcessLoggingExtensions.cs` holds `ILogSiteLifecycleManager`, and `WebsiteLoggingExtensions.cs` holds
`ILogWebSiteHostingService`. `Client/ClientLoggingExtensions.cs` holds all three client categories.

New service? Add a `[LoggerMessage]` extension method with XML doc comment; consult `Constants/Logging/LogEventIds.cs` for next available EventId in the service's range.

**EventId Management:**

All `[LoggerMessage]` attributes use inline `int` literals. Each service owns a block of 1,000 ids whose `Base` sits on
a multiple of 1,000 (bases are normally 100,000 apart); its ids run from `Base` exclusive to `Last` inclusive, and
`LogEventIdRegistryTests` fails if the assembly and `Constants/Logging/LogEventIds.cs` disagree.  
See `Constants/Logging/LogEventIds.cs` for current ranges and next available IDs per service.  
All services use `[LoggerMessage]` extensions — zero CA2254 warnings.

**Serilog Configuration:**

- Output template: `{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [EventId:{EventId}] {Message:lj}{NewLine}{Exception}`
- Graceful flush: `Log.CloseAndFlush()` via the `ApplicationStopped` lifetime hook, after the sites' stop: on
  `ApplicationStopping`, which fires before any hosted service stops, every site-stop line was lost
- Activity correlation: not rendered. `Enrich` lists `FromLogContext` only (three enrichers no referenced package
  provided were removed), and the output template does not render the `TraceId`/`SpanId` Serilog captures on its own
- Package stop: Kestrel stops before the hosted services, within the same 125 s budget; a request still running then
  (a site stop from the interface, a runtime installation) delays the sites' SIGTERM by its own length

---

## Design Patterns & Principles

### 1. Dependency Injection (DI)

**Patterns Used:**

- **Singleton:** DsmApiClient, DsmCertificatePolicy, IRootListenerProbe, DsmConnectionDiagnosticService, PlatformInfoService,
  VersionsDetectorService, WebSiteHostingService, IAssemblyRuntimeDetector
- **Scoped:** FileManagerService (factory lambda for root path), ArchiveExtractorService, DownloaderService, UI services
- **Background Service:** WebSiteHostingService implements IHostedService; DsmWebConfigurationWatcher is a second one,
  reloading the DSM settings when DSM.json changes

**Architectural Trade-off — Singleton `DsmApiClient`:**

`DsmApiClient` is a pure HTTP client with no per-session state (SID passed per-call via `HttpRequestMessage` cookie). Singleton because:

1. **Shared `ApiInformations`:** API metadata cached via lazy-init with `SemaphoreLock` — fetched lazily, and again before
   every login (`ConfirmDsmAsync`)
2. **`HttpClient` reuse:** Named client with connection pooling
3. **`BackgroundService` anchor:** `WebSiteHostingService` (Singleton) depends on services using `DsmApiClient`

**Mitigation:** `DsmApiClient` keeps no SID at all. `ExecuteAsync` takes the SID as a parameter and `ExecutePostAsync`
attaches it as DSM's `id` cookie to each `HttpRequestMessage`, with, on a login, the browser's device token as DSM's
`did` cookie; the handler keeps no cookie of its own. Session validation cache: 1-minute TTL.

Note: `DsmApiClient` is consumed by the Scoped `IDsmSession`, which manages per-request SID state. Controllers use neither directly: each calls one
`Data/Contracts` service interface, and the server implementations that reach DSM (`AuthenticationService`,
`FileSystemService`, `ReverseProxyManagerService`) inject `IDsmSession`.

**Service Lifetime Hierarchy:**

```text
Singleton
├── DsmApiClient
├── PlatformInfoService
├── VersionsDetectorService (smart caching)
├── AssemblyRuntimeDetector
├── DsmConnectionDiagnosticService
├── DsmCertificatePolicy
├── IRootListenerProbe (ProcNetTcpRootListenerProbe)
└── WebSiteHostingService (BackgroundService)
    └── SiteLifecycleManager (per-instance)

Scoped
├── FileManagerService (factory with root path)
│   ├── ArchiveExtractorService
│   └── DownloaderService
│       ├── DotnetVersionService
│       └── FrameworkManagementService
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
└── Delegates per-site process management to SiteLifecycleManager

SiteLifecycleManager (Per-instance, Thread-safe)
├── Starts/stops processes via IProcessRunner abstraction (unit-testable)
├── Validates framework compatibility on start
├── IProcessHandle? delegates to SystemProcessHandle
├── Configures environment variables (ASPNETCORE_URLS, ASPNETCORE_ENVIRONMENT, custom vars)
├── Graceful shutdown: ProcessTerminator (SIGTERM on Unix, CloseMainWindow on Windows)
├── Async WaitForExitAsync with linked cancellation token + timeout
├── Force kill fallback
└── Thread-safe via Channel-based command queue (eliminates TOCTOU races)
```

### 5. Strategy Pattern (Serialization)

`DsmApiClient.ExecuteAsync<R>` dispatches on `IApiParameters.SerializationFormat`:

- `Form` → `ExecuteFormAsync<R>`
- `Json` → `ExecuteJsonAsync<R>`

### 6. Disposable Scope Pattern (OperationTimer)

`OperationTimer` — value-type (`struct`) disposable timer in `Tools/Diagnostics/OperationTimer.cs`.

```csharp
var statusCode = 0;

using var timer = new OperationTimer(elapsed => logger.ApiRequest(request.Method.Method, url, statusCode, elapsed));

using var response = await _httpClient.SendAsync(request, cancellationToken);

statusCode = (int)response.StatusCode;
// ... callback fires on Dispose (success or exception)
```

**Usage:** `DsmApiClient` only. The callback reads a captured status rather than the response, because the
response is disposed first.

---

## Technical Stack

| Component | Technology | Purpose |
|-----------|------------|---------|
| **Runtime** | .NET 10 | Application framework |
| **UI Framework** | Blazor Web App (Interactive WebAssembly) | Server-rendered shell, WebAssembly interactivity |
| **UI Components** | FluentUI Blazor 5 | Fluent 2 component library (web components v3) |
| **Logging** | Serilog | Structured logging |
| **HTTP Client** | Microsoft.Extensions.Http | HttpClient factory |
| **.NET Releases** | Microsoft.Deployment.DotNet.Releases | Version detection |
| **WASM Server** | Microsoft.AspNetCore.Components.WebAssembly.Server | Blazor WASM hosting |
| **Analyzer Rules** | Roslynator.Analyzers + Formatting.Analyzers | Code style enforcement |

---

## Data Models & API Integration

### Core Domain Models

- **WebSiteConfiguration** — main config model (name, path, port, SSL, environment variables)
- **WebSiteInstance** — runtime instance wrapping configuration + process lifecycle
- **ProcessInfo** — immutable process snapshot (`Id` only). It holds no live `Process` reference, and
  `WebSiteInstance.Process` is `[JsonIgnore]`, so it stays server-side

### DSM API Integration

#### Authentication Flow

```text
1. Client → LoginCredentials { Login, Password, [OtpCode] }
2. DsmSettingsService → endpoint read at startup, on each diagnostic run and whenever DSM.json changes; language read
   once at startup. Endpoint: 127.0.0.1 on
   the HTTPS port of DSM.json (default 5001), or the host and port of ADWH_DSM_URL when set; the language from
   DsmSettings:ConfigPath (default /etc/synoinfo.conf), falling back to the default when the file is missing
3. DsmApiClient.ConfirmDsmAsync() → SYNO.API.Info re-run before every login under SemaphoreLock (other calls use the
   lazy EnsureInitializedAsync())
4. DsmSession.AuthenticateAsync() → auth.login API call, presenting the browser's `ADWH.Device` cookie, once checked to
   be base64 text, as DSM's `did` cookie: DSM's Account Protection trusts a client by it, so a browser that signed in
   before keeps signing in while wrong passwords lock the account for unknown clients (measured, `dsm-api-notes.md`).
   The `did` DSM answers replaces the cookie (HttpOnly, Secure, Strict, 365 days, kept across sign-outs)
5. Response: SID stored per-request via HttpRequestMessage cookie header
6. Session persisted in ASP.NET Core session (DsmSid + DsmUsername)
7. Administrator check (see Session Validation) → non-administrators are refused, and the SID DSM just
   issued them is revoked rather than abandoned
8. Binding issued → a fresh 32-byte token stored in the session (SessionBinding) and sent as the
   `ADWH.Binding` cookie (HttpOnly, Secure, SameSite=Strict); replaced on every login, removed on disconnect
   Both cookies are `Secure`, which browsers refuse to store over plain HTTP, so the login page shows a
   "connection not secure" card with a link to the HTTPS version instead of the form, except on a loopback host, where
   browsers keep Secure cookies (`DsmHttpsEndpoint`, DSM's
   HTTPS port arriving as `ADWH_DSM_HTTPS_PORT`)
```

The binding exists because ASP.NET Core cannot rotate a session key: the session middleware accepts any
cookie that unprotects into a well-formed key, whether or not the server holds data for it, and
`ISession` has no member that issues a new one. A session cookie planted before its owner signs in would
otherwise carry their SID afterwards. The binding is issued only once the administrator check passes, so a
refused login never receives one.

A login that throws before DSM answers re-runs the connection diagnostic; when DSM is unreachable the result
carries `ApiErrorCode.DsmUnreachable` and the login page shows the diagnostic. `AuthenticationService` catches
anything from `ConnectAsync` except the caller's own cancellation, and gives it `DsmLoginTimeoutSeconds` (10 s,
the `SYNO.API.Info` handshake included) so that a DSM that never answers still ends on the diagnostic inside the
browser's `HttpClientTimeoutSeconds` (25 s). DSM takes seconds to refuse a wrong password, which bounds the budget
from below. When the browser gives up anyway, or cannot reach the server at all, the login page says so in a toast
(`Error_ServerNotResponding`) instead of Blazor's "An unhandled error has occurred" bar. The navigation guard
treats such a failure (`IsNoAnswer`) as nobody signed in and sends to the login page: a timeout that escaped it
read to Blazor as a cancelled task, which `ComponentBase` drops, so the Router rendered the page anyway (measured
in Chrome, the home page shown to a visitor who never signed in).

`ConnectAsync` returns an `ApiResult` rather than a bool so the caller can distinguish invalid credentials
(`ApiErrorCode.Unauthorized`) from a valid non-administrator (`ApiErrorCode.Forbidden`) and localize each.

#### Session Validation

`IsAuthenticatedAsync()` validates against DSM server to detect expired/revoked sessions:

1. Check local session keys (DsmSid + DsmUsername) exist
2. Check the request presents the `ADWH.Binding` cookie matching the session's token (constant-time
   comparison). This comes before the cache, which is keyed by SID: a fixated session shares its victim's
   SID, so a cached entry would admit it
3. Check 1-minute TTL validation cache
4. If expired: call `SYNO.Core.User.get` with cached username
5. Anything other than an explicit success → clear session keys, return false
6. Cache result for 1 minute

The DSM call gets the login's budget, `DsmLoginTimeoutSeconds`. A DSM that takes connections and never answers
used to hold every navigation until the browser gave up, then the login page asked again and waited as long, and
landed on the form with a misleading toast. Past the budget, or on any failure before DSM answers, the validation
fails closed like step 5 (event 1000008, `SessionValidationTransportFailed`) and re-runs the connection diagnostic, so
the login page opens on it.

**API Choice:** `SYNO.API.Auth` only has `login`/`logout`. `SYNO.Core.User.get` is the lightest API that validates session state.

#### Session Revocation

`DisconnectAsync` calls `SYNO.API.Auth.logout` for the current SID before clearing local state, so a
captured cookie cannot be replayed against the NAS after signing out. `Disconnect` is the local-only
variant, correct only where the SID is already known to be dead — session validation failing, for
instance. Revocation failures are logged and swallowed: clearing the local session must succeed even
when the NAS is unreachable, or an outage would leave users unable to log out. EventIds 2900005-2900007
distinguish revoked, refused and unreachable, which is how the call is confirmed against a real NAS —
the DSM Core APIs are undocumented, so the log is the evidence.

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
- **Triggers:** the first login-page visit computes the report; the re-check endpoint, a failed login and a session
  validation DSM never answered recompute it. A login page that receives an unhealthy report asks for one re-check
  before showing it, since the failure may be over; a refused re-check (throttled) leaves the kept report.
- **What anonymous visitors see:** a healthy report reaches them as nothing but `IsHealthy` and `CheckedAt`.
  `Login.razor` shows `DsmDiagnosticPanel` (a non-dismissible error bar whose remedies name the port and DSM's own
  _Control Panel > Login Portal > DSM_ setting, in English and French) in place of the form while the report is
  unhealthy. An unhealthy report carries DSM's port and every check, never the address checked, which only the
  log names.

#### FileStation Operations

`SYNO.FileStation.List` (`list_share`, `list`) backs the directory browser, and `SYNO.Core.ACL` (`get`, `set`,
`status`, `stop`) backs the site access grant. No upload, download, delete, mkdir, move or copy operation is implemented.

**HTTP Group Permissions:** a hosted site runs under the package's account, a member of DSM's `http` group, and
shared folders DSM creates are closed to that group. Validation of an added or updated site opens the application
file from this process (`ValidateApplicationReadable`); refused, it answers `ApiErrorCode.ApplicationNotReadable`
before any side effect. The dialog then asks the user, naming the site's folder and its shared folder, and on
consent calls `IFileSystemService.GrantSiteAccessAsync` (`POST api/v1/files/site-access`), then saves again,
once. The grant is the least the site needs: passage only on the shared folder and each folder in between, Read
on the site's folder, each written the way DSM's own editor does (`get`, every explicit entry sent back with the
new one, `set`, `status` until finished, `stop`; `dsm-api-notes.md`). A folder that already holds an explicit
`http` entry is left as it is, except the grant's own passage-only entry on a folder that now holds a site, which
becomes Read. A dll at the root of its share is never offered: its folder is the share, and Read there would open
all of it. Nor is a path whose real path does not end with its share path, a home folder (`/home` is
`/volume1/homes/<user>`) or a USB share: the grant derives each folder's real path from the share path, so it refuses
those, and the dialog shows the refusal instead of a question. Starting a site opens its file the same way, so an
unreadable one is reported as such (event 1600021) rather than as missing, which `File.Exists` answered before. An
ACL answer without an entry `level` or `is_inherited` is refused before any write: `set` would otherwise drop the
folder's own entries or its inheritance. Every folder is read before any is written, and a folder under Linux permissions (`is_acl: false`, as a
copy over SSH leaves it) stops the grant with nothing changed: writing an ACL there converts it with entries DSM
derives from the mode bits, and the files inside stay unreadable. Declined, or still unreadable after it, the dialog shows the refusal and stays open.

---

## UI Architecture

### Rendering Strategy

**Render mode:** `AddRazorComponents().AddInteractiveWebAssemblyComponents()` — WebAssembly only.
`App.razor` renders `Routes` with `new InteractiveWebAssemblyRenderMode(false)`, so nothing under `Routes` is
prerendered and no interactive component can bind to a server-side service implementation. `App.razor` itself
renders statically on the server and does inject server services; the framework `HeadOutlet` is given the stock
`InteractiveWebAssembly` mode, which prerenders.

### Component Hierarchy

```text
App.razor (Root — server-rendered shell; FluentUI 5 follows the system theme by default)
└── Routes (InteractiveWebAssembly)
    └── MainLayout.razor (FluentLayout with Header/Content items)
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

- **Server:** ASP.NET Core Session (DSM SID), `WebSiteHostingService` singleton, `WebSitesConfigurationService`
- **Client:** HTTP client wrappers, local component state, FluentUI Dialog state, WorkingStateBase/WorkingState disposable pattern (no interface — abstract base class + disposable wrapper)

### FluentUI 5 Notes

The UI moved from FluentUI 4.14.5 to 5.0.1 in 0.8.0. Version 5 is a rewrite, and most of what it changed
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
  - A `Width` of `"auto"` makes a dialog fill the screen; without a width it is 600px. Fixed widths live in
    `DialogConstants`.
  - `ShowDialogAsync` completes when the dialog closes. In bUnit, start it from a statement lambda, or the
    test awaits a dialog that never closes.
- **Overlay.** Without `FullScreen`, `FluentOverlay` centres its content on its parent, which inside a dialog
  is a 0x0 box in a corner of the screen. Its content sits in a native `<dialog>` that gives text the
  browser's own colour, so `LoadingOverlay` sets `Color.Default`. **End a wait before any message or question
  it leads to.** Once its elapsed counter shows, a live overlay comes back over dialogs opened after it, and
  nothing under it can be clicked: measured on the Virtual DSM with the site dialog's overlay over the framework
  releases dialog, uncovered for 4 s, covered from the counter on. `WebSiteConfigurationDialog` and the framework
  install and uninstall therefore close their working state before showing the outcome.
- **Toasts.** Moq cannot stand in for `INotificationService` (Castle cannot implement one of its setters): a
  bUnit test renders a `FluentToastProvider` and reads its markup. `ShowErrorToastAsync` says it waits for the
  close result, yet a page's overlay was gone while its error toast still showed, in bUnit and in Chrome.
- **Tabs.** `fluent-tab` reserves the width of its bold label from `--textContent`. It reads that value
  before Blazor inserts the label, so the dialog sets it through `HeaderStyle`
  (`LayoutConstants.TabLabelProperty`).
- **Grid.** `FluentDataGrid` restores its column order by key. A column without `ColumnId` is keyed by its
  localized title, so changing the language reordered the columns.
- **Built-in strings** (confirmation buttons, validation, grid states) ship in English only.
  `FluentUILocalizer` translates them from `FluentUI_*` resource entries. A test requires a French entry for
  every key the rendered screens ask for; strings no test renders, such as the grid's column menu, may still
  show in English.
- **A package upgrade can serve the old assembly to the browser.** The SDK reconverts a DLL to webcil only
  when the DLL is newer than the previous output. Run `dotnet clean` after an upgrade.
  `WebAssemblyOutputTests` catches this for Debug only; `build-spk.sh` publishes Release without cleaning.
- **CSP.** `style-src 'unsafe-inline'` is still required: `FluentLayout` emits a `<style>` element. The v5
  bundle has no `eval`, and `default-fuib.css` loads from `_content/` at runtime.
- **Browser baseline.** The `FluentSelect` dropdown and tooltips use CSS anchor positioning, which needs
  Chrome 125, Firefox 147 or Safari 26.

---

## Security Considerations

### Authentication & Session Management

1. **Router-Level Navigation Guard** — `AuthenticationNavigationGuard` intercepts all navigation via `<Router OnNavigateAsync>`; async auth check before any component renders; no cached state;
   a server that never answers counts as nobody signed in. It is a convenience, not the boundary: every API
   controller but authentication and the diagnostic checks the session on the server
2. **Server-Side Session Storage** — DSM SID in server session (not client); HttpOnly cookies; SameSite=Strict;
   the session is bound to the browser that signed in by a per-login token, since its key cannot be rotated
3. **Server-Side Session Validation** — `IsAuthenticatedAsync()` validates session keys + calls
   `SYNO.Core.User.get`; 1-minute TTL cache keyed by SID, evicted on disconnect so a signed-out session
   stops passing immediately
4. **CSRF Protection** — `UseAntiforgery()` covers the Razor component endpoints only; no API controller validates an
   antiforgery token. The five `[AuthorizeSession]` controllers document their CSRF defence instead: the
   `SameSite=Strict` session cookie plus `[AuthorizeSession]` validation against DSM
5. **Memory closed to hosted sites** — in production the admin UI marks itself not dumpable at startup
   (`ProcessHardening`, `prctl(PR_SET_DUMPABLE, 0)`, logged as 3000002): hosted sites run as the same user and DSM's
   kernel has no Yama, so until 0.8.6 any of them read its memory, administrators' DSM session ids included
   (measured). Its files stay theirs to replace: DSM gives every package file to the package user
6. **HSTS Enforcement** — `UseHsts()` (30-day max-age, non-dev only). It depends on
   `ForwardedHeaders.XForwardedProto` being set: `HstsMiddleware` writes nothing when `Request.IsHttps`
   is false, which behind DSM's nginx is every request until the forwarded scheme is honoured. There is
   deliberately no `UseHttpsRedirection()` — nginx terminates TLS and owns the redirect, and nothing in
   this process binds an HTTPS port for the middleware to redirect to

### API Security

1. **Authorization Coverage** — `[AuthorizeSession]` on all API controllers; `AuthenticationController` intentionally public; `DsmDiagnosticController` is public by design and takes no input
2. **Input Validation** — Path traversal prevention (`IsPathValid()` rejects `..`), version format validation, environment variable limits (256 key, 4096 value)
3. **Rate Limiting** — Login: 5 attempts/minute/IP. Diagnostic re-check: 5/minute/IP, a separate bucket (`diagnostic-throttle`, partitioned like login)
4. **Error Handling** — Generic messages to clients; full details server-side via `[LoggerMessage]`.
   Deliberate exception: a login refused for lack of administrator rights returns a distinct localized
   message, since the user must be told the application is admin-only rather than retry valid credentials.
5. **No Client-Side Secrets** — All DSM API calls through server controllers

### File System Security

- The `http` group's access to a site's folder is granted only with the user's consent, and only the least the site
  needs (see _HTTP Group Permissions_)
- Path traversal rejection via `IsPathValid()` — rejects empty paths, any `..`, and any URL-encoded or
  double-encoded dot or slash (`%2e`, `%2f`, `%252e`, `%252f`); there is no allow-list of directories

---

## Globalization & Localization

### Architecture Overview

Culture is **DSM-controlled** — resolved once at login, locked for the session. No runtime switching.

### Culture Flow

1. **Server discovers cultures** — `GlobalizationSettings` scans satellite assembly directories at construction
2. **Server reads DSM culture** — `ApplyDsmSystemCulture()` extracts `language` from DSM, converts via `DsmLanguageToCultureConverter`
3. **Server injects to WASM** — Supported cultures as JSON + system culture via `Blazor.start()` `dotnet.withEnvironmentVariable()`
4. **WASM parses cultures** — `CultureManager` static initializer deserializes env vars
5. **Early resolution** — `Program.cs` forces DI resolution of `ICultureManager` before `host.RunAsync()`
6. **Login resolves culture** — Priority: login response `Culture` (if supported) → system culture (if supported) →
   browser culture matched to a supported culture → the unmatched browser culture itself (`en-US` only when the
   browser culture cannot be constructed)
7. **WASM propagates to server** — `AcceptLanguageHandler` attaches `Accept-Language` header from the one culture
   manager, a Singleton: IHttpClientFactory builds each handler in a DI scope of its own, where a scoped manager was a
   second one, resetting the process's default culture to the system's and sending it (0.8.5 sent `fr-FR` for an
   English account, measured)
8. **Server reads header** — `RequestLocalization` middleware sets thread culture per request
9. **Logout** — `CultureManager.ResetToSystem()` re-resolves the culture (system → browser), then the app navigates to
   the login page without a forced reload

**html lang:** Set server-side in `App.razor` via `ResolveCulture()` (DSM system culture → the language subtag of the
first `Accept-Language` tag, `fr` for `fr-FR` → `en-US`); the same resolved culture drives `dir` through
`GetTextDirection()`.

### Date/Time Format Flow

1. Server fetches `SYNO.Core.UserSettings.get` (best-effort, post-auth) — extracts `Personal.dateFormat`, `Personal.timeFormat`
2. `PhpFormatToDotNetConverter` converts PHP tokens to .NET format strings
3. `AuthenticationResult` carries `DateFormat`/`TimeFormat` to WASM
4. `CultureManager.InitializeFromLogin()` clones `CultureInfo`, overrides `DateTimeFormat` patterns
5. UI uses `Format="d"` / `Format="g"` — automatically respects user patterns

**Defensive:** `CultureNotFoundException`/`ArgumentException` → system culture fallback; `FormatException` → keep defaults, log warning.

### Culture Resolution Priority

**At construction (login page, post-logout):** DSM system culture (if supported) → browser culture matched to a
supported culture → the unmatched browser culture (`en-US` only if it cannot be constructed)
**After login:** Login response culture (if supported) → the same chain

### Adding a New Culture

1. Add `SharedResource.<culture>.resx` to `Globalization/Resources/`
2. Build — SDK auto-generates satellite assembly
3. Server auto-discovers → injects to WASM
4. **Zero code changes needed**

### Key Design Decisions

- **`BlazorWebAssemblyLoadAllGlobalizationData`** — Required for dynamic culture changes at WASM startup
- **`CultureManager` updates `html lang` and `dir` via `IJSRuntime`** — Enables RTL support
- **`DsmLanguageToCultureConverter` returns `null` for `"def"`** — Means "use browser default", not English
- **`GlobalizationSettings` as singleton in Ui/Infrastructure/** — Server-only; avoids WASM file system API crashes
- **`IRequestCultureFeature` doesn't match neutral languages** (`fr` → `fr-FR`) — `App.razor`'s `ResolveCulture()` parses the header directly
- **Safe static initialization** — Each static field uses a `Safe*` wrapper catching `CultureNotFoundException`, `ArgumentException`, `JsonException`
- **`NotSupportedException` on pattern setters** — Defensive against rare immutable culture variants

---

## Performance Optimization

### Response Time Targets

- API endpoints targeting <200ms typical response time for local DSM operations
- FileStation list operations may exceed target depending on directory size
- Framework installation and runtime download are long-running operations with progress feedback via WorkingState disposable pattern

### Memory Usage Guidelines

- Long-running hosting service (`WebSiteHostingService`) maintains per-site state in `ConcurrentDictionary<Guid, SiteEntry>`
- Each site entry holds a `SiteLifecycleManager` instance with a Channel-based command queue
- Memory footprint scales linearly with number of managed websites; typical deployment manages <10 sites

### Connection Pool Sizing

- Single named `HttpClient` instance for DSM API calls via `DsmApiClient` (Singleton)
- Default connection pool sizing from .NET runtime defaults (`MaxConnectionsPerServer` is unlimited — `int.MaxValue`)
- No custom `SocketsHttpHandler`: the DSM client's primary handler is the `HttpClientHandler` from
  `DsmCertificatePolicy.CreateHandler()` (no proxy, no redirect, the certificate policy); pool sizing stays at the defaults

### Caching Strategy

- **ApiInformations Cache:** Lazy-init with `SemaphoreLock` double-checked locking in `DsmApiClient`; fetched again before
  every login, so a listener that took DSM's port never receives a password
- **Session Validation Cache:** 1-minute absolute TTL, held in `IMemoryCache` keyed by SID. It must be
  shared, not instance state: `IDsmSession` is Scoped, so fields reset every request and each request
  paid a DSM round trip while the log claimed the result was cached.
- **Instance Cache:** In-memory `ConcurrentDictionary` for website instances
- **Configuration Cache:** JSON file read on startup, in-memory during runtime

---

## Request Tracing

### X-Request-ID Propagation

No trace identifier reaches the log output today. `appsettings.json` enriches with `FromLogContext` only, and every
output template renders only timestamp, level, `EventId`, message and exception.

**Current State:** `RequestTrackingMiddleware` echoes the caller's `X-Request-ID` on the response, or generates one
when the request carries none. The value is also stored in `HttpContext.Items`, but nothing reads it and it is never
pushed into the log context, so a response's request ID cannot be matched to a log line.
The Blazor WebAssembly client does not include request ID headers on outgoing API calls.

**Pipeline Flow (when Activities are active):**

1. Incoming HTTP request creates `Activity` via ASP.NET Core hosting
2. No Activity enricher is configured. Serilog 4 still stamps `TraceId`/`SpanId` on
   each event from `Activity.Current` by itself (its documented behaviour, not measured here)
3. Outgoing DSM API calls inherit Activity scope via `HttpClient` diagnostics handler
4. No output template renders those identifiers; adding `{TraceId}` to the templates would surface them without a
   new package

**For Support Correlation:** Currently relies on timestamp + EventId correlation. The `X-Request-ID` already returned
on responses would become useful once it is written to the log context as well.

---

## Deployment & Packaging

### Build Pipeline

The SPK build pipeline (`src/scripts/build-spk.sh`) assembles the Synology package through four phases:

1. **Pre-flight Checks:** Verifies availability of `curl`, `tar`, `dotnet`, `jq`, `awk`, `pigz`
2. **.NET Runtime Download:** Reads `ChannelVersion` from `appsettings.json`, fetches Microsoft
   releases metadata, downloads aspnetcore-runtime for `linux-arm`, `linux-arm64`, `linux-x64`
   with SHA512 verification; the build fails if the release lists no file for any of them
3. **Application Publish:** Framework-dependent publish (`--self-contained false`) to `spk-project/package/admin-ui/`
4. **SPK Assembly:** Compresses via `pigz -2`, creates tar archive containing `INFO`, `package.tgz`, lifecycle scripts, configuration, and icons

### Runtime Selection Strategy

The SPK is a fat package containing runtimes for all three architectures. At install time, `postinst` (through
`install_dotnet_runtime` in `common-functions.sh`) detects the NAS architecture, extracts only the matching runtime
into `runtimes/` and records its version in `runtimes/bundled-version`. Once the package is installed, at the end of a
fresh `postinst` or of `postupgrade`, the three source archives and the release metadata are dropped: 144 MB
(137.5 MiB) the package kept until 0.8.6, measured on 10.0.16. Only those names go: the application downloads into the
same `runtimes/downloads/`.

### Nginx Reverse Proxy Integration

`adwh-alias.conf` provides reverse proxy from `/adwh` to `127.0.0.1:64000`. The configuration is injected into DSM's
built-in Nginx via the `web-config` resource declaration (`nginx-static-config`, type `dsm`) in `conf/resource`.
The alias is the only access path, enabling sub-path access without port conflicts: the application listens on
`127.0.0.1:64000` only, so a login always crosses the network inside nginx's TLS, never in clear to the port.
DSM keeps its own copy of the file, under `/usr/local/etc/nginx/conf.d-available/`; an upgrade refreshes it,
unlike the `port-config` copy (measured on DSM 7.2.2, moving `proxy_pass` from `7120` to `64000`).

WebSockets go through both kinds of proxy (0.8.6). The alias sends `Connection $connection_upgrade`, DSM's own map in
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
through a fresh install, a stop, a start, an upgrade and an uninstall. Without the key, a fresh install answered
DSM's 404 until something else reloaded nginx. `instuninst_restart_services`, which the guide names for this kind
of configuration, reloads during the install, before the start creates the link, and a fresh install still
answered 404.

### Service Account and Permissions

- Dedicated system user `AskylWebHosting` created during installation
- Member of `http` group for web server compatibility
- Defined in `conf/privilege` within the SPK structure
- Process spawning and file operations execute under this account

### Data Persistence

Package-level state resides under `/var/packages/AskylWebHosting/var/`: the lifecycle log (`logs/install.log`), the
service log (`logs/service.log`), the application's console output (`logs/application.log`), the PID file, and
`upgrade-backup/`.

Application data lives in the package target instead: `websites.json` and the Serilog rolling files (`logs/`) beside
the binaries in `target/admin-ui/`, and the .NET runtimes in `target/runtimes/`. The target is replaced on upgrade,
which is why `preupgrade` backs up `websites.json` and `postupgrade` restores it. Nothing backs up the Serilog
rolling files.

The runtimes take the same path: `preupgrade` copies `runtimes/host` and `runtimes/shared` into
`upgrade-backup/runtimes/`, first deleting any copy an interrupted upgrade left there, and records the version the old
package bundled, read from `runtimes/bundled-version`, or from its archive in `runtimes/downloads/` for a package that
kept it (0.8.5 and older). An incomplete copy is deleted and refuses the upgrade,
with a message in Package Center: the old package is still in place, every runtime with it, whereas a partial copy
would come back as a broken runtime. `cp`'s reason goes to `install.log`, where that message sends the user. The copy
takes real space: DSM 7.2.2 ships GNU coreutils 8.30, whose `cp` shares no btrfs blocks by default (measured), so an
upgrade needs room for the runtimes, or it is refused: 103 to 119 MB for the bundled one alone, depending on the
architecture (10.0.14: arm 103, x64 110, arm64 119). `postupgrade` extracts the new bundled runtime, then
moves back every version directory of `host/fxr`, `Microsoft.NETCore.App` and `Microsoft.AspNetCore.App` the new
package does not ship, `Microsoft.NETCore.App` before `Microsoft.AspNetCore.App`, except an ASP.NET Core version whose .NET runtime failed
to come back (roll-forward would pick it and fail every start, the interface's own included) and the old bundled one
when the new package bundles a patch of the same channel: from another channel it stays, since its sites still need
it. Without either the old bundled runtime is kept too, one runtime too many rather than one too few.
`UpgradeScriptsTests` runs the real scripts over a fake package.

### Port Configuration

The package reserves TCP `64000`–`64099`. The application listens on HTTP `127.0.0.1:64000` only (`ADMIN_UI_PORT` in
`common-functions.sh`, used by `ASPNETCORE_URLS` in `start-stop-status`), proxied via Nginx `/adwh`; each site gets
one of `64001`–`64099` from `WebSiteHostingService` (_Background Service Pattern_). `WebSiteConstants` holds the
range, and `ServiceConfigurationTests` holds the scripts, the nginx alias and `adwh.sc` to it.

`adwh.sc` declares the whole range to DSM with `port_forward="no"`: the loopback binding already keeps the network
out, and DSM does not offer to forward it. Measured on DSM 7.2.2, a declared range makes `servicetool
--conf-port-conflict-check` report each of its ports, and DSM's reverse proxy then refuses a rule listening on one
(error 4155) while still accepting a rule forwarding to one: the sites' rules stay possible, a rule of the user's on
the range does not. The validator refuses such a public port before DSM does. DSM copies that file to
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

A start checks too (0.8.6): `start-stop-status start` refuses while a listener holds `64000`, then waits up to 60 s for
the interface to listen and fails if its process dies first. DSM then reports the failed start, code `272`, rather
than a package running with nothing behind it (measured on DSM 7.2.2: port taken, assembly unreadable); a process
still alive at the deadline counts as started, a slow NAS's.

### Lifecycle Scripts

| Script | Purpose |
|--------|---------|
| `preinst` | Clears the debug log on a fresh install, logs the installation environment; refuses a fresh install while another service holds port 64000 |
| `postinst` | .NET runtime installation for the architecture reported by `uname -m`; clears no backup, since a repair after a failed upgrade may run it with `INSTALL` |
| `preupgrade` | Service stop; refuses the upgrade while another service holds port 64000, or when the runtimes cannot be copied; configuration and runtimes backup |
| `postupgrade` | Configuration restore, runtime reinstall, restore of the runtimes installed from the application, port registration refresh, verification; does not start the service itself |
| `preuninst` | Service stop, PID file cleanup |
| `postuninst` | On an uninstall only (`SYNOPKG_PKG_STATUS`), clears `upgrade-backup/`, so a later reinstall's first upgrade restores nothing removed with it |
| `start-stop-status` | Service lifecycle management with PID tracking. Start refuses while port 64000 is held and fails when the interface dies before listening. Stop waits up to 130 s for the host, which stops every site at once within its own timeout and itself gives up after 125 s (`MaxProcessTimeoutSeconds` + `HostShutdownMarginSeconds`, `ConfigureHostOptions`); start appends to `application.log`, rotated to `.1` past 1 MB |
| `common-functions.sh` | Shared utilities: logging, runtime install/verify and its version record, the archives' removal, runtime carry-over, port registration refresh, the admin UI's port and its checks |

Every script runs under `set -euo pipefail` (0.8.6): a failing command stops it unless it says otherwise. Logging is
best effort (`preinst` runs before anything created `var/logs`), DSM's optional variables are read with a default,
and no pipeline stops reading early, since a writer's SIGPIPE fails it under `pipefail`.

### Version Management

Dual sources of truth require manual synchronization:

- **`Directory.Build.props`:** Controls .NET assembly version and informational version
- **`spk-project/INFO`:** Controls SPK package version displayed in Package Center

Use `scripts/update-version.sh` to synchronize both simultaneously; `update-version.sh x.y.z` runs it
unattended. Every pull request that changes the shipped package bumps it (AGENTS.md §12).

The number alone names every build made between two bumps, so the application reports the full informational
version instead: the SDK appends the commit it was built from (`0.7.0+<sha>`, Source Link default).
`Tools/Diagnostics/ApplicationVersion` reads it once. `Program.cs` logs it in full at startup (`ApplicationStarting`,
EventId 3000001), so every log archive names the build that wrote it. The `MainLayout` header shows the number,
followed by the 7-character commit in superscript, linked to the commit on GitHub, with the full hash as its
tooltip. A build made outside a git checkout carries no commit: the superscript disappears and nothing fails.
`ApplicationVersionTests` fails if the commit ever stops being appended. A build from a tree with uncommitted
changes still reports the last commit, and the link stays a 404 until that commit is pushed.

---

## Build and Release Pipeline

### Current State

`.github/workflows/build.yml` runs on every pull request, on pushes to `main`, and on `v*` tag pushes. The checks
are parallel jobs:

| Job | Runs on | Steps |
|-----|---------|-------|
| `format` | Every trigger | `dotnet format --verify-no-changes` |
| `build-test` | Every trigger | Build, then tests |
| `lint` | Every trigger | `markdownlint` over tracked `.md` files |
| `vulnerable` | Pushes (`main` and tags) | `dotnet list package --vulnerable`, fails on any hit |
| `release` | `v*` tags, once the four jobs above pass | `build-spk.sh`, then a GitHub release carrying the `.spk` |

A local build remains possible: `build-spk.sh` writes the `.spk` to `dist/`, installed through Package Center.

### Artifact Strategy

- Release artifacts: `.spk` package attached to the GitHub release
- Downloaded runtimes cached in the Actions cache, keyed by runner OS and a hash of `appsettings.json`, which
  carries `ChannelVersion`
- No workflow artifacts are uploaded; the release is the only published output

---

## Configuration Management

### Dual appsettings.json Structure

| Location | Purpose |
|----------|---------|
| `Ui/appsettings.json` | Server-side: runtime download version, Serilog sinks, allowed hosts |
| `Ui.Client/wwwroot/appsettings.json` | Client-side (WASM): BrowserConsole Serilog sink with Debug minimum level for `Askyl.Dsm` namespace |

### Download.ChannelVersion Dual-Purpose Constraint

`Download.ChannelVersion` in the server `appsettings.json` serves two roles:

1. **Build-time:** `build-spk.sh` reads this value to determine which .NET runtime version to download and package
2. **Runtime:** The application uses it for version detection and release fetching via `Microsoft.Deployment.DotNet.Releases`

This coupling means the packaged SPK's bundled runtime version is determined by the same
configuration value the running application consults for available releases. Changing this value
requires a full rebuild to maintain consistency between bundled runtime and application expectations.

### Direct Configuration Access Pattern

No application setting is bound to an options class; the options pattern appears only for framework types such as
`ForwardedHeadersOptions`. Settings are read directly: `PlatformInfoService` loads `Download:ChannelVersion` from
`appsettings.json` with its own `ConfigurationBuilder`, and `DsmSettingsService` reads `DsmSettings:ConfigPath` from
the injected `IConfiguration`.

**`DsmSettingsService`:** On the NAS, DSM is `127.0.0.1` on the `ssl.port` of `/usr/syno/etc/www/DSM.json`
(`DsmSettings:WebConfigPath`), or 5001 when that file cannot give one. The language comes from `/etc/synoinfo.conf`
(`DsmSettings:ConfigPath`), and falls back to the default (`def`, the browser's language) when the file is missing
or unreadable.

**Local debugging:** a developer machine has no DSM.json (its language comes from the gitignored `.local/synoinfo.conf`,
named in `appsettings.Development.json`), so it names DSM's URL in the `ADWH_DSM_URL` environment
variable (`ApplicationConstants.DsmUrlEnvironmentVariable`), read through `IConfiguration`, for example
`https://nas.example:5001`. The application then connects to that URL's host and port under the same certificate
policy — full validation for a name, the root-listener rule only for a loopback literal — so DSM needs a trusted
certificate for that name. A DSM still on its self-signed default is trusted instead by its SHA-256 fingerprint in
`ADWH_DSM_CERT_SHA256` (`ApplicationConstants.DsmCertificateSha256EnvironmentVariable`, 64 hex digits): that one
certificate, whatever its name, issuer or dates. A value that is not an absolute `https` URL stops the start. VS Code's
two debug configurations read both variables from the gitignored `.local/debug.env`, one `KEY=value` line each
without `export`, and F5 does not start without that file (ENOENT). The test host hides a
developer's `ADWH_DSM_URL` (an in-memory `null` overrides the environment) and points both file paths at files it
controls, and `AGENTS.md` §13 requires the maintainer's approval before an assistant launches the application.

### Layered Configuration Merge

Standard .NET configuration layering applies: `appsettings.json` → `appsettings.{Environment}.json`
→ environment variables → command-line arguments. Only the base `appsettings.json` files are used in production.
`build-spk.sh` deletes `*Development.json` from the publish output, but the client's precompressed
`wwwroot/appsettings.Development.json.br` and `.gz` escape that pattern and are still packaged, unused.

---

## Appendix

### A. API Routes

All routes prefixed `/api/v1/`. Controllers: `Authentication`, `WebsiteHosting`, `FileManagement`,
`FrameworkManagement`, `RuntimeManagement`, `LogDownload`, `DsmDiagnostic` (public; GET report, POST `recheck`). See controller source for exact endpoints and HTTP methods.

### B. DSM API Reference

**Authentication:** `SYNO.API.Auth` `login` (with an optional `otp_code` for two-factor accounts) and `logout`;
`SYNO.Core.User` `get` doubles as the administrator check
**FileStation:** `SYNO.FileStation.List` `list` and `list_share`; **ACL:** `SYNO.Core.ACL` `get`, `set`, `status`, `stop`
**ReverseProxy:** `SYNO.Core.AppPortal.ReverseProxy` `list`, `create`, `update`, `delete`
**User preferences:** `SYNO.Core.UserSettings` `get` (language, date and time format, read at login)
**Handshake:** `SYNO.API.Info` `query`

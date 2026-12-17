# Blazor Server Migration Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or
> superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Serve the admin UI as Interactive Server from the single `Askyl.Dsm.WebHosting.Ui` project, with a
server-side session behind an opaque cookie, no Web API and no MVC, as `docs/ai/blazor-server-migration-design.md`
specifies.

**Architecture:** `Ui.Client` is merged into `Ui`; components call the server services directly inside a SignalR
circuit restricted to WebSockets. A singleton `SessionStore` holds sessions keyed by a random identifier the
`__Host-ADWH.Session` cookie carries; a sign-in inside the circuit yields a one-shot ticket the browser posts to the
minimal endpoint `session/rotate`, which sets a fresh identifier. Three checks guard access (HTTP in `App.razor`,
the router guard, a circuit handler on every inbound activity), and the same handler applies the circuit's culture.

**Tech Stack:** .NET 10, C# 14, ASP.NET Core Razor components (Interactive Server), FluentUI Blazor 5.1, xUnit,
bUnit, Moq, `Microsoft.AspNetCore.Mvc.Testing`.

## Global Constraints

- Branch `feat/blazor-server`, local only: never push, never open a pull request, without the maintainer's go.
- Version 0.8.7, one pull request; every commit formatted, built and tested green.
- Verification Gate, run from `src/` exactly as AGENTS.md §4 writes it, after every code change:
  1. `dotnet format ./Askyl.Dsm.WebHosting.slnx --verbosity quiet`
  2. `dotnet build /nr:false ./Askyl.Dsm.WebHosting.slnx` — zero errors, zero warnings
  3. `dotnet test ./Askyl.Dsm.WebHosting.Tests --no-build > "$SCRATCH/test.log" 2>&1; echo "exit=$?"` — exit 0;
     never pipe the test command (a pipe once hid a red run)
  4. `dotnet format ./Askyl.Dsm.WebHosting.slnx --verify-no-changes` before any commit
- A single test: append `--filter "FullyQualifiedName~<Class>.<Method>"` to the test command.
- Everything persisted in English; no AI attribution in commits (a `commit-msg` hook rejects it).
- No local value (host, IP, port, path, account) in any committed file: `grep -Ecf .git/forbidden-patterns <files>`
  must print 0, and the pattern file must match `.local/vdsm.env` (a positive control) before a zero is trusted.
- `String.` for static members, `string` for types (ADWH02001); primary constructors; no direct `ILogger` calls
  (ADWH03001): every log is a `[LoggerMessage]` method with a `<summary>`, and the range's `XxxLast` in
  `Constants/Logging/LogEventIds.cs` equals the highest id in use (`LogEventIdRegistryTests`).
- No magic strings or numbers: new values go to `Askyl.Dsm.WebHosting.Constants` first.
- Declarations with four parameters or fewer on one line (unless over 200 characters); more than four: multi-line.
- Every new test is proven by reverting what it guards: break the code, watch the test fail for the right reason,
  restore (AGENTS.md §18).
- Markdown: `markdownlint <file-path>` verbatim.

## File Structure

| Path | Responsibility |
|---|---|
| `Ui/Components/**` (moved from `Ui.Client`) | the Razor components, `Routes.razor`, merged `_Imports.razor` |
| `Ui/Sessions/SessionEntry.cs` | what a signed-in session holds on the server |
| `Ui/Sessions/RedeemedTicket.cs` | the session a redeemed ticket opened, with DSM's device token |
| `Ui/Sessions/SessionStore.cs` | sessions and one-shot tickets in `IMemoryCache`; atomic redemption |
| `Ui/Sessions/SessionContext.cs` | one scope's view of the browser: session id, device token, client address, languages |
| `Ui/Endpoints/SessionEndpoints.cs` | `POST session/rotate`: ticket in, fresh session cookie out |
| `Ui/Authorization/PageAccess.cs` | which pages a visitor without a session may open |
| `Ui/Authorization/CircuitActivityGate.cs` | captures the session when a circuit opens; culture and access on every inbound activity |
| `Ui/Services/CircuitCulture.cs` | the culture of a circuit or request, resolved once |
| `Ui/Services/DiagnosticRecheck.cs` | the login page's DSM re-check, rate limited per client address |
| `Ui/Services/LicenseFileService.cs` | license texts read from `wwwroot/licenses` |
| `Ui/Components/Layout/ReconnectModal.razor{,.css,.js}` | the .NET 10 template's reconnect modal, translated |
| `Ui/wwwroot/js/session.js`, `Ui/wwwroot/js/files.js` | posting the ticket; saving a streamed file |
| `Data/Results/SessionTicketResult.cs` | `DsmSession.ConnectAsync`'s result: the ticket or the failure |
| `Constants/UI/JsFunctions.cs` | names of the JavaScript functions the components call |

---

### Task 1: Merge `Ui.Client` into `Ui` and render as Interactive Server

**Files:**

- Move with `git mv`: `Ui.Client/Components/{Controls,Dialogs,Layout,Pages,Patterns}` to `Ui/Components/`;
  `Ui.Client/Routes.razor` to `Ui/Components/Routes.razor`; `Ui.Client/Contracts/INavigationGuard.cs` to
  `Ui/Contracts/`; `Ui.Client/Interfaces/{ILicenseService,ITreeContentService}.cs` to `Ui/Interfaces/`;
  `Ui.Client/Extensions/{DialogServiceExtensions,ExceptionExtensions,FluentUIServiceCollectionExtensions,FsEntryExtensions}.cs`
  to `Ui/Extensions/`; `Ui.Client/Services/{AuthenticationNavigationGuard,DsmHttpsEndpoint,FluentUILocalizer,TreeContentService}.cs`
  to `Ui/Services/`; `Ui.Client/wwwroot/{css,images,js}` to `Ui/wwwroot/`
- Delete: `Ui.Client/Program.cs`, `Ui.Client/_Imports.razor` (merged below), `Ui.Client/Askyl.Dsm.WebHosting.Ui.Client.csproj`,
  `Ui.Client/wwwroot/appsettings*.json`, `Ui.Client/Extensions/CultureAwareHttpClientsExtensions.cs`, and the HTTP
  proxies `Ui.Client/Services/{AcceptLanguageHandler,AuthenticationService,CultureManager,DotnetVersionService,DsmConnectionDiagnosticService,FileSystemService,FrameworkManagementService,LicenseService,WebSiteHostingService}.cs`
  (dead the moment the UI runs on the server: moving them earlier than the design's step 5 avoids name clashes)
- Create: `Ui/Services/LicenseFileService.cs`, `Ui/Services/CircuitCultureManager.cs` (temporary, removed in Task 6),
  `Tests/Ui/BlazorHubTransportTests.cs`, `Tests/Ui/Services/LicenseFileServiceTests.cs`
- Modify: `src/Askyl.Dsm.WebHosting.slnx`, `Ui/Askyl.Dsm.WebHosting.Ui.csproj`, `Tests/Askyl.Dsm.WebHosting.Tests.csproj`,
  `Ui/Program.cs`, `Ui/Components/App.razor`, `Ui/Components/Routes.razor`, `Ui/Components/_Imports.razor`,
  `Constants/Application/ApplicationConstants.cs`, `Constants/Application/SecurityHeaders.cs`
- Tests deleted (they test deleted code): `Tests/Ui/WebAssemblyOutputTests.cs`, `Tests/Ui/Services/WebSiteHostingClientTests.cs`,
  `Tests/Ui/Services/DsmConnectionDiagnosticClientTests.cs`, `Tests/Ui/Services/LicenseServiceTests.cs`,
  `Tests/Globalization/AcceptLanguageHandlerTests.cs`, `Tests/Globalization/CultureManagerTests.cs` (its format and
  fallback cases return in Task 6's `CircuitCultureTests`); in `Tests/Ui/ApplicationStartupTests.cs`, the test
  `Application_HostPage_PassesDsmHttpsPortToTheClient`

**Interfaces:**

- Produces: `ApplicationConstants.BlazorHubPath = "/_blazor"`, `ApplicationConstants.BlazorHubRelativePath = "_blazor"`,
  `ApplicationConstants.LicensesFolder = "licenses"`; `LicenseFileService : ILicenseService`; namespaces
  `Askyl.Dsm.WebHosting.Ui.{Components.*,Contracts,Interfaces,Extensions,Services}` replacing `Ui.Client.*`.

- [ ] **Step 1: Move the files**

```bash
cd src
C=Askyl.Dsm.WebHosting.Ui.Client; U=Askyl.Dsm.WebHosting.Ui
for d in Controls Dialogs Layout Pages Patterns; do git mv $C/Components/$d $U/Components/$d; done
git mv $C/Routes.razor $U/Components/Routes.razor
mkdir -p $U/Contracts $U/Interfaces
git mv $C/Contracts/INavigationGuard.cs $U/Contracts/
git mv $C/Interfaces/ILicenseService.cs $C/Interfaces/ITreeContentService.cs $U/Interfaces/
for f in DialogServiceExtensions ExceptionExtensions FluentUIServiceCollectionExtensions FsEntryExtensions; do git mv $C/Extensions/$f.cs $U/Extensions/; done
for f in AuthenticationNavigationGuard DsmHttpsEndpoint FluentUILocalizer TreeContentService; do git mv $C/Services/$f.cs $U/Services/; done
for d in css images js; do git mv $C/wwwroot/$d $U/wwwroot/$d; done
git rm -q -r $C
git rm -q Askyl.Dsm.WebHosting.Tests/Ui/WebAssemblyOutputTests.cs Askyl.Dsm.WebHosting.Tests/Ui/Services/WebSiteHostingClientTests.cs \
  Askyl.Dsm.WebHosting.Tests/Ui/Services/DsmConnectionDiagnosticClientTests.cs Askyl.Dsm.WebHosting.Tests/Ui/Services/LicenseServiceTests.cs \
  Askyl.Dsm.WebHosting.Tests/Globalization/AcceptLanguageHandlerTests.cs Askyl.Dsm.WebHosting.Tests/Globalization/CultureManagerTests.cs
```

Expected: `git status` shows renames (`R`) for the moved files and deletions for the rest; `ls $C` fails.

- [ ] **Step 2: Rename the namespaces**

```bash
grep -rl "Askyl\.Dsm\.WebHosting\.Ui\.Client" --include='*.cs' --include='*.razor' . | grep -v '/obj/\|/bin/' \
  | xargs sed -i '' -E 's/Askyl\.Dsm\.WebHosting\.Ui\.Client\._Imports/__REMOVED_IMPORTS__/g; s/Askyl\.Dsm\.WebHosting\.Ui\.Client\./Askyl.Dsm.WebHosting.Ui./g; s/Askyl\.Dsm\.WebHosting\.Ui\.Client\b/Askyl.Dsm.WebHosting.Ui/g'
grep -rn "__REMOVED_IMPORTS__\|Ui\.Client" --include='*.cs' --include='*.razor' --include='*.csproj' --include='*.slnx' . | grep -v '/obj/\|/bin/'
```

Expected: the second command lists only `Program.cs` (the `AddAdditionalAssemblies` line, removed in Step 5),
`Askyl.Dsm.WebHosting.Ui.csproj`, `Askyl.Dsm.WebHosting.Tests.csproj` and the `.slnx` (Step 3), and
`UiSourceAuditTests.cs` (Step 7).

- [ ] **Step 3: Project files**

In `src/Askyl.Dsm.WebHosting.slnx`, delete the line
`<Project Path="Askyl.Dsm.WebHosting.Ui.Client/Askyl.Dsm.WebHosting.Ui.Client.csproj" />`.

In `Ui/Askyl.Dsm.WebHosting.Ui.csproj`: delete
`<PackageReference Include="Microsoft.AspNetCore.Components.WebAssembly.Server" Version="10.0.16" />` and
`<ProjectReference Include="../Askyl.Dsm.WebHosting.Ui.Client/Askyl.Dsm.WebHosting.Ui.Client.csproj" />`; add, next to
the FluentUI reference:

```xml
    <PackageReference Include="Blazilla" Version="3.0.1" />
    <PackageReference Include="Microsoft.FluentUI.AspNetCore.Components.Icons" Version="5.1.0" />
```

In `Tests/Askyl.Dsm.WebHosting.Tests.csproj`: delete the `Ui.Client` `ProjectReference`, and add after the first
`</PropertyGroup>`:

```xml
  <!-- Direct, so restore prunes the framework's packages FluentUI pulls at an older patch (the WebAssembly package pinned them) -->
  <ItemGroup>
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
  </ItemGroup>
```

(Measured in the spike: without it, restore fails on NU1903 for `Microsoft.Extensions.Validation` 10.0.15.)

- [ ] **Step 4: Merge the Razor imports**

Replace `Ui/Components/_Imports.razor` with:

```html
@using System.Net.Http
@using Microsoft.AspNetCore.Components.Forms
@using Microsoft.AspNetCore.Components.Routing
@using Microsoft.AspNetCore.Components.Web
@using static Microsoft.AspNetCore.Components.Web.RenderMode
@using Microsoft.AspNetCore.Components.Web.Virtualization
@using Microsoft.JSInterop

@using Blazilla
@using Microsoft.FluentUI.AspNetCore.Components
@using Icons = Microsoft.FluentUI.AspNetCore.Components.Icons
@using IconsRegular16 = Microsoft.FluentUI.AspNetCore.Components.Icons.Regular.Size16
@using IconsRegular20 = Microsoft.FluentUI.AspNetCore.Components.Icons.Regular.Size20
@using IconsRegular24 = Microsoft.FluentUI.AspNetCore.Components.Icons.Regular.Size24

@using Askyl.Dsm.WebHosting.Ui
@using Askyl.Dsm.WebHosting.Ui.Components
@using Askyl.Dsm.WebHosting.Ui.Components.Controls
@using Askyl.Dsm.WebHosting.Ui.Components.Dialogs
@using Askyl.Dsm.WebHosting.Ui.Components.Layout
@using Askyl.Dsm.WebHosting.Ui.Components.Pages
@using Askyl.Dsm.WebHosting.Ui.Components.Patterns.WorkingState
@using Askyl.Dsm.WebHosting.Ui.Contracts
@using Askyl.Dsm.WebHosting.Ui.Extensions
@using Askyl.Dsm.WebHosting.Ui.Interfaces
@using Askyl.Dsm.WebHosting.Ui.Services
```

In `Ui/Components/Routes.razor`, replace `AppAssembly="typeof(Program).Assembly"` with `AppAssembly="typeof(Routes).Assembly"`.

- [ ] **Step 5: Constants, CSP, host**

In `Constants/Application/ApplicationConstants.cs`, after `NotFoundPageStatusParameter`:

```csharp
    /// <summary>
    /// The Blazor hub's path below the path base; the circuit's WebSocket connects here.
    /// </summary>
    public const string BlazorHubPath = "/" + BlazorHubRelativePath;

    /// <summary>
    /// The hub's path as the browser resolves it against the page's base href.
    /// </summary>
    public const string BlazorHubRelativePath = "_blazor";

    /// <summary>
    /// The folder of wwwroot holding the license texts the licenses dialog shows.
    /// </summary>
    public const string LicensesFolder = "licenses";
```

In `Constants/Application/SecurityHeaders.cs`, the policy loses `'wasm-unsafe-eval'` (no WebAssembly runs any more):

```csharp
    public const string ContentSecurityPolicy = "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self' data:;";
```

Run `grep -rn "wasm-unsafe-eval" --include='*.cs' Askyl.Dsm.WebHosting.Tests` and update any assertion it finds to the
new literal.

In `Ui/Program.cs`:

- **1.** Replace `.AddInteractiveWebAssemblyComponents();` with `.AddInteractiveServerComponents();`.
- **2.** After `builder.Services.AddScoped<IAuthenticationService, AuthenticationService>();` add:

```csharp
// The components run here: the UI-level services the WebAssembly client registered, one set per circuit
builder.Services.AddScoped<ICultureManager, CircuitCultureManager>();
builder.Services.AddScoped<INavigationGuard, AuthenticationNavigationGuard>();
builder.Services.AddScoped<ITreeContentService, TreeContentService>();
builder.Services.AddSingleton<ILicenseService, LicenseFileService>();

// Per circuit, so a moved DSM port is followed by the next page
builder.Services.AddScoped(provider => new DsmHttpsEndpoint(provider.GetRequiredService<IDsmSettingsService>().Port));
```

- **3.** Replace the `if (app.Environment.IsDevelopment()) { app.UseWebAssemblyDebugging(); } else { … }` block with:

```csharp
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
```

- **4.** Immediately before `app.UseRouting();` add:

```csharp
// Sets the WebSocket feature for the check below; the hub's own pipeline finds it already set
app.UseWebSockets();

// WebSockets only: long polling would be a second, unmeasured transport carrying the circuit. Only the hub's own path
// is refused: negotiate, disconnect and the initializers live below it and stay reachable
app.Use((context, next) =>
{
    if (context.Request.Path.Equals(ApplicationConstants.BlazorHubPath, StringComparison.OrdinalIgnoreCase) && !context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return Task.CompletedTask;
    }

    return next();
});
```

- **5.** Replace the last two lines of the Razor components mapping with
  `app.MapRazorComponents<App>().AddInteractiveServerRenderMode();` (no `AddAdditionalAssemblies`: one assembly).
- **6.** Fix the `using` directives the build reports (`Askyl.Dsm.WebHosting.Ui.Contracts`, `Ui.Interfaces`).

- [ ] **Step 6: The host page and the two new services**

In `Ui/Components/App.razor`: delete `@inject IDsmSettingsService DsmSettings`; replace
`<HeadOutlet @rendermode="InteractiveWebAssembly" />` with `<HeadOutlet @rendermode="@ServerRenderMode" />` and
`<Routes @rendermode="@wasm" />` with `<Routes @rendermode="@ServerRenderMode" />`; replace the whole
`<script src="@Assets["_framework/blazor.web.js"]" autostart="false"></script>` + `Blazor.start({ webAssembly: … })`
pair with:

```html
    <script src="@Assets["_framework/blazor.web.js"]" autostart="false"></script>
    <script>
        Blazor.start({
            circuit: {
                // WebSockets only, as the server enforces; without negotiation there is no other transport to fall back to
                configureSignalR: builder => builder.withUrl('@ApplicationConstants.BlazorHubRelativePath', { transport: @((int)HttpTransportType.WebSockets), skipNegotiation: true })
            }
        });
    </script>
```

add `@using Microsoft.AspNetCore.Http.Connections` at the top, and in `@code` replace
`IComponentRenderMode wasm = new InteractiveWebAssemblyRenderMode(false);` with:

```csharp
    // No prerendering, as before: no page runs twice
    private static readonly IComponentRenderMode ServerRenderMode = new InteractiveServerRenderMode(prerender: false);
```

Create `Ui/Services/LicenseFileService.cs`:

```csharp
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Domain.Licensing;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Ui.Interfaces;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Reads the license texts from wwwroot/licenses on the server, where the WebAssembly client fetched them over HTTP.
/// </summary>
public sealed class LicenseFileService(IWebHostEnvironment environment, ILogger<ILogLicenseService> logger) : ILicenseService
{
    /// <inheritdoc/>
    public async Task<IReadOnlyList<LicenseInfo>> GetLicensesAsync()
    {
        List<LicenseInfo> licenses = [];

        foreach (var file in environment.WebRootFileProvider.GetDirectoryContents(ApplicationConstants.LicensesFolder).Where(f => !f.IsDirectory).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            // One unreadable file must not hide the others, as before
            try
            {
                using var reader = new StreamReader(file.CreateReadStream());
                licenses.Add(new(Path.GetFileNameWithoutExtension(file.Name), await reader.ReadToEndAsync()));
            }
            catch (IOException exception)
            {
                logger.FailedToLoadLicenseFile(exception, file.Name);
            }
        }

        return licenses;
    }
}
```

Create `Ui/Services/CircuitCultureManager.cs` (temporary: Task 6 replaces it with `CircuitCulture`):

```csharp
using System.Globalization;
using Askyl.Dsm.WebHosting.Data.Contracts;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Placeholder until the per-circuit culture lands: the WebAssembly manager set the process-wide default, which on the
/// server would switch every administrator's language at once.
/// </summary>
public sealed class CircuitCultureManager : ICultureManager
{
    public CultureInfo CurrentUICulture => CultureInfo.CurrentUICulture;

    public CultureInfo CurrentCulture => CultureInfo.CurrentCulture;

    public void InitializeFromLogin(string? culture, string? dateFormat, string? timeFormat)
    {
    }

    public void ResetToSystem()
    {
    }
}
```

- [ ] **Step 7: Adapt the remaining tests**

- `Tests/Ui/UiSourceAuditTests.cs`: `static readonly string[] AuditedProjects = ["Askyl.Dsm.WebHosting.Ui"];`
- `Tests/Ui/ApplicationHostFactory.cs`: replace the `<remarks>` text with
  `Typed on <see cref="App"/>, the host's own component, rather than its top-level <c>Program</c>.` and the comment
  on `TestingEnvironmentName` with `Not Development: that branch skips the exception handler the tests exercise.`
- `Tests/Ui/ApplicationStartupTests.cs`: delete `Application_HostPage_PassesDsmHttpsPortToTheClient` and any helper
  only it used.
- `Tests/Ui/ComponentRenderingTests.cs`: nothing changes; the components still inject the same interfaces.
- Long operations must outlive a dropped circuit (design §5): no component may pass a cancellation token of its own
  to a service. Run `grep -rn "CancellationToken" Askyl.Dsm.WebHosting.Ui/Components --include='*.razor'`; expected:
  nothing (checked on 2026-12-17: the components pass none, so every service call takes `default`). Any hit must go.

- [ ] **Step 8: Write the transport and license tests**

Create `Tests/Ui/BlazorHubTransportTests.cs`:

```csharp
using System.Net;
using System.Net.WebSockets;
using Askyl.Dsm.WebHosting.Constants.Application;

namespace Askyl.Dsm.WebHosting.Tests.Ui;

/// <summary>
/// The circuit runs over WebSockets only: long polling is refused at the hub's path, the paths below it stay reachable.
/// </summary>
public class BlazorHubTransportTests(ApplicationHostFactory factory) : IClassFixture<ApplicationHostFactory>
{
    static readonly string HubPath = ApplicationConstants.ApplicationUrlSubPath + ApplicationConstants.BlazorHubPath;

    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    public async Task Hub_RefusesLongPolling(string method)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), $"{HubPath}?id=probe");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Hub_StillAnswersItsNegotiation()
    {
        using var client = factory.CreateClient();

        using var response = await client.PostAsync($"{HubPath}/negotiate?negotiateVersion=1", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Hub_AcceptsAWebSocket_WithoutNegotiation()
    {
        _ = factory.CreateClient();
        var uri = new UriBuilder(factory.Server.BaseAddress) { Scheme = "ws", Path = HubPath }.Uri;

        using var socket = await factory.Server.CreateWebSocketClient().ConnectAsync(uri, CancellationToken.None);

        Assert.Equal(WebSocketState.Open, socket.State);
    }
}
```

Create `Tests/Ui/Services/LicenseFileServiceTests.cs`:

```csharp
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

public sealed class LicenseFileServiceTests : IDisposable
{
    readonly string _webRoot = Path.Combine(Path.GetTempPath(), $"adwh-licenses-{Guid.NewGuid():N}");

    public void Dispose() => Directory.Delete(_webRoot, recursive: true);

    [Fact]
    public async Task GetLicensesAsync_ReadsEveryFile_InNameOrder_WithoutTheExtension()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_webRoot, ApplicationConstants.LicensesFolder)).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "Serilog.txt"), "serilog terms");
        await File.WriteAllTextAsync(Path.Combine(folder, "Application.txt"), "application terms");

        var environment = Mock.Of<IWebHostEnvironment>(e => e.WebRootFileProvider == new PhysicalFileProvider(_webRoot));
        var service = new LicenseFileService(environment, Mock.Of<ILogger<ILogLicenseService>>());

        var licenses = await service.GetLicensesAsync();

        Assert.Equal(["Application", "Serilog"], licenses.Select(l => l.Name));
        Assert.Equal("application terms", licenses[0].Content);
    }
}
```

- [ ] **Step 9: Run the tests that guard this task, then the Verification Gate**

Run the Verification Gate. Expected: build clean; all tests pass. Prove `Hub_RefusesLongPolling` by deleting the
`app.Use` block: it must fail with `200`/`404` instead of `400`; restore. Prove
`Hub_AcceptsAWebSocket_WithoutNegotiation` by changing `!context.WebSockets.IsWebSocketRequest` to `true`: it must
fail; restore.

- [ ] **Step 10: Commit**

```bash
git add -A src
git commit -m "refactor: merge the client into the host as Interactive Server" -m "The UI now renders inside a SignalR circuit restricted to WebSockets;
the WebAssembly client project, its HTTP proxies and its browser-side
services are gone. Sign-in still writes the old session: the next
commits move it to a server-side store."
```

---

### Task 2: `SessionStore` — sessions and one-shot tickets

**Files:**

- Create: `Ui/Sessions/SessionEntry.cs`, `Ui/Sessions/RedeemedTicket.cs`, `Ui/Sessions/SessionStore.cs`,
  `Tests/Ui/Sessions/SessionStoreTests.cs`
- Modify: `Constants/Application/ApplicationConstants.cs`, `Ui/Program.cs`

**Interfaces:**

- Produces: `record SessionEntry(string Sid, string Username, string? UserLanguage, string? UserDateFormat, string? UserTimeFormat)`;
  `record RedeemedTicket(string SessionId, string? DeviceToken)`; `SessionStore(IMemoryCache cache, TimeProvider timeProvider)`
  with `string IssueTicket(SessionEntry entry, string? deviceToken)`, `RedeemedTicket? Redeem(string? ticket)`,
  `SessionEntry? Find(string? sessionId)`, `void Remove(string? sessionId)`; constants `SessionTokenBytes`,
  `SessionTicketLifetimeSeconds`, `SessionTicketCacheKeyPrefix`, `SessionCacheKeyPrefix`.

- [ ] **Step 1: Constants**

In `ApplicationConstants.cs`, after `SessionValidationCacheKeyPrefix`:

```csharp
    /// <summary>
    /// Random bytes in a session identifier and in a sign-in ticket, written as hexadecimal.
    /// </summary>
    public const int SessionTokenBytes = 32;

    /// <summary>
    /// Seconds a signed-in circuit's ticket stays redeemable: the browser posts it at once.
    /// </summary>
    public const int SessionTicketLifetimeSeconds = 30;

    /// <summary>
    /// Cache key prefix of a pending sign-in ticket.
    /// </summary>
    public const string SessionTicketCacheKeyPrefix = "adwh-session-ticket:";

    /// <summary>
    /// Cache key prefix of a session, keyed by the identifier the session cookie carries.
    /// </summary>
    public const string SessionCacheKeyPrefix = "adwh-session:";
```

- [ ] **Step 2: Write the failing tests**

Create `Tests/Ui/Sessions/SessionStoreTests.cs`:

```csharp
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.Extensions.Caching.Memory;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Sessions;

public sealed class SessionStoreTests : IDisposable
{
    static readonly SessionEntry Entry = new("sid-1", "admin", "enu", null, null);

    readonly MemoryCache _cache = new(new MemoryCacheOptions());
    readonly ManualClock _clock = new();

    public void Dispose() => _cache.Dispose();

    SessionStore CreateStore(IMemoryCache? cache = null) => new(cache ?? _cache, _clock);

    [Fact]
    public void Redeem_OpensTheSession_UnderAFreshIdentifier()
    {
        var store = CreateStore();
        var ticket = store.IssueTicket(Entry, "device-1");

        var redeemed = store.Redeem(ticket);

        Assert.NotNull(redeemed);
        Assert.NotEqual(ticket, redeemed.SessionId);
        Assert.Equal("device-1", redeemed.DeviceToken);
        Assert.Equal(Entry, store.Find(redeemed.SessionId));
    }

    [Fact]
    public void Redeem_RefusesASecondUse()
    {
        var store = CreateStore();
        var ticket = store.IssueTicket(Entry, null);
        Assert.NotNull(store.Redeem(ticket));

        Assert.Null(store.Redeem(ticket));
    }

    [Fact]
    public void Redeem_RefusesAnExpiredTicket()
    {
        var store = CreateStore();
        var ticket = store.IssueTicket(Entry, null);

        _clock.Advance(TimeSpan.FromSeconds(ApplicationConstants.SessionTicketLifetimeSeconds + 1));

        Assert.Null(store.Redeem(ticket));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-hex")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF")]
    public void Redeem_RefusesAMalformedOrUnknownTicket(string? ticket)
        => Assert.Null(CreateStore().Redeem(ticket));

    [Fact]
    public void Redeem_ConcurrentAttempts_OnlyOneWins()
    {
        // Every attempt reads the ticket before any removes it: only an atomic consumption lets just one through
        const int Attempts = 8;
        using var rendezvous = new RendezvousCache(_cache, Attempts);
        var store = CreateStore(rendezvous);
        var ticket = store.IssueTicket(Entry, null);

        var results = new RedeemedTicket?[Attempts];
        Parallel.For(0, Attempts, new ParallelOptions { MaxDegreeOfParallelism = Attempts }, i => results[i] = store.Redeem(ticket));

        Assert.Single(results, r => r is not null);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-hex")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF")]
    public void Find_ReturnsNull_ForAMalformedOrUnknownIdentifier(string? sessionId)
        => Assert.Null(CreateStore().Find(sessionId));

    [Fact]
    public void Remove_EndsTheSession()
    {
        var store = CreateStore();
        var sessionId = store.Redeem(store.IssueTicket(Entry, null))!.SessionId;

        store.Remove(sessionId);

        Assert.Null(store.Find(sessionId));
    }

    sealed class ManualClock : TimeProvider
    {
        DateTimeOffset _now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>
    /// Holds every ticket read until all attempts have read it, so the race the store must win always happens.
    /// </summary>
    sealed class RendezvousCache(IMemoryCache inner, int parties) : IMemoryCache
    {
        readonly Barrier _barrier = new(parties);

        public bool TryGetValue(object key, out object? value)
        {
            var found = inner.TryGetValue(key, out value);

            if (key is string text && text.StartsWith(ApplicationConstants.SessionTicketCacheKeyPrefix, StringComparison.Ordinal))
            {
                _barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            }

            return found;
        }

        public ICacheEntry CreateEntry(object key) => inner.CreateEntry(key);

        public void Remove(object key) => inner.Remove(key);

        public void Dispose() => _barrier.Dispose();
    }
}
```

- [ ] **Step 3: Run them to verify they fail**

Run: `dotnet build /nr:false ./Askyl.Dsm.WebHosting.slnx`
Expected: FAIL — `SessionStore`, `SessionEntry`, `RedeemedTicket` not found.

- [ ] **Step 4: Implement**

`Ui/Sessions/SessionEntry.cs`:

```csharp
namespace Askyl.Dsm.WebHosting.Ui.Sessions;

/// <summary>
/// What a signed-in session holds on the server; the browser holds only the identifier that finds it.
/// </summary>
public sealed record SessionEntry(string Sid, string Username, string? UserLanguage, string? UserDateFormat, string? UserTimeFormat);
```

`Ui/Sessions/RedeemedTicket.cs`:

```csharp
namespace Askyl.Dsm.WebHosting.Ui.Sessions;

/// <summary>
/// The session a redeemed ticket opened, and the device token DSM gave at that sign-in, for the endpoint to set.
/// </summary>
public sealed record RedeemedTicket(string SessionId, string? DeviceToken);
```

`Ui/Sessions/SessionStore.cs`:

```csharp
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Askyl.Dsm.WebHosting.Constants.Application;
using Microsoft.Extensions.Caching.Memory;

namespace Askyl.Dsm.WebHosting.Ui.Sessions;

/// <summary>
/// Sessions keyed by the opaque identifier the session cookie carries, and the one-shot tickets that open them: a
/// circuit cannot set a cookie, so a signed-in circuit hands the browser a ticket to redeem over HTTP.
/// </summary>
public sealed class SessionStore(IMemoryCache cache, TimeProvider timeProvider)
{
    static readonly TimeSpan TicketLifetime = TimeSpan.FromSeconds(ApplicationConstants.SessionTicketLifetimeSeconds);

    static readonly TimeSpan SessionIdleTimeout = TimeSpan.FromMinutes(ApplicationConstants.SessionTimeoutMinutes);

    /// <summary>
    /// Keeps a signed-in session under a fresh ticket, redeemable once within <see cref="TicketLifetime"/>.
    /// </summary>
    public string IssueTicket(SessionEntry entry, string? deviceToken)
    {
        var ticket = NewToken();

        // The cache's own expiry only reclaims the memory; the lifetime itself is checked against the clock
        cache.Set(TicketKey(ticket), new PendingTicket(entry, deviceToken, timeProvider.GetUtcNow() + TicketLifetime), TicketLifetime + TicketLifetime);

        return ticket;
    }

    /// <summary>
    /// Consumes the ticket and opens its session under a fresh identifier; null for an unknown, replayed or expired one.
    /// </summary>
    public RedeemedTicket? Redeem(string? ticket)
    {
        if (!IsWellFormed(ticket) || !cache.TryGetValue(TicketKey(ticket), out PendingTicket? pending) || pending is null || !pending.TryConsume())
        {
            return null;
        }

        cache.Remove(TicketKey(ticket));

        if (timeProvider.GetUtcNow() > pending.ExpiresAt)
        {
            return null;
        }

        var sessionId = NewToken();
        cache.Set(SessionKey(sessionId), pending.Entry, new MemoryCacheEntryOptions { SlidingExpiration = SessionIdleTimeout });

        return new(sessionId, pending.DeviceToken);
    }

    /// <summary>
    /// The session the identifier maps to, sliding its expiry; null when there is none.
    /// </summary>
    public SessionEntry? Find(string? sessionId)
        => IsWellFormed(sessionId) && cache.TryGetValue(SessionKey(sessionId), out SessionEntry? entry) ? entry : null;

    /// <summary>
    /// Ends the session for every tab holding its identifier.
    /// </summary>
    public void Remove(string? sessionId)
    {
        if (IsWellFormed(sessionId))
        {
            cache.Remove(SessionKey(sessionId));
        }
    }

    static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(ApplicationConstants.SessionTokenBytes));

    // Both come from the browser: nothing but the shape NewToken produces reaches the cache
    static bool IsWellFormed([NotNullWhen(true)] string? token)
        => token is { Length: ApplicationConstants.SessionTokenBytes * 2 } && token.All(Char.IsAsciiHexDigit);

    static string TicketKey(string ticket) => ApplicationConstants.SessionTicketCacheKeyPrefix + ticket;

    static string SessionKey(string sessionId) => ApplicationConstants.SessionCacheKeyPrefix + sessionId;

    /// <summary>
    /// A ticket waiting for its redemption; the flag makes consuming it atomic, so one request wins any race.
    /// </summary>
    sealed class PendingTicket(SessionEntry entry, string? deviceToken, DateTimeOffset expiresAt)
    {
        int _consumed;

        public SessionEntry Entry { get; } = entry;

        public string? DeviceToken { get; } = deviceToken;

        public DateTimeOffset ExpiresAt { get; } = expiresAt;

        public bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
    }
}
```

In `Ui/Program.cs`, after `builder.Services.AddMemoryCache();`:

```csharp
// Server-side sessions behind the opaque cookie, and the sign-in tickets that open them
builder.Services.AddSingleton<SessionStore>();
```

- [ ] **Step 5: Run the tests**

Run: `dotnet test ./Askyl.Dsm.WebHosting.Tests --no-build --filter "FullyQualifiedName~SessionStoreTests"` after a build.
Expected: PASS (11). Prove `Redeem_ConcurrentAttempts_OnlyOneWins` by replacing `!pending.TryConsume()` with `false`:
it must fail with 8 results; restore. Prove `Redeem_RefusesAnExpiredTicket` by deleting the expiry check; restore.

- [ ] **Step 6: Verification Gate, then commit**

```bash
git add -A src
git commit -m "feat: server-side session store with one-shot tickets" -m "Sessions live on the server behind an opaque identifier; a signed-in
circuit gets a ticket the browser redeems once, atomically."
```

---

### Task 3: The DSM session on the store; sign-in returns a ticket

**Files:**

- Create: `Ui/Sessions/SessionContext.cs`, `Data/Results/SessionTicketResult.cs`, `Tests/Ui/Sessions/SessionContextTests.cs`
- Modify: `Data/Contracts/IDsmSession.cs`, `Data/Results/AuthenticationResult.cs`, `Ui/Services/DsmSession.cs`,
  `Ui/Services/AuthenticationService.cs`, `Ui/Infrastructure/LoginRateLimitPolicy.cs`, `Ui/Program.cs`,
  `Ui/Components/Pages/Login.razor`, `Logging/Server/Authentication/AuthenticationLoggingExtensions.cs`,
  `Logging/Server/DsmApi/DsmSessionLoggingExtensions.cs`, `Constants/Logging/LogEventIds.cs`
- Tests modified: `Tests/Ui/Services/DsmSessionTests.cs`, `Tests/Ui/Services/AuthenticationServiceTests.cs`,
  `Tests/Ui/Services/FileSystemServiceTests.cs` (its fake `IDsmSession`), `Tests/Data/Results/ResultTypesTests.cs`,
  `Tests/Data/Results/ResultSerializationTests.cs`, `Tests/Ui/Infrastructure/LoginRateLimitPolicyTests.cs`

**Interfaces:**

- Consumes: `SessionStore`, `SessionEntry`, `RedeemedTicket` (Task 2).
- Produces: `SessionContext` (Scoped) with `string? SessionId`, `string? DeviceToken`, `string ClientAddress`,
  `string? AcceptLanguage`, `void Capture(HttpContext context)`; `SessionTicketResult : ApiResultData<string>` with
  `CreateSuccess(string ticket)`, `CreateFailure(ApiErrorCode errorCode)`; `IDsmSession.ConnectAsync` returning
  `Task<SessionTicketResult>`, without `UserLanguage`/`UserDateFormat`/`UserTimeFormat`;
  `AuthenticationResult.SessionTicket` (`[JsonIgnore]`) and `CreateAuthenticated(string sessionTicket)`;
  `LoginRateLimitPolicy.CreateLimiter()` returning `PartitionedRateLimiter<string>`, registered keyed
  `ApplicationConstants.RateLimitPolicyLogin` and `ApplicationConstants.RateLimitPolicyDiagnostic`;
  `ApplicationConstants.SessionCookieName = "__Host-ADWH.Session"`.

- [ ] **Step 1: Constants and logs**

In `ApplicationConstants.cs`, after `SessionCacheKeyPrefix`:

```csharp
    /// <summary>
    /// The session cookie: an opaque identifier only, the session itself stays on the server. <c>__Host-</c> forbids a
    /// Domain attribute, so no subdomain can set it.
    /// </summary>
    public const string SessionCookieName = "__Host-ADWH.Session";
```

In `AuthenticationLoggingExtensions.cs`, add (next free id in the Authentication range):

```csharp
    /// <summary>
    /// A sign-in refused before reaching DSM: the client address used up its attempts for the window.
    /// </summary>
    [LoggerMessage(EventId = 1000009, Level = LogLevel.Warning, Message = "Sign-in throttled for client {ClientAddress}")]
    public static partial void LoginThrottled(this ILogger<ILogAuthenticationService> logger, string clientAddress);
```

and set `AuthenticationLast = 1000009`. In `DsmSessionLoggingExtensions.cs`, delete `SessionBindingRejected`
(2900009) and set `DsmSessionLast = 2900008`.

- [ ] **Step 2: `SessionContext` and its test**

`Ui/Sessions/SessionContext.cs`:

```csharp
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;

namespace Askyl.Dsm.WebHosting.Ui.Sessions;

/// <summary>
/// One scope's view of the browser, read once: a request at its start, a circuit when it opens. Values only: nothing
/// here keeps the HttpContext, which a circuit outlives and Kestrel recycles for later requests.
/// </summary>
public sealed class SessionContext
{
    public string? SessionId { get; private set; }

    public string? DeviceToken { get; private set; }

    public string ClientAddress { get; private set; } = ApplicationConstants.RateLimitUnknownPartitionKey;

    public string? AcceptLanguage { get; private set; }

    /// <summary>
    /// Copies the browser's session cookies, address and languages; the values stay unvalidated, as the browser sent them.
    /// </summary>
    public void Capture(HttpContext context)
    {
        SessionId = context.Request.Cookies[ApplicationConstants.SessionCookieName];
        DeviceToken = context.Request.Cookies[ApplicationConstants.DeviceTokenCookieName];
        ClientAddress = LoginRateLimitPolicy.ResolvePartitionKey(context);
        AcceptLanguage = context.Request.Headers.AcceptLanguage.ToString();
    }
}
```

`Tests/Ui/Sessions/SessionContextTests.cs`:

```csharp
using System.Net;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Http;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Sessions;

public class SessionContextTests
{
    [Fact]
    public void Capture_CopiesTheCookiesAddressAndLanguages()
    {
        var http = new DefaultHttpContext();
        http.Request.Headers.Cookie = $"{ApplicationConstants.SessionCookieName}=abc; {ApplicationConstants.DeviceTokenCookieName}=did";
        http.Request.Headers.AcceptLanguage = "fr-FR,fr;q=0.9";
        http.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.7");
        var context = new SessionContext();

        context.Capture(http);

        Assert.Equal("abc", context.SessionId);
        Assert.Equal("did", context.DeviceToken);
        Assert.Equal("192.0.2.7", context.ClientAddress);
        Assert.Equal("fr-FR,fr;q=0.9", context.AcceptLanguage);
    }

    [Fact]
    public void Uncaptured_HasNoSession_AndTheSharedUnknownAddress()
    {
        var context = new SessionContext();

        Assert.Null(context.SessionId);
        Assert.Equal(ApplicationConstants.RateLimitUnknownPartitionKey, context.ClientAddress);
    }
}
```

In `Ui/Program.cs`: after `builder.Services.AddSingleton<SessionStore>();` add
`builder.Services.AddScoped<SessionContext>();`, and right after `app.UseForwardedHeaders();` add:

```csharp
// Every request reads the browser's session cookies once, after the forwarded headers fixed its address; a circuit's
// scope does the same when the circuit opens (CircuitActivityGate)
app.Use((context, next) =>
{
    context.RequestServices.GetRequiredService<SessionContext>().Capture(context);
    return next();
});
```

- [ ] **Step 3: Result types and contract**

`Data/Results/SessionTicketResult.cs`:

```csharp
using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Data.Results;

/// <summary>
/// A sign-in's outcome: the one-shot ticket that opens the session, or why there is none.
/// </summary>
public sealed class SessionTicketResult(bool success, string? message, string? value, ApiErrorCode errorCode = default)
    : ApiResultData<string>(success, message, value, errorCode)
{
    [JsonConstructor]
    private SessionTicketResult() : this(false, null, default!, ApiErrorCode.Failure) { }

    public static SessionTicketResult CreateSuccess(string ticket)
        => new(true, null, ticket, ApiErrorCode.None);

    public static SessionTicketResult CreateFailure(ApiErrorCode errorCode)
        => new(false, null, null, errorCode);
}
```

`Data/Results/AuthenticationResult.cs` becomes (keep the existing XML docs on the members that stay):

```csharp
using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Data.Results;

public sealed class AuthenticationResult : ApiResult
{
    [JsonConstructor]
    private AuthenticationResult() : base() { }

    private AuthenticationResult(bool success, string? message, string? sessionTicket, ApiErrorCode errorCode)
        : base(success, message, errorCode)
    {
        SessionTicket = sessionTicket;
    }

    /// <summary>
    /// The one-shot ticket the browser redeems for its session cookie; never serialized.
    /// </summary>
    [JsonIgnore]
    public string? SessionTicket { get; init; }

    [JsonIgnore]
    public bool IsAuthenticated => Success;

    public static AuthenticationResult CreateAuthenticated(string sessionTicket)
        => new(true, null, sessionTicket, ApiErrorCode.None);

    public static AuthenticationResult CreateNotAuthenticated(string message)
        => new(false, message, null, ApiErrorCode.Failure);

    public static AuthenticationResult CreateDsmUnreachable(string message)
        => new(false, message, null, ApiErrorCode.DsmUnreachable);
}
```

In `Data/Contracts/IDsmSession.cs`: delete `UserLanguage`, `UserDateFormat`, `UserTimeFormat`; change `ConnectAsync` to

```csharp
    /// <summary>
    /// Signs in to DSM, rejects non-administrators, and returns the one-shot ticket that opens the session.
    /// </summary>
    Task<SessionTicketResult> ConnectAsync(LoginCredentials model, CancellationToken cancellationToken = default);
```

- [ ] **Step 4: `DsmSession` on the store**

Replace the body of `Ui/Services/DsmSession.cs` from the class declaration to the end of `ConnectAsync`, and every
member that touched `ISession`, cookies or the binding, so that the class reads (keep `ConfirmWithDsmAsync`,
`BuildValidationCacheKey`, `RevokeSessionAsync`'s logging, `DeviceTokenPattern`, `DisposeAsync` as they are, except
where shown):

```csharp
/// <summary>
/// Per-scope DSM session over DsmApiClient: the SID lives in the server-side SessionStore, found through the identifier
/// the scope captured; TTL validation cache and the sign-in that issues the session's ticket.
/// </summary>
public sealed partial class DsmSession(DsmApiClient client, SessionContext context, SessionStore store, IMemoryCache validationCache, ILogger<ILogDsmSession> logger) : IDsmSession, IAsyncDisposable
{
    private readonly DsmApiClient _client = client;
    private readonly SemaphoreSlim _validationLock = new(1, 1);

    private SessionEntry? Entry => store.Find(context.SessionId);

    /// <summary>
    /// Whether this scope's browser holds a live session.
    /// </summary>
    public bool HasSession => Entry is not null;

    /// <summary>
    /// Signs in to DSM, rejects users without administrator rights, and returns the ticket that opens the session.
    /// </summary>
    public async Task<SessionTicketResult> ConnectAsync(LoginCredentials model, CancellationToken cancellationToken = default)
    {
        var (sid, deviceToken) = await AuthenticateAsync(model, cancellationToken);

        if (sid is null)
        {
            return SessionTicketResult.CreateFailure(ApiErrorCode.Unauthorized);
        }

        // A cached entry for a recycled SID must never skip the administrator check below
        validationCache.Remove(BuildValidationCacheKey(sid));

        // DSM authenticates non-administrators too
        if (!await ConfirmWithDsmAsync(sid, model.Login, cancellationToken))
        {
            // The SID is live: revoke it rather than leave a usable session on the NAS
            logger.NotAnAdministrator(model.Login);
            await RevokeSessionAsync(sid, cancellationToken);
            return SessionTicketResult.CreateFailure(ApiErrorCode.Forbidden);
        }

        var entry = await FetchUserPreferencesAsync(new(sid, model.Login, null, null, null), cancellationToken);

        return SessionTicketResult.CreateSuccess(store.IssueTicket(entry, deviceToken));
    }

    /// <summary>
    /// Requires a session in the store, then DSM's confirmation of its SID; fails closed.
    /// </summary>
    public async Task<bool> ValidateSessionAsync(CancellationToken cancellationToken = default)
        => Entry is { } entry && await ConfirmWithDsmAsync(entry.Sid, entry.Username, cancellationToken);

    /// <summary>
    /// Revokes the session on the NAS, then ends it for every tab; <see cref="Disconnect"/> alone leaves a live SID usable.
    /// </summary>
    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (Entry is { } entry)
        {
            await RevokeSessionAsync(entry.Sid, cancellationToken);
        }

        Disconnect();
    }

    /// <summary>
    /// Ends the session without contacting the NAS: only for a dead SID, otherwise <see cref="DisconnectAsync"/>.
    /// </summary>
    public void Disconnect()
    {
        // Evict while the SID the key derives from is still known, or an ended session passes until the TTL
        if (Entry is { } entry)
        {
            validationCache.Remove(BuildValidationCacheKey(entry.Sid));
        }

        store.Remove(context.SessionId);
    }

    /// <summary>
    /// Executes an API call with the session's SID attached.
    /// </summary>
    public Task<R?> ExecuteAsync<R>(IApiParameters parameters, CancellationToken cancellationToken = default) where R : IApiResponse
        => _client.ExecuteAsync<R>(Entry?.Sid, parameters, cancellationToken);

    /// <summary>
    /// Executes a simple API call with the session's SID attached.
    /// </summary>
    public Task<ApiResponseBase<object>?> ExecuteSimpleAsync(IApiParameters parameters, CancellationToken cancellationToken = default)
        => _client.ExecuteAsync<ApiResponseBase<object>>(Entry?.Sid, parameters, cancellationToken);
```

`RevokeSessionAsync` takes the SID: `private async Task RevokeSessionAsync(string sid, CancellationToken cancellationToken)`,
its body unchanged except `Sid` → `sid` and the early return on an empty SID removed. `AuthenticateAsync` returns
both values:

```csharp
    private async Task<(string? Sid, string? DeviceToken)> AuthenticateAsync(LoginCredentials model, CancellationToken cancellationToken)
    {
        // DSM's port may have changed hands since the cached handshake: whatever holds it must answer as DSM first
        await _client.ConfirmDsmAsync(cancellationToken);

        var login = new AuthenticateLogin(model.Login, model.Password, model.OtpCode);
        var parameters = new AuthLoginParameters(login);
        var response = await _client.ExecuteAsync<AuthLoginResponse>(null, parameters, cancellationToken, PresentedDeviceToken());

        if (response?.Success != true || response.Data is null)
        {
            var errorMessage = response?.Error?.Errors?.Reason ?? "Authentication failed";
            logger.AuthenticationFailed(errorMessage);
            return (null, null);
        }

        logger.AuthenticationSuccess(model.Login);

        // DSM gives a device token at every login: kept with the ticket, the endpoint sets it as a cookie
        var deviceToken = response.Data.Did is { } did && DeviceTokenPattern().IsMatch(did) ? did : null;

        return (response.Data.Sid, deviceToken);
    }

    /// <summary>
    /// The device token this browser presented, if well formed: it ends up in a Cookie header sent to DSM, where a forged
    /// value would add cookies of its own.
    /// </summary>
    private string? PresentedDeviceToken()
        => context.DeviceToken is { } token && DeviceTokenPattern().IsMatch(token) ? token : null;
```

`FetchUserPreferencesAsync` returns the entry with the preferences:

```csharp
    private async Task<SessionEntry> FetchUserPreferencesAsync(SessionEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _client.ExecuteAsync<CoreUserSettingsResponse>(entry.Sid, new CoreUserSettingsParameters(), cancellationToken);
            var personal = response?.Data?.Personal;

            return entry with
            {
                UserLanguage = personal?.Lang is { Length: > 0 } lang ? lang : null,
                UserDateFormat = personal?.DateFormat is { Length: > 0 } dateFormat ? dateFormat : null,
                UserTimeFormat = personal?.TimeFormat is { Length: > 0 } timeFormat ? timeFormat : null
            };
        }
        catch (Exception ex)
        {
            logger.FetchUserPreferencesFailed(ex);
            return entry;
        }
    }
```

Delete: the `Sid`, `Username`, `Binding` properties, `UserLanguage`/`UserDateFormat`/`UserTimeFormat`,
`IsBoundToThisBrowser`, `BindToThisBrowser`, `BuildBindingCookieOptions`, `KeepDeviceToken`, `UpdateSessionValue`,
and the `IHttpContextAccessor` parameter. Remove the `using` directives the build reports as unused (format does it).

- [ ] **Step 5: The limiter and `AuthenticationService`**

In `Ui/Infrastructure/LoginRateLimitPolicy.cs`, keep `Partition` and `ResolvePartitionKey`, have `Partition` reuse
the options, and add:

```csharp
    /// <summary>
    /// The window both throttles share: five attempts a minute per client address.
    /// </summary>
    static FixedWindowRateLimiterOptions WindowOptions() => new()
    {
        PermitLimit = ApplicationConstants.LoginRateLimitPermitLimit,
        Window = TimeSpan.FromMinutes(ApplicationConstants.LoginRateLimitWindowMinutes)
    };

    /// <summary>
    /// A limiter per client address with the same window, for checks made inside a circuit, which no middleware sees.
    /// </summary>
    public static PartitionedRateLimiter<string> CreateLimiter()
        => PartitionedRateLimiter.Create<string, string>(clientAddress => RateLimitPartition.GetFixedWindowLimiter(clientAddress, _ => WindowOptions()));
```

In `Ui/Program.cs`, after
`builder.Services.AddScoped<SessionContext>();`:

```csharp
// The login and the DSM re-check are throttled where they now run, in the circuit: one limiter each, per client address
builder.Services.AddKeyedSingleton(ApplicationConstants.RateLimitPolicyLogin, (_, _) => LoginRateLimitPolicy.CreateLimiter());
builder.Services.AddKeyedSingleton(ApplicationConstants.RateLimitPolicyDiagnostic, (_, _) => LoginRateLimitPolicy.CreateLimiter());
```

In `Ui/Services/AuthenticationService.cs`: replace the parameter `IHttpContextAccessor httpContextAccessor` with
`SessionContext sessionContext` and add
`[FromKeyedServices(ApplicationConstants.RateLimitPolicyLogin)] PartitionedRateLimiter<string> loginLimiter`
(the declaration stays multi-line). In `LoginAsync`, replace the `clientAddress` line and insert the throttle before
the validation:

```csharp
        // Failures log who tried, never what was typed as the account: a password lands there by mistake
        var clientAddress = sessionContext.ClientAddress;

        // Five attempts a minute per client address, as the login route had: the form now signs in from its circuit
        using var lease = loginLimiter.AttemptAcquire(clientAddress);

        if (!lease.IsAcquired)
        {
            logger.LoginThrottled(clientAddress);
            return AuthenticationResult.CreateNotAuthenticated(localizer[LK.Error.RateLimitExceeded]);
        }
```

change `ApiResult connection;` to `SessionTicketResult connection;`, and replace the end of `LoginAsync` (from
`var culture = …` to the return) with:

```csharp
        logger.LoginSuccessful(login);
        return AuthenticationResult.CreateAuthenticated(connection.Value!);
```

In `Ui/Components/Pages/Login.razor`, delete the line
`cultureManager.InitializeFromLogin(result.Culture, result.DateFormat, result.TimeFormat);` (Task 4 replaces the
success path; Task 6 removes `ICultureManager`).

- [ ] **Step 6: Adapt the tests**

`Tests/Ui/Services/DsmSessionTests.cs` — the fixture moves from `FakeSession`/`IHttpContextAccessor` to the store:

```csharp
    readonly MemoryCache _cache;            // sessions, tickets and validations in one cache, as Program.cs registers it
    readonly SessionStore _store;
    SessionContext _context = new();

    // in the constructor, replacing _session/_request/_httpContextAccessor/_validationCache:
    _cache = new MemoryCache(new MemoryCacheOptions());
    _store = new SessionStore(_cache, TimeProvider.System);

    DsmSession CreateSession() => new(CreateClient(), _context, _store, _cache, _logger.Object);

    void SeedAuthenticatedSession(string username)
        => _context = ContextFor(_store.Redeem(_store.IssueTicket(new("test-sid", username, null, null, null), null))!.SessionId, null);

    static SessionContext ContextFor(string? sessionId, string? deviceToken)
    {
        var http = new DefaultHttpContext();
        List<string> cookies = [];

        if (sessionId is not null)
        {
            cookies.Add($"{ApplicationConstants.SessionCookieName}={sessionId}");
        }

        if (deviceToken is not null)
        {
            cookies.Add($"{ApplicationConstants.DeviceTokenCookieName}={Uri.EscapeDataString(deviceToken)}");
        }

        if (cookies.Count > 0)
        {
            http.Request.Headers.Cookie = String.Join("; ", cookies);
        }

        var context = new SessionContext();
        context.Capture(http);
        return context;
    }
```

Replace `_validationCache` with `_cache` everywhere; delete `FakeSession`, `StartRequest`, `IssuedBindingCookie` and
these tests, whose subject is gone (the rotation replaces the binding; Task 4 tests it):
`ValidateSessionAsync_NoUsername_ReturnsFalse`, `ValidateSessionAsync_RejectsAFixatedSession_EvenWhileItsSidIsCached`,
`ConnectAsync_Administrator_IssuesABindingCookieMatchingTheSession`, `ConnectAsync_ReplacesTheBinding_OnEveryLogin`,
`Disconnect_ClearsTheBinding_AndExpiresItsCookie`. Change these:

- `ConnectAsync_NonAdministrator_ReturnsForbiddenAndClearsSession` → rename `…ReturnsForbidden_AndIssuesNoTicket`;
  replace its three `_session.Get` asserts with `Assert.Null(result.Value);`.
- `ConnectAsync_PresentsTheBrowsersDeviceToken_AndOnlyAWellFormedOne`: replace the `_request.Request.Headers.Cookie`
  block with `_context = ContextFor(null, presented);`.
- `ConnectAsync_KeepsTheDeviceTokenDsmGives_InTheBrowser` → rename `ConnectAsync_ReturnsTheDeviceTokenDsmGives_WithTheTicket`:

```csharp
        var result = await CreateSession().ConnectAsync(new LoginCredentials("admin", "password", null));

        // Assert — the endpoint that redeems the ticket sets it as a cookie
        Assert.True(result.Success);
        Assert.Equal("device-token-from-dsm", _store.Redeem(result.Value)!.DeviceToken);
```

(the DSM answers in the test give `did` = `device-token-from-dsm`, which `DeviceTokenPattern` accepts).

- `ConnectAsync_Administrator_ReturnsSuccessAndPersistsSession` → rename `…IssuesATicketThatOpensTheSession`; assert
  `var sessionId = _store.Redeem(result.Value)!.SessionId;` then
  `Assert.Equal(("test-sid", "admin"), (_store.Find(sessionId)!.Sid, _store.Find(sessionId)!.Username));`.
- `DisconnectAsync_*` and `Disconnect_ClearsSessionState`: seed with `SeedAuthenticatedSession("admin")`, assert
  `Assert.False(CreateSession().HasSession);` instead of reading `_session`.
- `ValidateSessionAsync_CallsDsmAgain_AfterTheSessionIsDisconnected`: after `Disconnect()`, seed a new session with
  the same SID before validating again (the ended session no longer exists).

Add:

```csharp
    [Fact]
    public async Task Disconnect_EndsTheSession_ForEveryTabHoldingIt()
    {
        SeedAuthenticatedSession("admin");
        var otherTab = ContextFor(_context.SessionId, null);

        CreateSession().Disconnect();

        Assert.False(new DsmSession(CreateClient(), otherTab, _store, _cache, _logger.Object).HasSession);
        Assert.False(await new DsmSession(CreateClient(), otherTab, _store, _cache, _logger.Object).ValidateSessionAsync());
    }
```

`Tests/Ui/Services/AuthenticationServiceTests.cs`: replace the field
`readonly HttpContextAccessor _http = new() { HttpContext = new DefaultHttpContext() };` and `CreateService` with:

```csharp
    readonly PartitionedRateLimiter<string> _loginLimiter = LoginRateLimitPolicy.CreateLimiter();
    SessionContext _sessionContext = new();

    AuthenticationService CreateService(ILogger<ILogAuthenticationService>? logger = null)
        => new(_dsmSession.Object, _diagnostic.Object, new LoginCredentialsValidator(), _sessionContext, _loginLimiter, _time, logger ?? _logger.Object, _localizer.Object);
```

(xUnit builds the class per test, so each test gets a fresh limiter.) In
`LoginAsync_AFailedLogin_LogsTheClientAddress_NeverWhatWasTypedAsTheAccount`, replace the line setting
`_http.HttpContext…RemoteIpAddress` with a capture: build a `DefaultHttpContext`, set its
`Connection.RemoteIpAddress` to the same address, then `_sessionContext.Capture(http);`. Setups of `ConnectAsync` return `SessionTicketResult.CreateSuccess("ticket")`
or `SessionTicketResult.CreateFailure(ApiErrorCode.Unauthorized)` (or `.Forbidden` where the test covers a
non-administrator); delete the `UserLanguage`/`UserDateFormat`/`UserTimeFormat` setups;
`LoginAsync_ReturnsSuccess_WithValidCredentials` asserts `Assert.Equal("ticket", result.SessionTicket);`. Delete
`LoginBudget_AndAFullDiagnostic_FitInsideTheBrowsersWait` only in Task 8, with the HTTP client timeout it compares
against. Add:

```csharp
    [Fact]
    public async Task LoginAsync_RefusesTheSixthAttemptFromOneAddress_WithoutContactingDsm()
    {
        _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SessionTicketResult.CreateFailure(ApiErrorCode.Unauthorized));
        var service = CreateService();

        for (var i = 0; i < ApplicationConstants.LoginRateLimitPermitLimit; i++)
        {
            await service.LoginAsync("admin", "wrong", null);
        }

        var result = await service.LoginAsync("admin", "wrong", null);

        Assert.False(result.Success);
        _dsmSession.Verify(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()), Times.Exactly(ApplicationConstants.LoginRateLimitPermitLimit));
    }
```

`Tests/Ui/Services/FileSystemServiceTests.cs`: in its fake `IDsmSession`, delete the three user-preference
properties and make `ConnectAsync` return `Task.FromResult(SessionTicketResult.CreateFailure(ApiErrorCode.Failure))`.

`Tests/Data/Results/ResultTypesTests.cs`: `AuthenticationResult_CreateAuthenticated_SetsSuccess` uses
`AuthenticationResult.CreateAuthenticated("ticket")` and asserts `Success` and `SessionTicket == "ticket"`.
`Tests/Data/Results/ResultSerializationTests.cs`: the round trip asserts `Success`/`Message` survive and
`SessionTicket` is null after deserialization (it is never serialized).

`Tests/Ui/Infrastructure/LoginRateLimitPolicyTests.cs`: add

```csharp
    [Fact]
    public void CreateLimiter_RefusesTheSixthAttempt_AndKeepsAnotherAddressAllowed()
    {
        using var limiter = LoginRateLimitPolicy.CreateLimiter();

        for (var i = 0; i < ApplicationConstants.LoginRateLimitPermitLimit; i++)
        {
            Assert.True(limiter.AttemptAcquire("192.0.2.1").IsAcquired);
        }

        Assert.False(limiter.AttemptAcquire("192.0.2.1").IsAcquired);
        Assert.True(limiter.AttemptAcquire("192.0.2.2").IsAcquired);
    }
```

- [ ] **Step 7: Verification Gate; prove; commit**

Prove `LoginAsync_RefusesTheSixthAttemptFromOneAddress_WithoutContactingDsm` by deleting the `if (!lease.IsAcquired)`
block; prove `Disconnect_EndsTheSession_ForEveryTabHoldingIt` by deleting `store.Remove(context.SessionId);`.

```bash
git add -A src
git commit -m "feat: keep the DSM session in the server-side store" -m "DsmSession no longer touches the HttpContext: a scope captures the
browser's identifier once and the SID stays on the server. A sign-in
returns the ticket that opens the session, throttled per client
address where the circuit runs it."
```

---

### Task 4: The rotation endpoint, the sign-in form and the sign-out

**Files:**

- Create: `Ui/Endpoints/SessionEndpoints.cs`, `Ui/wwwroot/js/session.js`, `Constants/UI/JsFunctions.cs`,
  `Tests/Ui/Endpoints/SessionEndpointsTests.cs`
- Modify: `Constants/Application/ApplicationConstants.cs`, `Ui/Program.cs`, `Ui/Components/App.razor`,
  `Ui/Components/Pages/Login.razor`, `Ui/Components/Pages/Home.razor`,
  `Logging/Server/DsmApi/DsmSessionLoggingExtensions.cs`, `Constants/Logging/LogEventIds.cs`

**Interfaces:**

- Consumes: `SessionStore.Redeem` (Task 2), `AuthenticationResult.SessionTicket` (Task 3).
- Produces: `SessionEndpoints.MapSessionEndpoints(this IEndpointRouteBuilder)`; `ApplicationConstants.SessionRotateRoute = "session/rotate"`,
  `ApplicationConstants.SessionTicketFormField = "t"`; `JsFunctions.SessionRotate = "adwhSession.rotate"`.

- [ ] **Step 1: Constants and logs**

`ApplicationConstants.cs`, after `SessionCookieName`:

```csharp
    /// <summary>
    /// The minimal endpoint the browser posts a sign-in ticket to, below the path base.
    /// </summary>
    public const string SessionRotateRoute = "session/rotate";

    /// <summary>
    /// The form field carrying the ticket.
    /// </summary>
    public const string SessionTicketFormField = "t";
```

`Constants/UI/JsFunctions.cs`:

```csharp
namespace Askyl.Dsm.WebHosting.Constants.UI;

/// <summary>
/// The JavaScript functions the components call, as wwwroot/js defines them.
/// </summary>
public static class JsFunctions
{
    /// <summary>
    /// Posts a sign-in ticket to the rotation endpoint (session.js).
    /// </summary>
    public const string SessionRotate = "adwhSession.rotate";
}
```

`DsmSessionLoggingExtensions.cs` (2900009 stays retired, never reused):

```csharp
    /// <summary>
    /// A sign-in ticket redeemed: the browser now holds a fresh session identifier.
    /// </summary>
    [LoggerMessage(EventId = 2900010, Level = LogLevel.Information, Message = "Session opened for client {ClientAddress}")]
    public static partial void SessionOpened(this ILogger<ILogDsmSession> logger, string clientAddress);

    /// <summary>
    /// A ticket presented to the rotation endpoint was unknown, replayed or expired.
    /// </summary>
    [LoggerMessage(EventId = 2900011, Level = LogLevel.Warning, Message = "Sign-in ticket refused for client {ClientAddress}")]
    public static partial void SessionTicketRefused(this ILogger<ILogDsmSession> logger, string clientAddress);
```

and `DsmSessionLast = 2900011`.

- [ ] **Step 2: Write the failing tests**

`Tests/Ui/Endpoints/SessionEndpointsTests.cs`:

```csharp
using System.Net;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Endpoints;

public class SessionEndpointsTests(ApplicationHostFactory factory) : IClassFixture<ApplicationHostFactory>
{
    static readonly string RotateUrl = $"{ApplicationConstants.ApplicationUrlSubPath}/{ApplicationConstants.SessionRotateRoute}";

    SessionStore Store => factory.Services.GetRequiredService<SessionStore>();

    HttpClient CreateClient() => factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    static FormUrlEncodedContent TicketForm(string ticket) => new([new(ApplicationConstants.SessionTicketFormField, ticket)]);

    static SetCookieHeaderValue? SessionCookie(HttpResponseMessage response)
        => response.Headers.TryGetValues(HeaderNames.SetCookie, out var values)
            ? SetCookieHeaderValue.ParseList([.. values]).SingleOrDefault(c => c.Name == ApplicationConstants.SessionCookieName)
            : null;

    [Fact]
    public async Task ValidTicket_SetsAFreshSessionCookie_AndGoesHome()
    {
        var ticket = Store.IssueTicket(new("sid-1", "admin", null, null, null), null);
        using var client = CreateClient();

        using var response = await client.PostAsync(RotateUrl, TicketForm(ticket));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"{ApplicationConstants.ApplicationUrlSubPath}/", response.Headers.Location?.OriginalString);
        var cookie = SessionCookie(response);
        Assert.NotNull(cookie);
        Assert.True(cookie.HttpOnly);
        Assert.True(cookie.Secure);
        Assert.Equal(SameSiteMode.Strict, cookie.SameSite);
        Assert.Equal("/", cookie.Path.ToString());
        Assert.NotEqual(ticket, cookie.Value.ToString());
        Assert.Equal("sid-1", Store.Find(cookie.Value.ToString())?.Sid);
    }

    [Fact]
    public async Task ReplayedTicket_IsRefused_AndSentToTheLoginPage()
    {
        var ticket = Store.IssueTicket(new("sid-2", "admin", null, null, null), null);
        using var client = CreateClient();
        using var first = await client.PostAsync(RotateUrl, TicketForm(ticket));

        using var replay = await client.PostAsync(RotateUrl, TicketForm(ticket));

        Assert.Equal(HttpStatusCode.Redirect, replay.StatusCode);
        Assert.Equal($"{ApplicationConstants.ApplicationUrlSubPath}/{ApplicationConstants.LoginPagePath}", replay.Headers.Location?.OriginalString);
        Assert.Null(SessionCookie(replay));
    }

    [Fact]
    public async Task APlantedSessionCookie_IsOverwrittenWithAFreshIdentifier()
    {
        const string Planted = "ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789";
        var ticket = Store.IssueTicket(new("sid-3", "admin", null, null, null), null);
        using var client = CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, RotateUrl) { Content = TicketForm(ticket) };
        request.Headers.Add(HeaderNames.Cookie, $"{ApplicationConstants.SessionCookieName}={Planted}");

        using var response = await client.SendAsync(request);

        Assert.NotEqual(Planted, SessionCookie(response)?.Value.ToString());
        Assert.Null(Store.Find(Planted));
    }

    [Fact]
    public async Task TheDeviceTokenDsmGave_IsKeptAsItsOwnCookie()
    {
        var ticket = Store.IssueTicket(new("sid-4", "admin", null, null, null), "device-token");
        using var client = CreateClient();

        using var response = await client.PostAsync(RotateUrl, TicketForm(ticket));

        var device = SetCookieHeaderValue.ParseList([.. response.Headers.GetValues(HeaderNames.SetCookie)])
            .Single(c => c.Name == ApplicationConstants.DeviceTokenCookieName);
        Assert.Equal("device-token", device.Value.ToString());
        Assert.True(device.HttpOnly);
        Assert.True(device.Expires > DateTimeOffset.UtcNow.AddDays(30));
    }

    [Fact]
    public async Task APostWithoutTicket_IsSentToTheLoginPage()
    {
        using var client = CreateClient();

        using var response = await client.PostAsync(RotateUrl, null);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Null(SessionCookie(response));
    }
}
```

Run the build: FAIL (route not mapped, `MapSessionEndpoints` missing).

- [ ] **Step 3: Implement the endpoint**

`Ui/Endpoints/SessionEndpoints.cs`:

```csharp
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Sessions;

namespace Askyl.Dsm.WebHosting.Ui.Endpoints;

/// <summary>
/// The one HTTP endpoint the session needs: a circuit cannot set a cookie, so the browser posts the ticket its
/// sign-in received and gets the session cookie in return.
/// </summary>
public static class SessionEndpoints
{
    /// <summary>
    /// Maps <c>POST session/rotate</c>. The one-shot ticket doubles as its CSRF token: secret, single-use, seconds long.
    /// </summary>
    public static void MapSessionEndpoints(this IEndpointRouteBuilder routes)
        => routes.MapPost(ApplicationConstants.SessionRotateRoute, RedeemTicketAsync).DisableAntiforgery();

    internal static async Task<IResult> RedeemTicketAsync(HttpContext context, SessionStore store, ILogger<ILogDsmSession> logger)
    {
        var form = context.Request.HasFormContentType ? await context.Request.ReadFormAsync(context.RequestAborted) : null;
        var redeemed = store.Redeem(form?[ApplicationConstants.SessionTicketFormField].ToString());
        var clientAddress = LoginRateLimitPolicy.ResolvePartitionKey(context);

        if (redeemed is null)
        {
            logger.SessionTicketRefused(clientAddress);
            return TypedResults.Redirect($"{context.Request.PathBase}/{ApplicationConstants.LoginPagePath}");
        }

        // A fresh identifier at every sign-in: one a third party planted before it is overwritten here
        context.Response.Cookies.Append(ApplicationConstants.SessionCookieName, redeemed.SessionId, new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/" });

        // It outlives the session: DSM keeps trusting this browser after a sign-out
        if (redeemed.DeviceToken is { } deviceToken)
        {
            context.Response.Cookies.Append(ApplicationConstants.DeviceTokenCookieName, deviceToken, new()
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Strict,
                Expires = DateTimeOffset.UtcNow.AddDays(ApplicationConstants.DeviceTokenCookieDays)
            });
        }

        logger.SessionOpened(clientAddress);

        return TypedResults.Redirect($"{context.Request.PathBase}/");
    }
}
```

In `Ui/Program.cs`, after `app.MapErrorEndpoints();` add `app.MapSessionEndpoints();`.

- [ ] **Step 4: Run the endpoint tests**

Expected: PASS (5). Prove `ValidTicket_SetsAFreshSessionCookie_AndGoesHome` by commenting out the session cookie's
`Append`: it fails on `Assert.NotNull(cookie)`; restore.

- [ ] **Step 5: The sign-in form and the sign-out**

`Ui/wwwroot/js/session.js`:

```text
// A sign-in hands the browser a one-shot ticket to redeem over HTTP, since a circuit cannot set the session cookie.
// Posted, never put in a URL: no history entry or access log line ever holds it
window.adwhSession = {
    rotate: (action, fieldName, ticket) => {
        const form = document.createElement('form');
        form.method = 'post';
        form.action = new URL(action, document.baseURI).href;

        const field = document.createElement('input');
        field.type = 'hidden';
        field.name = fieldName;
        field.value = ticket;

        form.append(field);
        document.body.append(form);
        form.submit();
    }
};
```

In `Ui/Components/App.razor`, before the `blazor.web.js` script: `<script src="@Assets["js/session.js"]"></script>`.

In `Ui/Components/Pages/Login.razor`: add `@using Askyl.Dsm.WebHosting.Constants.UI` and `@inject IJSRuntime JSRuntime`;
replace the success path (from the toast to the navigation) with:

```csharp
            // A circuit cannot set a cookie: the browser redeems the ticket over HTTP, which also reloads the page in the
            // user's language
            await JSRuntime.InvokeVoidAsync(JsFunctions.SessionRotate, ApplicationConstants.SessionRotateRoute, ApplicationConstants.SessionTicketFormField, result.SessionTicket);
```

In `Ui/Components/Pages/Home.razor`, in `Logout`, replace `navigation.NavigateTo(ApplicationConstants.LoginPagePath);`
with:

```csharp
            // A reload: the ended session leaves this circuit nothing to show, and the login page opens a fresh one
            navigation.NavigateTo(ApplicationConstants.LoginPagePath, forceLoad: true);
```

In `Tests/Ui/ComponentRenderingTests.cs`, the sign-in tests that asserted the toast and the navigation after a
successful login assert instead the JS invocation:
`Assert.Contains(_ctx.JSInterop.Invocations, i => i.Identifier == JsFunctions.SessionRotate && (string?)i.Arguments[2] == "ticket");`
with the login mock returning `AuthenticationResult.CreateAuthenticated("ticket")`.

- [ ] **Step 6: Verification Gate; commit**

```bash
git add -A src
git commit -m "feat: open the session through a ticket posted to the server" -m "The sign-in form posts its one-shot ticket to session/rotate, which
sets a fresh session identifier and DSM's device token. Signing out
ends the session server-side and reloads the login page."
```

---

### Task 5: Access control — HTTP, router guard, circuit gate

**Files:**

- Create: `Ui/Authorization/PageAccess.cs`, `Ui/Authorization/CircuitActivityGate.cs`,
  `Tests/Ui/Authorization/CircuitActivityGateTests.cs`, `Tests/Ui/AppRedirectTests.cs`
- Modify: `Ui/Components/App.razor`, `Ui/Services/AuthenticationNavigationGuard.cs`, `Ui/Program.cs`,
  `Constants/UI/JsFunctions.cs`, `Logging/Server/DsmApi/DsmSessionLoggingExtensions.cs`, `Constants/Logging/LogEventIds.cs`,
  `Tests/Ui/Services/AuthenticationNavigationGuardTests.cs`

**Interfaces:**

- Consumes: `SessionContext.Capture`, `IDsmSession.ValidateSessionAsync` (Task 3).
- Produces: `PageAccess.IsPublic(string baseRelativePath)` and `PageAccess.IsPublic(NavigationManager navigation)`;
  `CircuitActivityGate : CircuitHandler` (Scoped); `JsFunctions.LocationReplace = "location.replace"`.

- [ ] **Step 1: Logs and constant**

`JsFunctions.cs`:

```csharp
    /// <summary>
    /// Leaves for another page without a history entry.
    /// </summary>
    public const string LocationReplace = "location.replace";
```

`DsmSessionLoggingExtensions.cs`:

```csharp
    /// <summary>
    /// A circuit's activity refused: no session DSM still confirms, outside the public pages.
    /// </summary>
    [LoggerMessage(EventId = 2900012, Level = LogLevel.Warning, Message = "Circuit activity refused for client {ClientAddress}: no valid session")]
    public static partial void CircuitActivityRefused(this ILogger<ILogDsmSession> logger, string clientAddress);

    /// <summary>
    /// A circuit opened without the connection's HttpContext: it carries no session, so every protected page refuses it.
    /// </summary>
    [LoggerMessage(EventId = 2900013, Level = LogLevel.Warning, Message = "Circuit opened without its connection's HttpContext; it has no session")]
    public static partial void CircuitOpenedWithoutHttpContext(this ILogger<ILogDsmSession> logger);
```

and `DsmSessionLast = 2900013`.

- [ ] **Step 2: `PageAccess`**

```csharp
using Askyl.Dsm.WebHosting.Constants.Application;
using Microsoft.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Ui.Authorization;

/// <summary>
/// The pages a visitor without a session may open; every other page needs one.
/// </summary>
public static class PageAccess
{
    // The login page, which also shows the DSM diagnostic
    static readonly string[] PublicPages = [ApplicationConstants.LoginPagePath];

    public static bool IsPublic(NavigationManager navigation) => IsPublic(navigation.ToBaseRelativePath(navigation.Uri));

    public static bool IsPublic(string baseRelativePath)
        => PublicPages.Contains(baseRelativePath.Split('?', '#')[0].Trim('/'), StringComparer.OrdinalIgnoreCase);
}
```

- [ ] **Step 3: Write the failing tests**

`Tests/Ui/Authorization/CircuitActivityGateTests.cs`:

```csharp
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.UI;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Ui.Authorization;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Authorization;

public class CircuitActivityGateTests
{
    const string BaseUri = "https://nas.example/adwh/";

    readonly Mock<IDsmSession> _dsmSession = new();
    readonly Mock<IJSRuntime> _jsRuntime = new();
    readonly Mock<IHttpContextAccessor> _httpContextAccessor = new();
    readonly SessionContext _sessionContext = new();

    CircuitActivityGate CreateGate(string page)
        => new(_sessionContext, _dsmSession.Object, new FixedNavigationManager(BaseUri, page), _jsRuntime.Object, _httpContextAccessor.Object, Mock.Of<ILogger<ILogDsmSession>>());

    static async Task<bool> RunAsync(CircuitActivityGate gate)
    {
        var ran = false;
        await gate.CreateInboundActivityHandler(_ => { ran = true; return Task.CompletedTask; })(null!);
        return ran;
    }

    [Fact]
    public async Task ProtectedPage_WithoutSession_NeverRunsTheActivity_AndSendsTheBrowserToLogin()
    {
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);
        var ran = false;
        var handler = CreateGate(ApplicationConstants.HomePagePath).CreateInboundActivityHandler(_ => { ran = true; return Task.CompletedTask; });

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => handler(null!));

        Assert.False(ran);
        _jsRuntime.Verify(js => js.InvokeAsync<IJSVoidResult>(JsFunctions.LocationReplace, It.Is<object?[]>(a => (string?)a[0] == BaseUri + ApplicationConstants.LoginPagePath)), Times.Once);
    }

    [Fact]
    public async Task LoginPage_WithoutSession_RunsTheActivity()
    {
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);

        Assert.True(await RunAsync(CreateGate(ApplicationConstants.LoginPagePath)));
    }

    [Fact]
    public async Task ProtectedPage_WithAValidSession_RunsTheActivity()
    {
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);

        Assert.True(await RunAsync(CreateGate(ApplicationConstants.HomePagePath)));
    }

    [Fact]
    public async Task OpeningTheCircuit_CapturesTheConnectionsSessionCookie()
    {
        var http = new DefaultHttpContext();
        http.Request.Headers.Cookie = $"{ApplicationConstants.SessionCookieName}=abc";
        _httpContextAccessor.Setup(a => a.HttpContext).Returns(http);

        await CreateGate(ApplicationConstants.HomePagePath).OnCircuitOpenedAsync(null!, CancellationToken.None);

        Assert.Equal("abc", _sessionContext.SessionId);
    }

    [Fact]
    public async Task OpeningTheCircuit_WithoutHttpContext_LeavesItWithoutSession()
    {
        await CreateGate(ApplicationConstants.HomePagePath).OnCircuitOpenedAsync(null!, CancellationToken.None);

        Assert.Null(_sessionContext.SessionId);
    }

    sealed class FixedNavigationManager : NavigationManager
    {
        public FixedNavigationManager(string baseUri, string page) => Initialize(baseUri, baseUri + page);
    }
}
```

`Tests/Ui/AppRedirectTests.cs`:

```csharp
using System.Net;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace Askyl.Dsm.WebHosting.Tests.Ui;

/// <summary>
/// The first access check, in HTTP before any circuit: a protected page without a valid session sends the browser to
/// the login page. DSM's validation itself is tested in DsmSessionTests; here a valid SID is pre-cached.
/// </summary>
public class AppRedirectTests(ApplicationHostFactory factory) : IClassFixture<ApplicationHostFactory>
{
    static readonly string Home = $"{ApplicationConstants.ApplicationUrlSubPath}/";
    static readonly string Login = $"{ApplicationConstants.ApplicationUrlSubPath}/{ApplicationConstants.LoginPagePath}";

    async Task<HttpResponseMessage> GetAsync(string url, string? sessionId)
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, url);

        if (sessionId is not null)
        {
            request.Headers.Add(HeaderNames.Cookie, $"{ApplicationConstants.SessionCookieName}={sessionId}");
        }

        return await client.SendAsync(request);
    }

    [Fact]
    public async Task ProtectedPage_WithoutCookie_RedirectsToLogin()
    {
        using var response = await GetAsync(Home, null);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.EndsWith($"/{ApplicationConstants.LoginPagePath}", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task ProtectedPage_WithAnUnknownIdentifier_RedirectsToLogin()
    {
        using var response = await GetAsync(Home, "ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    [Fact]
    public async Task ProtectedPage_WithAValidSession_IsServed()
    {
        var store = factory.Services.GetRequiredService<SessionStore>();
        var sessionId = store.Redeem(store.IssueTicket(new("sid-app", "admin", null, null, null), null))!.SessionId;
        factory.Services.GetRequiredService<IMemoryCache>().Set(ApplicationConstants.SessionValidationCacheKeyPrefix + "sid-app", true);

        using var response = await GetAsync(Home, sessionId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task LoginPage_WithoutCookie_IsServed()
    {
        using var response = await GetAsync(Login, null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
```

In `Tests/Ui/Services/AuthenticationNavigationGuardTests.cs` add:

```csharp
    [Fact]
    public async Task OnNavigateAsync_AnyException_SendsToLogin()
    {
        // On the server the check can fail in ways an HTTP client never saw; uncaught, Blazor would render the page
        _authService.Setup(a => a.IsAuthenticatedAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException());

        await _guard.OnNavigateAsync(CreateNavigationContext(""));

        Assert.EndsWith("/login", _navigation.Uri);
    }
```

Run the build: FAIL (`CircuitActivityGate` missing).

- [ ] **Step 4: Implement the gate, the guard, the host page**

`Ui/Authorization/CircuitActivityGate.cs`:

```csharp
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.UI;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.JSInterop;

namespace Askyl.Dsm.WebHosting.Ui.Authorization;

/// <summary>
/// A circuit's entry point. When it opens, copies the browser's session cookies from the connection, which is valid
/// then and only then; on every inbound activity (first render, browser event, JS call, navigation), refuses any page
/// but the public ones without a session DSM still confirms, as [AuthorizeSession] refused every request. A refusal
/// tears the circuit down: fail closed.
/// </summary>
public sealed class CircuitActivityGate(
    SessionContext sessionContext,
    IDsmSession dsmSession,
    NavigationManager navigation,
    IJSRuntime jsRuntime,
    IHttpContextAccessor httpContextAccessor,
    ILogger<ILogDsmSession> logger) : CircuitHandler
{
    /// <inheritdoc/>
    public override Task OnCircuitOpenedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        // Called before the first render reaches the inbound activity handler (CircuitHost.UpdateRootComponents)
        if (httpContextAccessor.HttpContext is { } context)
        {
            sessionContext.Capture(context);
        }
        else
        {
            logger.CircuitOpenedWithoutHttpContext();
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public override Func<CircuitInboundActivityContext, Task> CreateInboundActivityHandler(Func<CircuitInboundActivityContext, Task> next)
        => async activity =>
        {
            if (PageAccess.IsPublic(navigation) || await dsmSession.ValidateSessionAsync())
            {
                await next(activity);
                return;
            }

            logger.CircuitActivityRefused(sessionContext.ClientAddress);

            // Not awaited: the browser's answer would be one more inbound activity, refused in turn. Sent before the
            // exception tears the circuit down, so the browser leaves for the login page instead of an error bar
            _ = jsRuntime.InvokeVoidAsync(JsFunctions.LocationReplace, navigation.ToAbsoluteUri(ApplicationConstants.LoginPagePath).ToString()).AsTask();

            throw new UnauthorizedAccessException("The circuit has no valid DSM session.");
        };
}
```

In `Ui/Program.cs`, after the `DsmHttpsEndpoint` registration: `builder.Services.AddScoped<CircuitHandler, CircuitActivityGate>();`
(with `using Microsoft.AspNetCore.Components.Server.Circuits;` and `using Askyl.Dsm.WebHosting.Ui.Authorization;`).

In `Ui/Services/AuthenticationNavigationGuard.cs`: the login check becomes
`if (PageAccess.IsPublic(context.Path)) { return; }` (drop the local `path` and the string comparison), and:

```csharp
    // Denies on any failure: uncaught, it reads as a cancelled navigation and Blazor renders the page anyway
    private async Task<bool> IsSignedInAsync()
    {
        try
        {
            var result = await authService.IsAuthenticatedAsync();
            return result.Success && result.Value == true;
        }
        catch (Exception)
        {
            return false;
        }
    }
```

In `Ui/Components/App.razor`: add `@using Askyl.Dsm.WebHosting.Ui.Authorization`,
`@inject IAuthenticationService AuthService`, `@inject NavigationManager Navigation`, and in `@code`:

```csharp
    // The first check, in HTTP before any circuit: where the session check can still remove a dead session
    protected override async Task OnInitializedAsync()
    {
        if (!PageAccess.IsPublic(Navigation) && (await AuthService.IsAuthenticatedAsync()).Value != true)
        {
            Navigation.NavigateTo(ApplicationConstants.LoginPagePath);
        }
    }
```

If `ProtectedPage_WithoutCookie_RedirectsToLogin` then reports a 200 instead of a redirect (navigation during static
rendering not turned into a redirect), replace the `NavigateTo` with
`HttpContext!.Response.Redirect(Navigation.ToAbsoluteUri(ApplicationConstants.LoginPagePath).ToString());` and add
`[CascadingParameter] private HttpContext? HttpContext { get; set; }` — the test decides, not an assumption.

- [ ] **Step 5: Run, prove, Verification Gate, commit**

Prove `ProtectedPage_WithoutSession_NeverRunsTheActivity_AndSendsTheBrowserToLogin` by replacing the condition with
`true`; prove `OnNavigateAsync_AnyException_SendsToLogin` by restoring `catch (Exception exception) when (exception.IsNoAnswer)`;
prove `ProtectedPage_WithoutCookie_RedirectsToLogin` by deleting `OnInitializedAsync`.

```bash
git add -A src
git commit -m "feat: guard every circuit activity with the DSM session" -m "Three checks share one answer: the host page redirects without a
session, the router guard checks each destination and now denies on
any failure, and a circuit handler refuses every inbound activity
outside the login page, sending the browser there."
```

---

### Task 6: Culture per circuit

**Files:**

- Create: `Ui/Services/CircuitCulture.cs`, `Tests/Ui/Services/CircuitCultureTests.cs`
- Modify: `Ui/Authorization/CircuitActivityGate.cs`, `Ui/Components/App.razor`, `Ui/Components/Pages/Login.razor`,
  `Ui/Components/Pages/Home.razor`, `Ui/Program.cs`, `Logging/Client/ClientLoggingExtensions.cs`,
  `Constants/Logging/LogEventIds.cs`, `Tests/Ui/Authorization/CircuitActivityGateTests.cs`,
  `Tests/Ui/ComponentRenderingTests.cs`
- Delete: `Ui/Services/CircuitCultureManager.cs`, `Data/Contracts/ICultureManager.cs` (after
  `grep -rn "ICultureManager" --include='*.cs' --include='*.razor' src | grep -v '/obj/'` shows no other use)

**Interfaces:**

- Consumes: `SessionContext`, `SessionStore` (Tasks 2–3), `IGlobalizationSettings`, `DsmLanguageToCultureConverter`,
  `PhpFormatToDotNetConverter`.
- Produces: `CircuitCulture(SessionContext, SessionStore, IGlobalizationSettings, ILogger<ILogCultureManager>)` (Scoped)
  with `CultureInfo Current`.

- [ ] **Step 1: Write the failing tests**

`Tests/Ui/Services/CircuitCultureTests.cs`:

```csharp
using System.Globalization;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

public sealed class CircuitCultureTests : IDisposable
{
    static readonly CultureInfo[] Supported = [CultureInfo.GetCultureInfo("en-US"), CultureInfo.GetCultureInfo("fr-FR")];

    readonly MemoryCache _cache = new(new MemoryCacheOptions());
    readonly SessionStore _store;

    public CircuitCultureTests() => _store = new(_cache, TimeProvider.System);

    public void Dispose() => _cache.Dispose();

    CircuitCulture Create(SessionEntry? entry, string? systemCulture, string? acceptLanguage)
    {
        var http = new DefaultHttpContext();

        if (entry is not null)
        {
            http.Request.Headers.Cookie = $"{ApplicationConstants.SessionCookieName}={_store.Redeem(_store.IssueTicket(entry, null))!.SessionId}";
        }

        if (acceptLanguage is not null)
        {
            http.Request.Headers.AcceptLanguage = acceptLanguage;
        }

        var context = new SessionContext();
        context.Capture(http);
        var settings = Mock.Of<IGlobalizationSettings>(s => s.SupportedCultures == Supported && s.SystemCulture == systemCulture);

        return new(context, _store, settings, Mock.Of<ILogger<ILogCultureManager>>());
    }

    [Fact]
    public void SignedIn_UsesTheDsmUsersLanguage_OverTheSystemsAndTheBrowsers()
        => Assert.Equal("en-US", Create(new("sid", "admin", "enu", null, null), "fr-FR", "fr-FR").Current.Name);

    [Fact]
    public void SignedIn_WithALanguageTheUiLacks_FallsBackToTheSystems()
        => Assert.Equal("fr-FR", Create(new("sid", "admin", "ger", null, null), "fr-FR", null).Current.Name);

    [Fact]
    public void SignedIn_AppliesDsmsDateAndTimeFormats_ToBothPatterns()
    {
        var format = Create(new("sid", "admin", "enu", "Y-m-d", "H:i"), null, null).Current.DateTimeFormat;

        Assert.Equal("yyyy-MM-dd", format.ShortDatePattern);
        Assert.Equal("yyyy-MM-dd", format.LongDatePattern);
        Assert.Equal("HH:mm", format.ShortTimePattern);
        Assert.Equal("HH:mm", format.LongTimePattern);
    }

    [Fact]
    public void SignedIn_Formats_NeverChangeTheSharedCulture()
    {
        var shared = CultureInfo.GetCultureInfo("en-US").DateTimeFormat.ShortDatePattern;

        _ = Create(new("sid", "admin", "enu", "Y-m-d", null), null, null).Current;

        Assert.Equal(shared, CultureInfo.GetCultureInfo("en-US").DateTimeFormat.ShortDatePattern);
    }

    [Fact]
    public void SignedOut_UsesDsmsSystemLanguage()
        => Assert.Equal("fr-FR", Create(null, "fr-FR", "en-US").Current.Name);

    [Fact]
    public void SignedOut_WithoutSystemLanguage_MatchesTheBrowsersFirstLanguage_ToASupportedCulture()
        => Assert.Equal("fr-FR", Create(null, null, "fr-CH,fr;q=0.9,en;q=0.8").Current.Name);

    [Fact]
    public void SignedOut_WithAnUnsupportedBrowserLanguage_UsesItsNeutralCulture()
        => Assert.Equal("de", Create(null, null, "de-DE").Current.Name);

    [Fact]
    public void Current_IsResolvedOnce()
    {
        var culture = Create(null, "fr-FR", null);

        Assert.Same(culture.Current, culture.Current);
    }
}
```

(Checked on 2026-12-17: `DsmLanguageCodes` maps `enu` to `en-US` and `ger` to `de-DE`; `PhpFormatToDotNetConverterTests`
pins `Y-m-d` to `yyyy-MM-dd` and `H:i` to `HH:mm`.)

In `CircuitActivityGateTests`, replace `CreateGate` (the gate gains its culture, Step 3) and add the test below it:

```csharp
    CircuitActivityGate CreateGate(string page, string? culture = null)
    {
        var settings = Mock.Of<IGlobalizationSettings>(s => s.SupportedCultures == new[] { CultureInfo.GetCultureInfo("en-US"), CultureInfo.GetCultureInfo("fr-FR") } && s.SystemCulture == culture);
        var store = new SessionStore(new MemoryCache(new MemoryCacheOptions()), TimeProvider.System);
        var circuitCulture = new CircuitCulture(_sessionContext, store, settings, Mock.Of<ILogger<ILogCultureManager>>());

        return new(_sessionContext, circuitCulture, _dsmSession.Object, new FixedNavigationManager(BaseUri, page), _jsRuntime.Object, _httpContextAccessor.Object, Mock.Of<ILogger<ILogDsmSession>>());
    }
```

(add `using System.Globalization;`, `using Askyl.Dsm.WebHosting.Ui.Services;` and
`using Microsoft.Extensions.Caching.Memory;`)

```csharp
    [Fact]
    public async Task EveryActivity_RunsInTheCircuitsCulture_WithoutTouchingTheProcessDefault()
    {
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var processDefault = CultureInfo.DefaultThreadCurrentUICulture;
        string? seen = null;
        var gate = CreateGate(ApplicationConstants.HomePagePath, culture: "fr-FR");

        await gate.CreateInboundActivityHandler(_ => { seen = CultureInfo.CurrentUICulture.Name; return Task.CompletedTask; })(null!);

        Assert.Equal("fr-FR", seen);
        Assert.Equal(processDefault, CultureInfo.DefaultThreadCurrentUICulture);
    }
```

Run the build: FAIL.

- [ ] **Step 2: Implement `CircuitCulture`**

```csharp
using System.Globalization;
using Askyl.Dsm.WebHosting.Constants.Globalization;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Tools.Converters;
using Askyl.Dsm.WebHosting.Ui.Sessions;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// The culture one circuit or request renders in, resolved once: the DSM user's language and formats, then DSM's
/// system language, then the browser's first language. A change of language reloads the page, hence a new circuit.
/// </summary>
public sealed class CircuitCulture(SessionContext sessionContext, SessionStore store, IGlobalizationSettings settings, ILogger<ILogCultureManager> logger)
{
    static readonly CultureInfo[] NeutralCultures = CultureInfo.GetCultures(CultureTypes.NeutralCultures);

    CultureInfo? _current;

    /// <summary>
    /// This scope's culture; never the process-wide default, which every administrator shares.
    /// </summary>
    public CultureInfo Current => _current ??= Resolve();

    CultureInfo Resolve()
    {
        var entry = store.Find(sessionContext.SessionId);
        var culture = ResolveUserCulture(entry?.UserLanguage) ?? FindSupported(settings.SystemCulture) ?? ResolveBrowserCulture() ?? GlobalizationConstants.DefaultCultureInfo;

        return entry is null ? culture : WithDsmFormats(culture, entry);
    }

    CultureInfo? ResolveUserCulture(string? dsmLanguage)
    {
        var name = DsmLanguageToCultureConverter.Convert(dsmLanguage);

        if (name is null)
        {
            return null;
        }

        var match = FindSupported(name);

        if (match is null)
        {
            logger.UserCultureUnsupported(name, FindSupported(settings.SystemCulture)?.Name ?? GlobalizationConstants.DefaultCultureInfo.Name);
        }

        return match;
    }

    // The first tag's language subtag: "fr-CH" is French, matched to the supported "fr-FR", else the neutral "fr"
    CultureInfo? ResolveBrowserCulture()
    {
        var language = sessionContext.AcceptLanguage?.Split(',')[0].Split(';')[0].Split('-')[0].Trim();

        if (String.IsNullOrEmpty(language))
        {
            return null;
        }

        return FindSupported(language)
            ?? NeutralCultures.FirstOrDefault(c => String.Equals(c.TwoLetterISOLanguageName, language, StringComparison.OrdinalIgnoreCase));
    }

    CultureInfo? FindSupported(string? name)
    {
        if (String.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var language = name.Split('-')[0];

        return settings.SupportedCultures.FirstOrDefault(c => String.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? settings.SupportedCultures.FirstOrDefault(c => String.Equals(c.TwoLetterISOLanguageName, language, StringComparison.OrdinalIgnoreCase));
    }

    // DSM has one date and one time format: both patterns take each, on a clone, never on the shared CultureInfo
    CultureInfo WithDsmFormats(CultureInfo culture, SessionEntry entry)
    {
        var dateFormat = PhpFormatToDotNetConverter.Convert(entry.UserDateFormat);
        var timeFormat = PhpFormatToDotNetConverter.Convert(entry.UserTimeFormat);

        if (String.IsNullOrWhiteSpace(dateFormat) && String.IsNullOrWhiteSpace(timeFormat))
        {
            return culture;
        }

        var clone = (CultureInfo)culture.Clone();

        if (!String.IsNullOrWhiteSpace(dateFormat))
        {
            clone.DateTimeFormat.ShortDatePattern = dateFormat;
            clone.DateTimeFormat.LongDatePattern = dateFormat;
        }

        if (!String.IsNullOrWhiteSpace(timeFormat))
        {
            clone.DateTimeFormat.ShortTimePattern = timeFormat;
            clone.DateTimeFormat.LongTimePattern = timeFormat;
        }

        return clone;
    }
}
```

(The old manager caught `FormatException`/`NotSupportedException` on the pattern setters; .NET accepts any non-null
string there, so the catches and `InvalidDateFormatIgnored`/`InvalidTimeFormatIgnored` go. If the build of the
arbitrary-format case proves otherwise, restore the catches with those two log methods.)

- [ ] **Step 3: Apply it, and remove the old manager**

In `CircuitActivityGate`: add the parameter `CircuitCulture circuitCulture` in second position (after
`SessionContext sessionContext`), `using System.Globalization;` and `using Askyl.Dsm.WebHosting.Ui.Services;`, and
begin the handler with:

```csharp
            // The circuit's own culture for everything this activity runs, renders and starts (timers included, through
            // the execution context); never the process default, which every administrator shares
            CultureInfo.CurrentCulture = circuitCulture.Current;
            CultureInfo.CurrentUICulture = circuitCulture.Current;
```

In `Ui/Program.cs`: replace `builder.Services.AddScoped<ICultureManager, CircuitCultureManager>();` with
`builder.Services.AddScoped<CircuitCulture>();`. In `App.razor`: `@inject CircuitCulture Culture`; `<html lang="@Culture.Current.Name" dir="@Culture.Current.GetTextDirection()">`;
delete `ResolvedCulture`, `ResolveCulture`, `NeutralCultures`, and the `IHttpContextAccessor`/`IGlobalizationSettings`
injections if nothing else uses them. In `Login.razor` and `Home.razor`: delete `@inject ICultureManager …` and the
`CultureManager.ResetToSystem();` line. In `ComponentRenderingTests`: delete
`_ctx.Services.AddSingleton(Mock.Of<ICultureManager>());`. Delete `CircuitCultureManager.cs` and `ICultureManager.cs`.

In `ClientLoggingExtensions.cs`, keep `UserCultureUnsupported` (7600006); delete `CultureResolvedFromLogin` (7600001),
`CultureApplied` (7600002), `CultureResetToSystem` (7600003), `InvalidDateFormatIgnored` (7600004),
`InvalidTimeFormatIgnored` (7600005), `HtmlLangAndDirUpdateFailed` (7600007); set `CultureManagerLast = 7600006`.

- [ ] **Step 4: Verification Gate; prove; commit**

Prove `EveryActivity_RunsInTheCircuitsCulture_WithoutTouchingTheProcessDefault` by deleting the two assignments;
prove `SignedIn_Formats_NeverChangeTheSharedCulture` by setting the patterns on `culture` instead of `clone` (the
setter throws on the read-only shared culture: the test fails).

```bash
git add -A src
git commit -m "feat: resolve the culture per circuit" -m "Each circuit renders in its own culture, resolved once from the DSM
user's language and formats, DSM's system language or the browser's;
the process-wide default no longer switches every administrator."
```

---

### Task 7: Streamed logs, the re-check throttle, a translated reconnect modal

**Files:**

- Create: `Ui/wwwroot/js/files.js`, `Ui/Services/DiagnosticRecheck.cs`, `Tests/Ui/Services/DiagnosticRecheckTests.cs`,
  `Ui/Components/Layout/ReconnectModal.razor`, `Ui/Components/Layout/ReconnectModal.razor.css`,
  `Ui/Components/Layout/ReconnectModal.razor.js`
- Modify: `Ui/Components/Pages/Home.razor`, `Ui/Components/Pages/Login.razor`, `Ui/Components/Layout/MainLayout.razor`,
  `Ui/Components/App.razor`, `Ui/Program.cs`, `Constants/UI/JsFunctions.cs`, `Constants/Application/LogConstants.cs`,
  `Globalization/LocalizationKeys.cs`, `Globalization/Resources/SharedResource.resx`,
  `Globalization/Resources/SharedResource.fr-FR.resx`, `Logging/Server/DsmApi/DsmConnectionDiagnosticLoggingExtensions.cs`,
  `Constants/Logging/LogEventIds.cs`, `Tests/Ui/ComponentRenderingTests.cs`

**Interfaces:**

- Consumes: `ILogDownloadService.CreateLogZipStreamAsync`, `SessionContext.ClientAddress`, the keyed limiter
  `ApplicationConstants.RateLimitPolicyDiagnostic` (Task 3).
- Produces: `DiagnosticRecheck` (Scoped) with `Task<DsmConnectionReportResult> RecheckAsync(CancellationToken cancellationToken = default)`;
  `JsFunctions.SaveStream = "adwhFiles.save"`; `LogConstants.ArchiveFileNameFormat`; `LK.Reconnect.*`.

- [ ] **Step 1: The re-check throttle (test first)**

`Tests/Ui/Services/DiagnosticRecheckTests.cs`:

```csharp
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Diagnostics;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.Extensions.Logging;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

public class DiagnosticRecheckTests
{
    [Fact]
    public async Task RecheckAsync_RefusesTheSixthFromOneAddress_WithoutRunningTheChecks()
    {
        var diagnostic = new Mock<IDsmConnectionDiagnosticService>();
        diagnostic.Setup(d => d.RecheckAsync(It.IsAny<CancellationToken>())).ReturnsAsync(DsmConnectionReportResult.CreateFailure("down"));
        using var limiter = LoginRateLimitPolicy.CreateLimiter();
        var recheck = new DiagnosticRecheck(diagnostic.Object, new SessionContext(), limiter, Mock.Of<ILogger<ILogDsmConnectionDiagnosticService>>(), Mock.Of<ILocalizer>());

        for (var i = 0; i < ApplicationConstants.LoginRateLimitPermitLimit; i++)
        {
            await recheck.RecheckAsync();
        }

        var refused = await recheck.RecheckAsync();

        Assert.False(refused.Success);
        diagnostic.Verify(d => d.RecheckAsync(It.IsAny<CancellationToken>()), Times.Exactly(ApplicationConstants.LoginRateLimitPermitLimit));
    }
}
```

`Ui/Services/DiagnosticRecheck.cs`:

```csharp
using System.Threading.RateLimiting;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Ui.Sessions;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// The login page's DSM re-check, throttled per client address in its own bucket, as its route was: anyone can reach
/// the login page, and each re-check opens connections to DSM.
/// </summary>
public sealed class DiagnosticRecheck(
    IDsmConnectionDiagnosticService diagnosticService,
    SessionContext sessionContext,
    [FromKeyedServices(ApplicationConstants.RateLimitPolicyDiagnostic)] PartitionedRateLimiter<string> limiter,
    ILogger<ILogDsmConnectionDiagnosticService> logger,
    ILocalizer localizer)
{
    /// <summary>
    /// Re-checks the connection, unless this client address re-checked too often; a refusal keeps any earlier report.
    /// </summary>
    public async Task<DsmConnectionReportResult> RecheckAsync(CancellationToken cancellationToken = default)
    {
        using var lease = limiter.AttemptAcquire(sessionContext.ClientAddress);

        if (!lease.IsAcquired)
        {
            logger.DiagnosticRecheckThrottled(sessionContext.ClientAddress);
            return DsmConnectionReportResult.CreateFailure(localizer[LK.Error.RateLimitExceeded]);
        }

        return await diagnosticService.RecheckAsync(cancellationToken);
    }
}
```

Log method in `Logging/Server/DsmApi/DsmConnectionDiagnosticLoggingExtensions.cs` (next id in its range, `3100006`),
with its `<summary>`:
`[LoggerMessage(EventId = 3100006, Level = LogLevel.Warning, Message = "DSM re-check throttled for client {ClientAddress}")]`
and `DsmConnectionDiagnosticLast = 3100006`. Register `builder.Services.AddScoped<DiagnosticRecheck>();`. In
`Login.razor`, `@inject DiagnosticRecheck diagnosticRecheck` and replace both `diagnosticService.RecheckAsync()` calls
with `diagnosticRecheck.RecheckAsync()` (the `GetReportAsync()` calls stay). In `ComponentRenderingTests`, register
`DiagnosticRecheck` with the mocked diagnostic service, a fresh `SessionContext`, `LoginRateLimitPolicy.CreateLimiter()`
and mocks. Prove the test by deleting the `if (!lease.IsAcquired)` block.

- [ ] **Step 2: The streamed log download**

`JsFunctions.cs`: `public const string SaveStream = "adwhFiles.save";` with a `<summary>` ("Saves a streamed file under
a name (files.js)."). In `Constants/Application/LogConstants.cs`, after `ZipFileExtension`, add:

```csharp
    /// <summary>
    /// The log archive's file name, formatted with the local time of the download.
    /// </summary>
    public const string ArchiveFileNameFormat = "adwh-logs-{0:yyyy-MM-dd_HHmmss}" + ZipFileExtension;
```

`Ui/wwwroot/js/files.js`:

```text
// Saves a file the circuit streams: the log archive, which used to be an HTTP download
window.adwhFiles = {
    save: async (fileName, streamReference) => {
        const url = URL.createObjectURL(new Blob([await streamReference.arrayBuffer()]));
        const link = document.createElement('a');
        link.href = url;
        link.download = fileName;
        link.click();
        URL.revokeObjectURL(url);
    }
};
```

Add `<script src="@Assets["js/files.js"]"></script>` to `App.razor` next to `session.js`. In `Home.razor`: inject
`ILogDownloadService LogDownloadService` and `IJSRuntime JSRuntime`, add `@using System.Globalization` and
`@using Askyl.Dsm.WebHosting.Constants.UI`, and replace `DownloadLogs`:

```csharp
    private async Task DownloadLogs()
    {
        try
        {
            // Through the circuit, past the same session check as every other action
            using var archive = new DotNetStreamReference(await LogDownloadService.CreateLogZipStreamAsync());
            await JSRuntime.InvokeVoidAsync(JsFunctions.SaveStream, String.Format(CultureInfo.InvariantCulture, LogConstants.ArchiveFileNameFormat, DateTime.Now), archive);
        }
        catch (Exception ex)
        {
            await ShowSafeErrorToast(ex.Message);
        }
    }
```

Test in `ComponentRenderingTests` (register `Mock<ILogDownloadService>` returning `new MemoryStream([1, 2, 3])`):

```csharp
    [Fact]
    public void Home_DownloadLogs_SendsTheArchiveToTheBrowser()
    {
        var cut = _ctx.Render<Home>();
        cut.WaitForAssertion(() => Assert.Contains(SiteName, cut.Markup, StringComparison.Ordinal));

        cut.FindAll("fluent-button").First(b => b.TextContent.Contains(_localizer[LK.Home.DownloadLogsButton], StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => Assert.Contains(_ctx.JSInterop.Invocations, i => i.Identifier == JsFunctions.SaveStream && ((string)i.Arguments[0]!).StartsWith("adwh-logs-", StringComparison.Ordinal)));
    }
```

Prove it by emptying `DownloadLogs`.

- [ ] **Step 3: The translated reconnect modal**

Copy the three files of the .NET 10 template verbatim from
`https://raw.githubusercontent.com/dotnet/aspnetcore/release/10.0/src/ProjectTemplates/Web.ProjectTemplates/content/BlazorWeb-CSharp/BlazorWebCSharp.1/Components/Layout/`
(`ReconnectModal.razor`, `.razor.css`, `.razor.js`) into `Ui/Components/Layout/`; keep the `.css` and `.js` verbatim
(the `.js` already reloads on `rejected`); in the `.razor`, drop the template's `@*#if … ##endif*@` block, keep
`<script type="module" src="@Assets["Components/Layout/ReconnectModal.razor.js"]"></script>`, add
`@inject ILocalizer localizer` and `@using Askyl.Dsm.WebHosting.Globalization`, and replace each English text with its
key:

| Template text | Key | English | French |
|---|---|---|---|
| Rejoining the server... | `Reconnect_Rejoining` | Rejoining the server... | Reconnexion au serveur... |
| Rejoin failed... trying again in | `Reconnect_RetryPrefix` | Rejoin failed... trying again in | Échec de la reconnexion... nouvel essai dans |
| seconds. | `Reconnect_RetrySuffix` | seconds. | secondes. |
| Failed to rejoin. | `Reconnect_Failed` | Failed to rejoin. | Échec de la reconnexion. |
| Please retry or reload the page. | `Reconnect_RetryOrReload` | Please retry or reload the page. | Réessayez ou rechargez la page. |
| Retry | `Reconnect_Retry` | Retry | Réessayer |
| The session has been paused by the server. | `Reconnect_Paused` | The session has been paused by the server. | Le serveur a mis la session en pause. |
| Failed to resume the session. | `Reconnect_ResumeFailed` | Failed to resume the session. | Impossible de reprendre la session. |
| Resume | `Reconnect_Resume` | Resume | Reprendre |

Add a `Reconnect` class to `LocalizationKeys.cs` with one `const` per key (`Rejoining = "Reconnect_Rejoining"`, …),
and each key with its value to `SharedResource.resx` and `SharedResource.fr-FR.resx`. In `MainLayout.razor`, add
`<ReconnectModal />` after the `blazor-error-ui` block. `ResourceCompletenessTests` guards the keys; check visually on
the vDSM (Task 10).

- [ ] **Step 4: Verification Gate; commit**

```bash
git add -A src
git commit -m "feat: stream the log archive, throttle the re-check, translate reconnection" -m "The log archive reaches the browser through the circuit, past the same
session check; the login page's DSM re-check keeps its per-address
limit; the reconnect modal speaks the UI's language."
```

---

### Task 8: Remove the Web API, MVC and the ASP.NET session

**Files:**

- Delete: `Ui/Controllers/*.cs` (7), `Ui/Authorization/AuthorizeSessionAttribute.cs`, `Constants/WebApi/*.cs` (7),
  `Tests/Ui/Authorization/AuthorizeSessionAttributeTests.cs`
- Modify: `Ui/Program.cs`, `Constants/Application/ApplicationConstants.cs`, `Constants/Globalization/GlobalizationConstants.cs`,
  `Data/Contracts/IGlobalizationSettings.cs`, `Ui/Infrastructure/GlobalizationSettings.cs`, `Ui/Infrastructure/LoginRateLimitPolicy.cs`,
  `Logging/Client/ClientLoggingExtensions.cs` and `Constants/Logging/LogEventIds.cs` (region comments),
  `Tests/Ui/Services/AuthenticationServiceTests.cs`, `Tests/Globalization/GlobalizationSettingsTests.cs`,
  `Tests/Ui/Infrastructure/LoginRateLimitPolicyTests.cs`

- [ ] **Step 1: Delete the API and its filter**

```bash
cd src
git rm -q Askyl.Dsm.WebHosting.Ui/Controllers/*.cs Askyl.Dsm.WebHosting.Ui/Authorization/AuthorizeSessionAttribute.cs \
  Askyl.Dsm.WebHosting.Constants/WebApi/*.cs Askyl.Dsm.WebHosting.Tests/Ui/Authorization/AuthorizeSessionAttributeTests.cs
grep -rn "WebApi\|Routes\.\|AuthorizeSession\|/api/" --include='*.cs' --include='*.razor' . | grep -v '/obj/\|/bin/'
```

Expected after the edits below: the grep prints nothing (check that it can match: before deleting, it lists the
controllers).

- [ ] **Step 2: The host**

In `Ui/Program.cs` delete: `builder.Services.AddDistributedMemoryCache();` and its comment, the `AddSession(…)` block,
`builder.Services.AddControllers();`, the `AddRateLimiter(…)` block, `app.UseRateLimiter();` with its comment,
`app.UseSession();` with its comment, `app.MapControllers();`. Update the `ForwardedHeadersOptions` comment's mention
of "the login rate limiter" to "the login throttle, keyed by client address".

- [ ] **Step 3: Dead constants, settings, policy**

For each name, `grep -rn "<Name>" --include='*.cs' --include='*.razor' src | grep -v '/obj/'` must show only its
declaration (and tests being deleted) before it goes:

- `ApplicationConstants`: `HttpClientName`, `SiteOperationHttpClientName`, `HttpClientTimeoutSeconds`,
  `SiteOperationTimeoutSeconds`, `DsmSessionKey`, `DsmUsernameKey`, `SessionBindingKey`, `SessionBindingCookieName`,
  `SessionBindingTokenBytes`, `DsmHttpsPortEnvironmentVariable`.
- `GlobalizationConstants`: `SupportedCulturesEnvironmentVariable`, `SystemCultureEnvironmentVariable`.
- `IGlobalizationSettings.SupportedCultureNamesJson` and its implementation; in `GlobalizationSettingsTests`, the
  tests of that property.
- `LoginRateLimitPolicy.Partition(HttpContext)` (no middleware uses it now) and its two tests in
  `LoginRateLimitPolicyTests`; keep `ResolvePartitionKey` and `CreateLimiter`.
- `AuthenticationServiceTests.LoginBudget_AndAFullDiagnostic_FitInsideTheBrowsersWait`: it compared the login budget
  with the browser's HTTP timeout, which no longer exists.

In `LogEventIds.cs`, rename the region `Client-side (WASM)` to `UI` and its comment; ids unchanged.

- [ ] **Step 4: Verification Gate; commit**

```bash
git add -A src
git commit -m "refactor: remove the Web API, MVC and the ASP.NET session" -m "No controller remains: the components call the services in their
circuit. Gone with them: the session filter, the ASP.NET session and
its binding cookie, the rate-limiter middleware and the routes."
```

---

### Task 9: Documentation and version

**Files:**

- Modify: `docs/ai/technical-architecture.md`, `docs/ai/open-technical-items.md`, `README.md` (roadmap line),
  `src/Directory.Build.props` and `src/spk-project/INFO` (through the script), the wiki pages in `.local/wiki`
  (first visit, language, reconnection, Known Limitations), `AGENTS.md` §2 and §11 (**only after the maintainer
  approves the diff**)

- [ ] **Step 1: Version**

Run: `./src/scripts/update-version.sh 0.8.7`. Expected: `Directory.Build.props` and `INFO` at 0.8.7.

- [ ] **Step 2: Architecture documents**

`technical-architecture.md`: rewrite *UI Architecture* (Interactive Server, one project, WebSockets only, components
calling services), replace the authentication section with the session design (cookie, store, ticket, rotation, the
three checks, culture per circuit), drop every mention of `Ui.Client`, the HTTP proxies, `[AuthorizeSession]`,
`ADWH.Binding` and the controllers. `open-technical-items.md`: close what the migration resolves (the stale webcil
class, the first-visit download), add what it leaves open (long polling refused by design; repeat visits unmeasured
on a self-signed certificate). `README.md`: tick the roadmap line on Blazor Server.

- [ ] **Step 3: AGENTS.md — ask first**

Prepare the diff of §2 (the "Dual service implementations" bullet becomes one implementation; the DSM chain starts
at the component; `[AuthorizeSession]` becomes the three checks) and §11 (Interactive Server). Show it to the
maintainer; commit only once approved.

- [ ] **Step 4: Wiki**

In `.local/wiki`: update the pages describing the first visit's download, the language rules and what a restart
shows; update Known Limitations. Lint from the repository root with `markdownlint <file-path>`; run
`grep -Ecf .git/forbidden-patterns` on every page touched. The wiki is pushed only with the maintainer's go.

- [ ] **Step 5: Lint, check, commit**

`markdownlint` on every changed `.md`; `grep -Ecf .git/forbidden-patterns` on them (0, with the positive control).

```bash
git add README.md docs/ai src/Directory.Build.props src/spk-project/INFO
git commit -m "docs: the admin UI runs as Interactive Server (0.8.7)" -m "Architecture, open items and roadmap follow the migration; version
0.8.7, since the shipped package changes."
```

---

### Task 10: vDSM acceptance, measurements, independent review

**Files:**

- Modify (local, gitignored): `.local/tools/accept.mjs` (log download through a blob, the language scenario),
  `.local/tools/measure.mjs` if a scenario needs it

- [ ] **Step 1: Keep the running build's logs, then install**

Download the installed build's log archive into a new empty folder under `logs-review/` (the `logs` scenario of
`accept.mjs` on the build still installed), then `./src/scripts/build-spk.sh`, push and install with
`.local/tools/vscp.sh` and `.local/tools/install.sh`. Expected: `final-state.sh` shows 0.8.7 running.

- [ ] **Step 2: Acceptance scenarios**

`.local/tools/app-account.sh`, then with `accept.mjs`/`measure.mjs`: `signin` (sign-in and sign-out); `logs` adapted
to the streamed download (`Browser.setDownloadBehavior` into the folder, check the zip opens); `gate` (control
included); two browsers with `--accept-lang=fr-FR` and `--accept-lang=en-US` open at the same time, each keeping its
language; a DSM user set to English signing in from a French browser gets English; `site-add`, `site-edit`,
`site-start`, `site-stop`, `site-delete`; `aspnet-cycle`; `restart` and `UPGRADE=1 restart` (the translated modal
shows, then the login page); `frozen-dsm`; `spinners` (the overlay's "still working" text in the circuit's language).
Each scenario's expected outcome is the one the 0.8.6 acceptance recorded, except where the design changes it.

- [ ] **Step 3: Logs and measurements**

Download the new archive into its own folder in `logs-review/`, run `./src/scripts/compare-logs.sh`, read every new
event id and warning. Run `measure.mjs firstload` and `circuits` after a package restart and 3 minutes idle, against
the 0.8.6 numbers in the design; record the result in the pull request's draft description (local file), never
quoting local values.

- [ ] **Step 4: Independent review**

On the final head: the `ponytail-review` skill in a fresh agent, and OCR through `open-code-review:delegate-review`.
Fix what survives verification, re-run the Verification Gate, re-run both reviews on the new head.

- [ ] **Step 5: Report**

Report to the maintainer: what was measured (with its command), what was assumed, the review results. Leave the vDSM
on the build the maintainer chooses; push and open the pull request only on the maintainer's go.

## Decisions taken while planning

- The cookie is read only when a circuit opens: re-reading it on reconnection adds nothing, since the session table
  is the truth and a new sign-in reloads the page anyway.
- The WebSocket restriction is a middleware refusing a non-WebSocket request on the hub's exact path, after
  `UseWebSockets` (the hub mapping offers no transport option); the client sets
  `{ transport: WebSockets, skipNegotiation: true }` in `configureSignalR`.
- A refused activity sends `location.replace` without awaiting it (`RemoteJSRuntime` needs no renderer dispatcher)
  and then throws.
- `OnCircuitOpenedAsync` runs before the first render reaches the inbound activity pipeline (`CircuitHost.UpdateRootComponents`,
  .NET 10 source), so the capture always precedes the first check.
- The client HTTP proxies are deleted in Task 1, not with the controllers: on the server they cannot be registered
  next to the services they proxy.

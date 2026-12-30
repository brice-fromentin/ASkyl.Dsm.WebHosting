# .NET WebHosting Standards

## 1. PROJECT OVERVIEW

Askyl.Dsm.WebHosting is a .NET Web sites hosting manager for Synology DSM 7.2+.
The solution consists of one application project, `Askyl.Dsm.WebHosting.Ui`, and its test project, providing a
web-based UI for managing .NET web applications on Synology NAS devices.

**Project Structure:**

- Source code: `src/`
- Agent documentation: `docs/ai/` (MUST place all AI-generated docs here)

---

## 2. ARCHITECTURE REFERENCE

**ALL architectural details are maintained in `docs/ai/technical-architecture.md`.** Consult this document before working on any feature,
and keep it updated when architecture changes — it has drifted before (it once claimed Interactive Server render mode while the app still
used Interactive WebAssembly).

The orientation below is the minimum needed to know where to look; it is not a substitute for that document.

Solution: `src/Askyl.Dsm.WebHosting.slnx` (XML slnx format). All projects target `net10.0` in C# 14 (scoped
`extension` blocks are used), with no preview features. Two projects: `Ui` holds the whole application, its former
support projects now folders whose namespace is their path, like every other (`Constants/`, `Data/`, `Globalization/`,
`Tools/`); `Tests` references `Ui` only.

Key structural facts that span several folders:

- **One service implementation, called by the components**: interfaces live in `Data/Contracts/` and are implemented once, in `Ui/Services/`
  (or `Tools`); the components, rendered as Interactive Server, inject and await them in-process, and the bUnit tests mock the same
  interfaces. An interface exists only where a test doubles it; runtime management is one class without one, `RuntimeService`, whose
  only seam is `IDownloaderService` (Microsoft's release index and the download). There is no Web API: adding a service capability
  means its implementation, its interface if a test doubles it, and the component; the one data endpoint, `GET logs/archive`, streams
  the log archive. Access is three checks, not an attribute:
  `App.razor` redirects in HTTP; `Routes.razor` checks each navigation's destination and renders nothing for one it refuses, since on
  the server its forced reload cancels nothing; `CircuitActivityGate`
  checks every inbound circuit activity, and `GET logs/archive`, which no page guard sees, calls the gate's own check. Each refuses on
  any failure; only the login page, with its DSM connection diagnostic, is
  public (`PageAccess`), anonymous by design: it is what a visitor sees when signing in is impossible.
- **DSM communication chain**: Component → `Ui/Services` → `IDsmSession` (Scoped, one per circuit or request; SID and user in the server-side
  `SessionStore`, found through the opaque `__Host-ADWH.Session` cookie that `SessionContext` copies when the circuit opens; TTL-cached
  validation serialized by a `SemaphoreSlim`; validation calls the admin-only `SYNO.Core.User.get` and **fails closed**, which is also the app's
  only administrator check — do not relax it) → `DsmApiClient` (Singleton in `Tools/Network/`; stateless — SID passed per call as
  DSM's `id` cookie, and its HTTP client keeps no cookie: one client serves every browser, and a kept cookie once sent the last
  login's session with everyone's calls; lazy `SYNO.API.Info` handshake guarded by a private `SemaphoreSlim`, re-run before every login so a listener that took DSM's port never
  receives a password). On a NAS a sign-in takes two steps: DSM checks the password from `127.0.0.1`, which it never blocks, then opens the
  session from the NAS's network address, as it lets no session opened from `127.0.0.1` create an account. URL building and the request body (`ToContent()`: a form field per property, or the whole
  payload as one JSON field) are driven by the `IApiParameters` implementation. Facts established about the undocumented DSM APIs are recorded in `docs/ai/dsm-api-notes.md`.
- **Website hosting subsystem**: `WebSiteHostingService` (Singleton + BackgroundService) owns a `ConcurrentDictionary` of sites; each site's
  `SiteLifecycleManager` runs start, stop, disposal and the automatic restart of a process that died one at a time under a
  per-site `SemaphoreSlim` (avoids TOCTOU races) and reads the running state without it. Each site runs as a DSM account of its own, disabled: one root task of DSM's
  Task Scheduler, created by the installation wizard (`spk-project/wizard/`), has systemd start a keeper (`site.sh`) as that account, which obeys
  the package through named pipes (`ISiteKeeper`, `ISiteKeepers`) and decides nothing; `SiteAccountService` makes the account and its permissions,
  and has DSM run the task, with the session of the administrator who asks;
  config persisted atomically to `websites.json`. The package's state (`websites.json`, logs, runtimes) lives in DSM's
  var folder, which upgrades keep and uninstall empties; `target/runtimes` is a link to it, and the interface starts
  with the package's own `dotnet` by its path; `bin/dotnet`, a real file DSM's `usr-local-linker` will
  link, keeps `dotnet` on PATH over SSH.
- **Style analyzers, no custom one**: Roslynator's RCS0008 (blank line after a block) and RCS0063 (no blank line before
  `else`/`catch`/`finally`, at either end of a block, or doubled) at error in `src/.editorconfig`; IDE0049 for the
  `String.`/`string` pattern, run by `dotnet format`. No direct `ILogger.LogXxx()` call is the built-in `CA1848`, at
  error in `src/.editorconfig`; it never analyzes Razor's generated code: a component's code sits in its `.razor.cs`, where it
  fires, and `UiSourceAuditTests` covers the markup of the `.razor` files.
- **Result pattern over exceptions**: `Data/Results/` (`ApiResult` and `ApiResult<T>`, no named subclasses; a value that carries
  more is a small record, such as a site save's `SavedWebSite` with its runtime warning). `IOptions<T>`/config binding are deliberately not
  used — configuration is read directly.
- **DSM endpoint**: on a NAS, `127.0.0.1` on DSM's own HTTPS port (`ssl.port` in `/usr/syno/etc/www/DSM.json`,
  5001 if absent); for local debugging, the URL in the `ADWH_DSM_URL` environment variable. `/etc/synoinfo.conf`
  supplies only the system language.
- Server pipeline runs under path base `/adwh`; the circuit runs over WebSockets only, from the page's own origin (long polling and any
  other origin refused on `/_blazor`); login is rate-limited (5 attempts a minute and 20 failed sign-ins an hour per client address, in
  `AuthenticationService`), and the ticket's redemption 10 a minute (`SessionEndpoints`), all from one shared limiter; a sign-in hands the
  browser a one-shot ticket that `POST session/rotate`
  exchanges for a fresh session identifier; cookies `__Host-ADWH.Session` and `ADWH.Device` are Strict/HttpOnly/Secure,
  so signing in needs HTTPS (the login page offers it when opened over HTTP).

---

## 3. DOCUMENTATION RULES

**ALL AI-generated documentation MUST be placed in `docs/ai/`.** When in doubt, use `docs/ai/`.

External code contributions are not accepted (translations only) — see `CONTRIBUTING.md` before proposing anything that assumes otherwise.

### Describe the present, not its history

Documentation, this file and comments in configuration describe the current state: no version number of the
package ("since 1.2.0", "(1.2.0)"), commit hash or count that changes with a pull request (tests passed, files) in
them. Each goes stale at the next bump, test or merge, since pull requests are squash-merged and a branch's commit
hashes never reach `main`; git and the pull request already say when. State what stays true instead: "exits 0 in
about 30 s", not how many tests passed. Exempt: platform and library versions, notes for users (the README, the
wiki), a version that bounds data or logs still in the wild (rules created before a given version), and a dated
measurement that justifies a decision, kept as it was measured.

### This repository is public — describe local state, never transcribe it

Documentation, commit messages and pull request descriptions publish the moment they are pushed, and a PR
description is mailed to every watcher. Gitignored files — anything under `.local/`, `websites.json`,
`logs/`, `logs-review/`, anything under `bin/` — hold the maintainer's real infrastructure, and are
gitignored precisely so it stays out of the repository.

- ❌ Never quote a hostname, IP, port, credential, share or deployment path read from local state
- ❌ Never paste a raw log excerpt without checking every line of it for the same
- ✅ Name the *finding*: "a locally built SPK ships the local `websites.json`" is actionable
- ✅ Values from versioned templates and fixtures are fine — already public by definition

This rule exists because it was broken, and editing a description afterwards does not unpublish it: GitHub
keeps the revision and the notification mail has gone out. The check belongs *before* the push.

The checks, each covering what the previous one cannot see:

- `.git/hooks/pre-commit`, `commit-msg` and `pre-push` hold the staged change, the message and every commit about
  to be pushed against `.git/forbidden-patterns`, the local values, which are never committed
- `.local/guards/publish-guard.py`, a Claude Code `PreToolUse` hook in `.claude/settings.local.json`, holds an
  assistant's `gh pr|issue|release|api` inline text and files and every `git push`, the wiki's included, against the
  same file
- CI's `lint` job rejects a pull request adding a `/Users/` path, a private address or a `.home` host name, and
  names the file, never the line: it is the only check that runs for a commit made elsewhere

None knows a value it was never given: add each new local value to the pattern file, and check that it matches its
source before trusting a zero.

---

## 4. BUILD & FORMAT WORKFLOW

### Standardized Commands

```bash
dotnet format ./src/Askyl.Dsm.WebHosting.slnx --verbosity quiet
dotnet build /nr:false ./src/Askyl.Dsm.WebHosting.slnx
dotnet clean /nr:false ./src/Askyl.Dsm.WebHosting.slnx
dotnet test ./src/Askyl.Dsm.WebHosting.Tests --no-build
```

**NEVER** substitute your own flags or paths in these commands. Running the application is a separate
matter, governed by §13.

**Test command:** a healthy run completes in about 30 s and exits 0; the only tests skipped are those that need Linux,
an installed nginx or Node.js, and the lifecycle script tests wait on real processes. If the test host ever hangs or aborts, that is a deadlock in the
code — never normalise it with a timeout flag. Reproduce with `--blame-hang-timeout 10s` to capture a dump, then fix the cause.
Single test: append `--filter "FullyQualifiedName~<TestClassOrMethod>"` to the test command.

**Other commands:**

- Markdown changes: `markdownlint <file-path>` verbatim (config in `.markdownlint.yaml`)
- SPK package build: `./src/scripts/build-spk.sh` (output lands in `dist/`)
- Version bump: edit `<Version>` in `src/Directory.Build.props`, the only place; `build-spk.sh` writes it into the
  packaged INFO
- Deployment log review: `./src/scripts/compare-logs.sh` (see §13, and the `📊 Logs` task in VS Code)
- NuGet update: `sh ./src/scripts/update-nuget.sh` (no execute bit). It stays within each package's current
  major, and regenerates the `packages.lock.json` files, which CI restores in locked mode: a package change committed
  without its lock files fails every CI job. A new major is a migration of its own, taken by hand: a FluentUI one above all (4 → 5 rewrote every UI
  file, see `technical-architecture.md`, *FluentUI 5 Notes*)

The CI lint gate is `dotnet format --verify-no-changes` — a formatting slip fails the build, not just the review.
Run it before every push: the format step can answer a rule with a fix the build accepts and the gate refuses, as an
empty `<summary>` for Roslynator's RCS1138 once was.

### Mandatory Sequence: Format → Build → Test → Verify

1. **Format** — run format command above
2. **Build** — run build command above
3. **Test** — run test command above
4. **Verify** — zero errors, zero warnings, **and** `dotnet test` exits 0

**NEVER skip the format step.** A build that compiles is not a passing build — "Verify" also requires the test run to exit 0.

**The test step starts the application.** `ApplicationStartupTests` boots the real `Program.cs` in memory
through `ApplicationHostFactory` — actual registrations, actual pipeline, actual configuration — and
asserts a request is served. A failure there usually means the host cannot come up, not that an assertion
drifted: **read the exception before touching the test.** Every other gate here is syntactic and stays
green whatever the application does at startup, which is how a permanent deadlock and a 64 KB freeze on
hosted sites both shipped through a fully green build.

### What `dotnet format` Enforces Automatically

- ✅ **Using directives**: System first, then alphabetical; removes unused usings
- ✅ **String/String pattern**: `string` for types/variables, `String.` for static members
- ✅ **Primary constructors**: Mandatory for classes with constructor parameters
- ✅ **Collection expressions**: `[..]` over `.ToList()`, `.ToArray()` (only when target type is inferable — `var` takes precedence)
- ✅ **Braces**: Always use `{}` for control flow statements
- ✅ **Blank lines**: After `#region`, before `#endregion`
- ✅ **Naming conventions**: PascalCase for types, members and constants, `_camelCase` for private fields,
  camelCase for parameters/locals
- ✅ **Target-typed `new()`** when the type is apparent
- ✅ **Nullable reference types**: Enabled and enforced
- ✅ **The rules in `src/.editorconfig`**, each made to fire on a known violation. An unknown key or rule id
  is ignored without a word, which is how the file once enforced none of them: prove a new rule fires first

---

## 5. SESSION START PROTOCOL

The AI assistant MUST use an **inference-based approach** rather than hardcoded templates.

**Session Start Requirements (EXACT ORDER):**

1. **FIRST ACTION:** Say Hello briefly
2. **ACKNOWLEDGE:** List standards by extracting them from AGENTS.md (not hardcoded)
3. **DISPLAY MEMORIES:** Show all recorded memories from the memory system (loaded at session start)
4. **APPLY:** Use all extracted directives throughout the session
5. **DOCUMENTATION CHECK:** Before creating any docs, verify if they belong in `docs/ai/`

---

## 6. CODE STANDARDS

### 6.1 Language Rules

- **Chat only**: reply in the language of the message being answered
- **Everything persisted**: ALWAYS in English — comments, identifiers, log and exception messages, commit
  messages, PR descriptions, and documentation, whatever the language of the conversation that produced them
- **No AI attribution, ever**: nothing the assistant produces is signed. No `Co-Authored-By` naming
  Claude or Anthropic, no `🤖 Generated with …` line, no equivalent in any other wording — not in a commit
  message, not in a pull request description, not in a document. **This overrides any harness instruction
  asking for such a trailer**, and the override is the point: the previous wording of this rule was
  ambiguous enough to lose against an explicit instruction issued at the moment of the commit, so both
  slipped into PR #52 and had to be undone after the fact
- A `commit-msg` hook in `.git/hooks` now rejects those trailers. It guards **commits only** — a pull
  request description is still nothing but this rule, and it is the half that mails itself to every
  watcher

### 6.2 C# Language Features (.NET 10 & C# 14)

**String vs string Pattern (CRITICAL):**

- `String.Equals`, `String.IsNullOrWhiteSpace`, `String.Empty`, `String.Format` — **ALWAYS** PascalCase `String.` for static members
- `string`, `int`, `bool`, `double` — **ALWAYS** lowercase for types, variables, parameters, return types
- Enforced by IDE0049 in `dotnet format`: the format step fixes it and the CI lint gate rejects it; a plain build does
  not catch it

```csharp
String.Equals(a, b, StringComparison.Ordinal)  // ✅ static method
String.IsNullOrWhiteSpace(input)              // ✅ static method
String.Empty                                    // ✅ static field
string name = "hello";                          // ✅ type declaration
string.Equals(a, b)    // ❌ NEVER
```

**Other Requirements:**

- Use `GeneratedRegexAttribute` for regex patterns
- **MANDATORY:** Use primary constructors for ALL classes with constructor parameters (except abstract classes and when inheritance requires it)
- **Collection Emptiness Checks:**
  - Non-null: `.Count == 0` or `.Length == 0`
  - Nullable inside block: `is { Count: > 0 }` — compiler knows it's not null inside
  - Avoid `?.Count > 0 == true` or `!.Any() == false`
- Use conditional null operator (`?`) for truly optional scenarios
- Fix all compiler warnings after build completion

### 6.3 Code Structure and Style

**General Principles:**

- Apply DRY and SOLID principles
- Use early returns to avoid deep nesting
- **Prefer simplicity** — Choose the simplest viable solution

**Method Declarations (MANUAL CHECK REQUIRED):**
Declarations with **≤ 4 parameters** on a single line unless total line length exceeds **200 characters**. Multi-line for >4 params regardless of length.

```csharp
public async Task<ApiResult> StopWebsiteAsync(Guid id)  // ✅ 3 params, single-line
public async Task<Result> CreateWebsiteAsync(  // ✅ 6 params, multi-line
    string name, Guid id, int port, string path, bool enableSsl, CancellationToken cancellationToken)
```

**Method Calls:**
Single-line for short calls. Multi-line for complex expressions with multiple parameters.

**Blank Line Rules (RCS0008 and RCS0063 enforce all but the first, which is a manual check):**

- Blank lines BEFORE/AFTER complete control structures (not first/last in scope)
- NO blank lines BETWEEN statements inside blocks
- NO blank line before `else` or `catch` — they continue the structure above (RCS0063)
- Comments stay with their code — no blank line between comment and its statement

```csharp
// ✅ CORRECT
// This is an important check
if (condition)
{
    DoSomething();
    DoOtherThing();
}

DoNextThing();

// ❌ WRONG — blank line inside block
if (condition)
{
    DoSomething();

    DoOtherThing();
}

// ❌ WRONG — blank line between comment and code
// This check validates the input

if (condition)
{
    DoSomething();
}
```

**Additional Rules:**

- Use expression-bodied members for single expressions without method chaining
- Ternary operators acceptable in expression-bodied members
- Properties with both get/set: always multi-line format
- Blank line after `#region`, before `#endregion` (enforced)
- **Razor components**: a component's code lives in its `<Name>.razor.cs`, its services in that class's primary
  constructor; no `@code`, `@functions` or `@inject` in a `.razor` file, a component that only injects services
  included; one without code or service has no code-behind (enforced by `UiSourceAuditTests`)

### 6.4 Collections and Type Inference

- Use `var` with `[]` initializers when type is obvious from immediate context
- Use explicit types with `[]` when clarity is needed
- Always use `new()` when type can be inferred
- Prefer collection expressions `[..]` over `.ToList()`, `.ToArray()` — **only when target type is inferable**
- **Keep parameterized constructors on DTOs/records** when they enable one-line declarations

### 6.5 Constants Management

- Name every magic number and string: as a `private const` of the class that uses it (`internal const` when tests
  read it; `Program.cs` uses its `partial class Program`), or in `Askyl.Dsm.WebHosting.Ui.Constants`, grouped by topic,
  when two or more classes use it. A value returned by a property that already names it (a DSM call's `Method`) needs
  no second name
- Use named constants or enums instead of hard‑coded values
- Inside a type, `const` and `static readonly` fields come first, grouped in one `#region Constants` (a nested type
  gets its own); files made only of constants are exempt by name, and a test checks each holds nothing else (enforced
  by `UiSourceAuditTests`)
- When a second class needs a class's constant, move it to the matching file under `Constants/`; when only one user is
  left, move it back beside that user

### 6.6 Logging Standards

**ALL logging must use `[LoggerMessage]` source-generated methods.** Enforced by the built-in `CA1848`, at error in `src/.editorconfig`,
and in the markup of `.razor` files, which no analyzer sees, by `UiSourceAuditTests`.

**Rules:**

- **No direct ILogger calls** — Never write `logger.LogInformation("...")`, `logger.LogError("...")`, etc.
- **Call the class's own log method** — `LogLoginFailed(login)`
- **Specialized `ILogger<T>`** — A class injects `ILogger<ClassName>`, not bare `ILogger`. A static class, or `Program`
  (global namespace, outside the `Askyl.Dsm` level override), borrows the type it acts on: `SessionStore`,
  `GlobalizationSettings`, `Components.App`
- **EventId assignment** — An id never changes once shipped: `compare-logs.sh` matches events across versions by it,
  the startup sequence included, and names its owner from the class that declares it (the class declared nearest above
  the id and less indented). An event's name is its method's, `LogLoginFailed`: a rename changes the name, never the id
- **Location** — inside the class it serves, made `partial`, in a `#region Logging` that is the type's last region:
  `private partial void Log<Name>(...)`, on the primary constructor's `ILogger<ClassName>`. Code without an instance (a
  static class, a static helper, `Program`) uses `private static partial void Log<Name>(ILogger logger, ...)` in the
  same region, one form per method. A component's methods go in its `.razor.cs`
- **XML doc comments** — Every `[LoggerMessage]` method must have `<summary>`

```csharp
LogLoginFailed(login);              // ✅ the class's [LoggerMessage] method
logger.LogWarning("Login failed");   // ❌ direct ILogger call
```

**When adding new log methods:**

1. Open the class's `#region Logging`; a class that has none gets one at the end of the type, becomes `partial`, and
   takes the next free block of 100,000, past every id in use
2. Take the next number no method uses in the class's block (classes that once shared a category share its block, and
   so does a class logging under a category another class already numbers: `DsmSession`, `SessionStore`,
   `SessionEndpoints` and `CircuitActivityGate` in 29000xx)
3. Add the `[LoggerMessage]` method with its XML doc comment, as `private partial void Log<Name>(...)`
4. Nothing else to update: `LogEventIdTests` fails if two methods share an id, or if one sits where `compare-logs.sh`
   would credit it to another class. There used to be a registry of
   `Base`/`Last` ranges kept in step by hand; it drifted twice before a test could see it, and is gone

---

## 7. COMPLIANCE ENFORCEMENT

### Tooling-Enforced (No Manual Check Required)

- **Using directives**: System first, alphabetical; unused removed
- **Target-typed `new`** (IDE0090) and **naming** (IDE1006): `src/.editorconfig`
- **Primary constructors**: Mandatory for classes with constructor parameters
- **Collection expressions**: `[..]` over `.ToList()`, `.ToArray()` (when inferable)
- **String/String Pattern** (IDE0049, in `dotnet format`)
- **Logger Call Compliance** (`CA1848`, built in, at error in `src/.editorconfig`; `.razor` markup by `UiSourceAuditTests`)
- **Blank Lines** (RCS0008, RCS0063, Roslynator): all but the blank line before a control statement
- **Warnings**: `TreatWarningsAsErrors` in `src/Directory.Build.props`, so a removed FluentUI component fails the build
- **FluentUI usage** (`UiSourceAuditTests`): no attribute a component does not declare, no CDN-backed
  component, message boxes only through the `Show*TextAsync` helpers, no FluentUI 4 token, no colour written
  as a value in a stylesheet (FluentUI's tokens, which follow the dark theme), a `ColumnId` on every grid column
- **Code layout** (`UiSourceAuditTests`): constants in their type's leading `#region Constants` (an exempted
  constants-only file checked to hold nothing else), log methods in its `#region Logging`, which comes last, and no
  `@code`, `@functions` or `@inject` in a `.razor` file; a member written after a brace on the same line is read too

### Manual Checks Required

1. **Magic Strings and Numbers** — replace ALL hardcoded strings/numbers with constants
2. **Markdown Validation** — run `markdownlint <file-path>`, fix ALL errors
3. **Blank line before a control statement** (`if`, `for`, `foreach`, `while`, `do`, `switch`, `try`) when it is not
   the first statement of its block: no tool checks it since the custom analyzers went

### Non-Negotiable Enforcement

After EVERY code modification:

1. **Format** → **Build** → **Fix issues** (including analyzer errors)
2. **Manual checks** — magic strings/numbers

---

## 8. PRE-RESPONSE CHECKLIST

### Before Writing Code

- [ ] Read "Compliance Enforcement" section
- [ ] Identify required constants (no magic strings/numbers)
- [ ] Identify the class's `[LoggerMessage]` method (or plan a new one in its `#region Logging`)
- [ ] Review Git Safety Rules if git operations are needed

### During Writing

- [ ] Name every literal: a constant of the class that uses it, or a shared one from `Askyl.Dsm.WebHosting.Ui.Constants`
  when several classes use it
- [ ] Use the class's `[LoggerMessage]` methods (no direct `ILogger` calls)
- [ ] Method declarations with ≤ 4 params on one line (unless > 200 chars)
- [ ] Comments/messages ONLY in English
- [ ] Apply architectural guidelines from `docs/ai/technical-architecture.md`
- [ ] Trust tooling for: String/String pattern, using directives, primary constructors, collection expressions, blank lines (except before a control statement), logger calls

### After Writing

- [ ] Run `dotnet format` → `dotnet build /nr:false`
- [ ] Verify no magic strings/numbers remain (MANUAL)
- [ ] Verify method declarations with ≤ 4 params on one line (MANUAL)
- [ ] Validate English-only comments
- [ ] Ensure successful build with no errors or warnings
- [ ] Run `markdownlint <file-path>` for .md file changes
- [ ] FluentUI requirements met (for UI code)
- [ ] Application launch restrictions respected
- [ ] Documentation files placed in `docs/ai/` if AI-generated
- [ ] Git safety rules followed (if git operations involved)

---

## 9. EXTERNAL INTEGRATIONS

### Synology DSM APIs

- FileStation, ReverseProxy, Authentication APIs
- Documentation: <https://global.download.synology.com/download/Document/DeveloperGuide/Synology_File_Station_API_Guide.pdf>
- OSS Documentation: <https://github.com/pmilano1/synology-dsm-api/tree/master/docs/api-reference>
- SSL validation enabled, with one exception: a loopback IP literal whose port a root-owned listener holds —
  the package reaching its own DSM (`DsmCertificatePolicy`). Never relax it for a name; local debugging may
  pin one exact certificate (`ADWH_DSM_CERT_SHA256`), which the package never sets. All interactions
  through `DsmApiClient`

**For API integration patterns, see `docs/ai/technical-architecture.md` section "Data Models & API Integration".**

### Testing DSM interactions: fake on demand, never speculatively

No general `SYNO.*` mock exists and none should be built ahead of a need. **Add a fake for one API when a
concrete question requires it**, not before. The insertion point is `ApplicationHostFactory`, which builds
the real host, so a test replaces `DsmApiClient`'s message handler rather than standing up a fake DSM.

**Check the overlap first.** `open-technical-items.md` records a disposable DSM instance as the prerequisite
for validating the SPK lifecycle scripts, and a real instance answers some of the same questions. Building
both for one question is the waste this rule exists to prevent.

---

## 10. FRAMEWORK REQUIREMENTS

### FluentUI Requirements

- Prefer FluentUI components, icons, colors, spacing, typography over alternatives
- No inline styles — use FluentUI theming (minor positioning excepted)
- CSS Minimalism: Verify FluentUI provides behavior before adding custom CSS
- Documentation: <https://www.fluentui-blazor.net>

**For component inventory, see `docs/ai/technical-architecture.md` section "UI Architecture".**

### Web Search Guidelines

**MANDATORY:** Perform web searches for potentially outdated information:

1. **.NET Updates** — new C# features, runtime updates, breaking changes, NuGet updates
2. **Third-Party Libraries** — releases, deprecations, security advisories
3. **Framework Updates** — Blazor/FluentUI, Serilog, Synology API changes
4. **Best Practices** — new C# 14+ patterns, security, performance

**Search Strategy:** Use `web-search` with specific queries; verify against official docs; cross-reference sources.

---

## 11. PROJECT-SPECIFIC NOTES

- UI uses Interactive Server render mode (no prerendering, WebSockets only) with antiforgery protection
- Logs structured using Serilog, configured in code in `Program.cs` (no `Serilog` section in `appsettings*.json`)
- Solution supports multiple CPU architectures (Any CPU/x64/x86)
- SPK packaging includes .NET multi‑architecture packages

**For detailed architecture, see `docs/ai/technical-architecture.md`.**

---

## 12. GIT SAFETY RULES (CRITICAL)

**NEVER execute dangerous git commands without explicit user confirmation.**

### Forbidden Without Explicit Authorization

- ❌ `git reset --hard`, `git reset --soft HEAD`
- ❌ `git clean -fd`, `git clean -ffdx`
- ❌ `git checkout -- .`
- ❌ `git rebase --abort`, `git reflog expire`, `git gc --prune=now`

### Required Safety Protocol

**BEFORE any state-modifying git command:**

1. **SHOW** the exact command
2. **EXPLAIN** impact
3. **GET** explicit confirmation
4. **RUN `git status`** first

### Committing: work locally, publish once

This repository is public and a pushed commit cannot be taken back (§3), and its only reviewers are agents. So a
branch stays on this machine until its work is finished, reviewed and accepted, then goes out in one pull request
whose CI is the last gate. The computer's daily backup holds the local branch; a `git bundle` kept outside the
repository adds a copy before a long pause. Nothing reaches `main` without a merge, so gating each commit is a
checkpoint on a checkpoint: `.claude/settings.json` allows `git add` and `git commit`.

- ✅ Commit freely on a local feature branch once format, build and test are green — no approval round-trip
- ✅ Review with agents before publishing: each finished step, then the final range, by two independent reviews
- ✅ Accept on the disposable vDSM (§13) before publishing, through Package Center at least once on the head
- ✅ Before the first push, check every commit and message of the branch against `.git/forbidden-patterns`, as
  the pre-push hook will, and look at every image added, which no pattern reads
- ✅ Before asking to publish, answer the questions that caught what the reviews missed: are the docs current
  with what the branch changed and what its acceptance and CI showed (a "not yet" or "never run" turns false the
  day it happens); does any commit carry something harmful (the scan above); does any test risk more than it
  protects, judged by its worst case and not only by its guard; was each product choice an agent made put to the
  maintainer, and never written down as the maintainer's decision
- ✅ Push and open the pull request on the maintainer's go only. Its CI is the branch's first run on Linux: read
  the test summary (no test skipped), not only the colour
- ✅ Keep a branch to one version's work. If a second purpose appears while working, say so and let the
  maintainer decide whether to split
- ✅ Say what was committed and why, after the fact, in a line or two
- ✅ Bump the version in every pull request that changes the shipped package — application code,
  configuration, SPK scripts — by editing `<Version>` in `src/Directory.Build.props`: patch for a fix, minor for
  a feature. Docs-, CI- or test-only pull requests leave it alone, since the package does not change.
  Without it two different builds install under one number and nothing tells which one runs: one
  number once covered 49 commits
- ❌ Never commit on `main`, and never merge a PR, without explicit authorization
- ✅ After the squash merge, the branch's commits stay reachable through the pull request:
  `git fetch origin pull/<number>/head` brings them back for `git bisect`
- ❌ Never commit a red build, a failing test, or an unformatted tree

**Correct workflow:** make changes → format → build → test → commit → agent reviews → vDSM acceptance → scan and
questions → push and pull request (maintainer's go) → CI → merge (maintainer's go) → watch the run on `main` → report

Ask before committing only when the change is genuinely the maintainer's call — amending this file or
`AGENTS-WORKING-PREFERENCES.md`, touching personal tooling such as `.vscode/`, adding a dependency, or
anything whose scope exceeds what was asked for. That exception is narrow on purpose: it exists for
decisions, not for reassurance.

### Commit Message Conventions

1. **NEVER** list changed files or include "Files Modified:" sections
2. **FOCUS** on "why" not "what"
3. **Use** conventional commit format: `type: description`
4. **Keep concise** — summary line (50 chars max), blank line, short bullets

```text
# ❌ WRONG
fix: HttpClient lifetime violation in LicenseService (Phase 5)

Files Modified:
- LicenseService.cs: Fixed lifetime

# ✅ CORRECT
fix: HttpClient lifetime violation in LicenseService (Phase 5)

Prevents socket exhaustion by using field-based HttpClient injection
instead of per-call disposal. Uses named client with configured
BaseAddress for /adwh sub path mapping.
```

### Safe Operations (No Confirmation Needed)

- ✅ `git status`, `git diff`, `git log`, `git branch`, `git checkout -b`
- ✅ `git add` and `git commit` on a feature branch
- ✅ `gh pr checks`, `gh pr view`
- ✅ `git push -u origin <branch>` and `gh pr create`, once the maintainer has given the go to publish

Always push with the explicit `git push -u origin <branch>` form, every time. Argument-less `git push` is
gated because what it pushes depends on remote state rather than on the command.

**The allowlist is a convenience, never a boundary.** A trailing `*` in a Bash permission rule spans
spaces, so a prefix rule constrains the start of a command and nothing else: `Bash(git push -u origin
feat/*)` also matches `git push -u origin feat/x main`. Upstream documentation calls such patterns
fragile. `ask` rules on `main`, `--force`, `--delete`, `-f` and `-d` hold the line against accidents, not
against a determined bypass.

**The real boundary is on GitHub.** `main` requires a pull request with `format`, `build-test` and `lint`
passing; force pushes, deletions and non-linear history are refused; admins included. `vulnerable` is
deliberately **not** required — it is skipped on pull requests, and a skipped required check blocks a merge
forever. The consequence: **after every merge, watch the push run on `main`** before calling the merge done.
PR #70 merged green and `main` went red in `vulnerable` (run #115) on advisories published since.

---

## 13. APPLICATION LAUNCH RESTRICTIONS

**An assistant never launches the application without the maintainer's explicit approval for that run.**
A local run reaches whatever DSM `ADWH_DSM_URL` names, which may be the real NAS, so a local run can reach
production; approval for one run does not extend to the next. The disposable vDSM below is the only exception.

- Local runs reach DSM at the absolute HTTPS URL in `ADWH_DSM_URL`. Without it they target loopback, where
  nothing answers on a developer machine. A name gets full TLS validation: DSM's certificate must be trusted,
  for that name, by the machine running the debugger, or pinned by its SHA-256 in `ADWH_DSM_CERT_SHA256`
- The tests never read it: `ApplicationHostFactory` runs the host as `Testing`, clears `ADWH_DSM_URL` and points
  `DSM.json` and `synoinfo.conf` at files it controls, so the mandatory sequence needs no approval
- An assistant never handles DSM credentials — logging in is the maintainer's, except on the vDSM
- Always stop what you started — never leave a listener running between tasks
- Everything else still goes through the standardized build/clean commands

### The Disposable vDSM

The maintainer runs a Virtual DSM reserved for the assistant: DSM 7.2.2, on the package's minimum 7.2 line,
while the production NAS runs 7.4, so the two cover both ends; no real data, a throwaway administrator account.
Its host, ports and credentials live in the gitignored
`.local/vdsm.env` at the repository root, outside every .NET project, the only place an assistant reads them from. An assistant may sign in with that account,
use SSH and `sudo` on the instance, and launch the application against it without asking — but only with
`ADWH_DSM_URL` set on the command itself from that file, never inherited from the shell, which may name
production. The instance keeps DSM's self-signed certificate, so the same file holds its fingerprint
(`VDSM_CERT_SHA256`, read from DSM's certificate file over SSH, never from the network alone):

```bash
. .local/vdsm.env && ADWH_DSM_URL="https://$VDSM_HOST:$VDSM_HTTPS_PORT" ADWH_DSM_CERT_SHA256="$VDSM_CERT_SHA256" dotnet run --project src/Askyl.Dsm.WebHosting.Ui --no-build --launch-profile https
```

Its values are local infrastructure exactly as production's are: §3 applies in full, and
`.git/forbidden-patterns` must cover them.

### Standardized Run Commands

```bash
dotnet run --project src/Askyl.Dsm.WebHosting.Ui --no-build --launch-profile https
pkill -f "Askyl.Dsm.WebHosting.Ui"
```

Run both **from the repository root** — the `--project` path is relative and fails with MSB1009 elsewhere.
Build first: `--no-build` keeps a run from rebuilding behind the mandatory sequence. Serves
`https://localhost:5000/adwh`, with the local dev certificate, so `curl` needs `-k`.

**`pkill -f` matches the whole command line**, including a VS Code debug session whose `program` path
contains the same string. Run `pgrep -fl "Askyl.Dsm.WebHosting.Ui"` first and stop only what you started.

**Always `dotnet run --project`, never the built dll.** `dotnet run` sets the *launched application's*
working directory to the project directory (MSBuild's `RunWorkingDirectory`), so the mock resolves whatever
the shell's own directory. Running the dll leaves the working directory where the shell stood, and that
directory is also the content root: from anywhere but the output directory ASP.NET loads **no
`appsettings*.json` at all** — a missing configuration that reads as something else.

**`ADWH_DSM_URL` is inherited.** Set it on the command, as above, or in an IDE launch profile that reads it
from a gitignored file (VS Code's `envFile` pointing into `.local/`, for instance); never commit its value,
which names local infrastructure (§3). A drifted value inherited from a shell or a launch profile is exactly
the kind of silent override that once made a whole session conclude the application could not start.

**The system language.** A NAS reads it from `/etc/synoinfo.conf`; a local run reads `.local/synoinfo.conf`
instead (`appsettings.Development.json`). Without that file the page follows the browser's language, as DSM's
default does; one line, `language="fre"` for instance, reproduces a DSM's language.

### Deployment Log Review

**After every deployment, read the log against the previous one.** It found the two defects nothing else
could: the `SYNO.API.Auth.logout` call shape (PR #38), and the validation cache resetting every request
because `IDsmSession` is Scoped — invisible in a class that looks correct, stated plainly in the log
(PR #39).

Download the previous archive before upgrading. An upgrade keeps the logs, in the package's var folder, so an
archive taken after it also holds the previous build's days and `compare-logs.sh` counts both builds; an uninstall
erases them. Then deploy, download the new archive from the application's own log
page the same way, drop both in the gitignored `logs-review/`, and run the `📊 Logs` task in VS Code or:

```bash
./src/scripts/compare-logs.sh
```

No arguments takes the two most recent sets, ordered by the time their name carries; two paths compare
anything else, each a `.zip`, a directory or a `.txt`. It reads every log of a set, the package scripts'
included, and reports new and vanished event ids, count changes, warnings and errors by owning service, the
application's startup sequence with each archive's build, and the slowest DSM calls by API. Before its rebuild it
surfaced none of the five defects found by reading logs by hand; since then every section reports on real
archives. **It lists, it does not explain:** `open-technical-items.md` records what to read by hand.

**The script surfaces, it does not decide.** A new event id is a lead, not a verdict.

**Its output is local infrastructure data** — hostnames, ports, deployment paths. §3 applies to it in
full: read it, act on it, and never transcribe it into a document, a commit message or a pull request
description.

---

## 14. EXECUTION ARCHITECTURE & SUB-AGENTS (SUPERPOWERS)

**Applies only to a locally hosted model**, where the constraint is VRAM saturation (PCIe swap) on this
host. On a hosted model it costs turns and buys nothing — ignore this section entirely.

Under a local model:

- STRICT SEQUENTIAL EXECUTION: exactly ONE tool, skill, or sub-agent per output turn
- WAIT FOR FEEDBACK: no guessing outputs
- AVOID PARALLEL ARRAYS: never group tool calls

---

## 15. CONTEXT COMPRESSION WARNING (CRITICAL)

**If you detect context compression or session state reset:**

1. **Re-read AGENTS.md immediately** — extract current standards dynamically
2. **Acknowledge ALL critical rules explicitly**
3. **Apply enforcement language strictly**
4. **Verify before responding** — Format → Build → Test + manual checks

**DO NOT rely on memory from previous tasks.** Always re-read AGENTS.md when in doubt.

---

## 16. COMMAND FIDELITY (CRITICAL)

**ALWAYS use documented commands EXACTLY as specified — no substitutions, no "improvements".**

When AGENTS.md specifies a command (e.g., `markdownlint <file-path>`), use it verbatim. Do not:

- ❌ Substitute your own implementation of the command
- ❌ Add "optimizations" or "improvements" to the command structure
- ❌ Replace with an equivalent tool you think is "better"

**Why:** Documented commands are tested and verified for your environment. Substituting commands breaks the build chain and introduces hard-to-debug failures.

**Examples:**

- ✅ `markdownlint /path/to/file.md` (documented command)
- ❌ `npx markdownlint-cli2 --config ... /path/to/file.md` (substitution)

---

## 17. NON-COMPLIANCE CONSEQUENCES

Failure to follow these instructions systematically is a critical error and must be corrected immediately.

---

## 18. VERIFICATION HABITS

One root: **never confuse what you believe with what you have measured.** Numbered last so existing
references to §12, §13 and §16 stay valid.

**Prove a fix by reverting it.** Undo it, watch the check fail *for the right reason*, restore. A test
never seen to fail has not been shown to test anything. It caught a test asserting on `Request.Path` where
production uses `IStatusCodeReExecuteFeature.OriginalPath`, and it is how the runtime gate was shown to be
worth having — and, a day later, too weak: with `MapStaticAssets()` removed the app still answered `200`
with `text/html`. **The strength of a gate is the fault it rejects, not the fact that it runs.**

**Verify a claim before repeating it.** Treat an inherited finding as a lead until checked against source;
the 2026-07-25 assessment was confident, well-structured and wrong for weeks. This bites hardest on claims
about a safety control, which nobody re-reads: "no spelling of a push can reach `main` unattended" went
into this file *and* a pull request description unchecked, and was false. The review that caught it found
the same hole for `--force` that the first fix had missed — **finding one instance of a class of bug is
not fixing the class.**

**You cannot observe your own approval prompts.** A tool result looks identical whether it ran unattended
or was approved at a prompt; only the maintainer sees prompts. Any check of that kind must **ask rather
than infer** — and more generally, say what was verified, say what was assumed, and never let the second
wear the clothes of the first.

The three habits below are the operational form of the rules above, added because those rules were already
written and did not hold. Each names the incident that produced it.

**An empty result is not a finding.** A search that matches nothing is ambiguous between "the property
holds" and "the pattern never ran": `grep "local [a-z_]*=\$("` inside double quotes becomes `=$(`, where
`$` anchors end-of-line, so it could never match — and its silence was read as "there is one such line".
There were thirteen, and the second was found by accident. **Validate a pattern against a case known to
match before believing a zero**, and treat a passing linter the same way: `markdownlint` accepted a
duplicated heading for two days because MD024 is not enabled. It answered its own question, not the one
being asked.

**A sentence that reads as measured names its command.** "Reading `StatusCode` on a disposed response would
throw" was reasoning in the register of measurement, and it was wrong — the getter returns the value.
"Measured end to end on the real function" described a function whose collaborators were stubbed, so the
download and packaging paths it implied were never exercised. If the command cannot be named in the same
breath, write it as reasoning.

**A gate's blind spot is the input it never looks at.** Five assertions over the EventId registry (since deleted) passed on
one whose `Base` had been moved a thousand below its block: nothing was orphaned, nothing overlapped, every
`Last` still matched the highest id in use. Before accepting a gate, **enumerate the ways the thing can be
wrong and check the list against it** — "the bounds" is plural, and only three of the four directions were
covered until someone asked.

**What actually caught these.** Not self-review — a pointed question from the maintainer, four times out of
eight, including the four that mattered most. A question forces the claim to be re-derived from evidence
rather than recalled as a conclusion. Nothing here is mechanically enforceable, which is the reason to
write down which claims are measured: it is what makes such a question cheap to ask.

# DSM API Notes

Synology does not publish documentation for the `SYNO.Core.*` APIs, so every fact learned about them has
to be recorded here or it is lost and re-asked.

**Rules for this file:** one entry per fact, each with how it was established. Anything not verified is
marked as a guess. This is a reference, not an agenda — it does not get deleted.

## Transport

All calls are POST. `DsmApiClient` (`Tools/Network/`) resolves the CGI path from the `SYNO.API.Info`
handshake, except for `SYNO.API.Info` itself which is hardcoded to `query.cgi`. The SID travels as a
`Cookie: id=<sid>` header, never as a query parameter — the client is stateless and the SID is passed per
call.

`id` is the cookie DSM reads. Measured on the Virtual DSM 7.2.2 on 2026-12-16, with `SYNO.Core.UserSettings` `get`: a
live SID as `id` answered; the same SID as `_SSID`, the cookie the code once sent while this section
already said `id`, was refused with `119`, alone or beside a dead `id`. The calls worked all along only because the
HTTP client kept cookies: DSM's login sets `id` and `did`, and the one container of the client serving every browser
sent the last login's to everyone's calls. The client now keeps none (`UseCookies = false` in
`DsmCertificatePolicy`). Whether that mixed two administrators' sessions in practice was not measured.

Each `IApiParameters` implementation builds its own body (`ToContent()`), `Form` or `Json`: both are form-encoded,
`Json` sending the payload as one URL-encoded JSON field (`entry` or `uuids`). The choice is not cosmetic: DSM rejects
the wrong one. Established by working code, per API below.

## APIs in use

| API | Version | Method | Body | Notes |
|---|---|---|---|---|
| `SYNO.API.Info` | 1 | `query` | Form | Handshake; always `query.cgi` |
| `SYNO.API.Auth` | 7 | `login` | Form | Version 6 gives a lesser session; see below |
| `SYNO.API.Auth` | 6 | `logout` | Form | Returns HTTP 200; see below |
| `SYNO.Core.User` | 1 | `get` | Form, values JSON-quoted | Administrator-only; see below |
| `SYNO.Core.User` | 1 | `create`, `delete` | Form, values JSON-quoted | A site's account; see below |
| `SYNO.Core.Share.Permission` | 1 | `list_by_user`, `set_by_user_group` | Form | DSM's "No access"; see below |
| `SYNO.Core.EventScheduler` | 1 | `get`, `run` | Form, values JSON-quoted | The task that starts the sites; see below |
| `SYNO.Core.EventScheduler` | 1 | `get`, `delete` | Package Center's page | The same, from the package's wizard |
| `SYNO.Core.EventScheduler.Root` | 1 | `create`, `set` | Package Center's page | A root task, with the password's token; see below |
| `SYNO.Core.User.PasswordConfirm` | 2 | `auth` | Package Center's page | Answers that token; the password sent encrypted |
| `SYNO.Core.UserSettings` | 1 | `get` | Form | Refuses an account that never opened DSM; see below |
| `SYNO.Core.ACL` | 1 | `set` | Form | `dirPaths` is a share path; replaces explicit entries; see below |
| `SYNO.Core.ACL` | 1 | `get` | Form | Read before `set`; see below |
| `SYNO.Core.ACL` | 1 | `status`, `stop` | Form, values JSON-quoted | Poll and release the task of a `set`; see below |
| `SYNO.Core.AppPortal.ReverseProxy` | 1 | `list` | Form | |
| `SYNO.Core.AppPortal.ReverseProxy` | 1 | `create` | **Json** | |
| `SYNO.Core.AppPortal.ReverseProxy` | 1 | `update` | **Json** | |
| `SYNO.Core.AppPortal.ReverseProxy` | 1 | `delete` | **Json** | |
| `SYNO.Core.Certificate.CRT` | 1 | `list` | Form | Certificates, each with the services bound to it; see below |
| `SYNO.Core.Certificate.Service` | 1 | `set` | **Json** | Success does not mean assigned; see below |
| `SYNO.FileStation.List` | 2 | `list`, `list_share` | Form | |

`SYNO.Core.AppPortal.ReverseProxy` mixes both encodings: `list` is Form, the three mutating methods are
Json. Established by working code against the NAS.

`update` was sent the entry `list` returned, with the new values: on the Virtual DSM 7.2.2, on 2026-12-02, changing
the host name, either port or the protocol kept the rule's UUID, and a host name, port and protocol already held by
another rule were refused with code `4154`, both rules left as they were. `create` refused such a rule with the same
code on 2026-12-03, whatever its internal port.

A port declared in a package's `.sc` file (`dst.ports`, a range included) is refused to `create` as a rule's frontend
port, with code `4155`, and accepted as its backend port: measured on 2026-12-12 with `64000:64099/tcp` declared, a
frontend on 64050 refused and one on 64150 accepted in the same run, and both accepted once the declaration removed.

`servicetool --conf-port-conflict-check --tcp <port>` writes one line per service declaring the port, tab-separated
fields with the `.sc` section name last and the line ending right after it (`od -c`): `IsConflict: true`, `Port: 64000`,
`Protocol: tcp`, `ServiceName: adwh_http`;
a free port gives one line with `IsConflict: false` and `ServiceName: (null)`. Measured on 2026-12-12 with two probe
`.sc` files added beside this package's, and as the package user. It never reports a process merely listening.

`frontend.acl` holds the UUID of a Login Portal access control profile, or `null`. An `update` whose frontend left it
`null` removed the profile from the rule (measured on 2026-12-04): the application copies the frontend it listed.

## `SYNO.Core.User.get` is administrator-only

Calling it as a non-administrator returns error code `105` (permission denied) rather than a result.
This is the application's **entire** administrator check — there is no other one. `DsmSession` validation
therefore fails closed: any error, including a transport failure, is treated as not-an-administrator.

Consequence: do not relax that call, do not add a fallback path, and do not swap it for a cheaper API
without replacing the privilege check first.

## What a session may do depends on how it was opened

Measured on the Virtual DSM 7.2.2 on 2026-12-25 and 2026-12-30, with an administrator's right password each time:

- **By version.** A session opened by `login` version 6 is refused every change to accounts (`105`), not to shared folders'
  permissions; one opened by version 7 is refused neither. Version 7 answers the device token as `device_id`, where version
  6 answered `did`; it is the same token, presented back the same way.
- **By address.** `SYNO.Core.User` `create` answers `105` to a session opened from `127.0.0.1` or `::1`, whatever the
  version, token, or `X-Forwarded-For`; opened from the NAS's own network address, the same session creates the account.
  Only the login's source counts: the destination may stay `127.0.0.1` with the socket bound to the network address, and
  the calls that follow may come from loopback. Undocumented, so possibly deliberate: DSM may change it. DSM's check of a
  session's address (`skip_ip_checking` of `SYNO.Core.Security.DSM`, error `150`) does not see it: with the check on and
  off, sessions opened from another machine, from loopback and from the NAS's address were each accepted from loopback,
  from that address and from `127.0.0.2`.
- **What loopback keeps.** A session opened there still creates and deletes tasks (`SYNO.Core.EventScheduler`), sets
  entries on folders (`SYNO.Core.ACL`) and lists an account's shared folders.
- **Auto Block** exempts loopback, but not the NAS's own address: refused with `407` after about nine wrong passwords. The
  password is therefore checked from loopback first.
- **2-step verification.** A wrong password answers `400`, with a code or without; the right one without a code, `403`; a
  code serves once, and again answers `404`. DSM's Account Protection never counts a missing code; it counts each wrong
  one, and the fifth locks the account (`401` from then on, the right password and code included). An account
  enrolled through `SYNO.Core.OTP` (`save_mail`, `get_qrcode`, `auth_tmp_code`) signed in so, and its session created an
  account.

## A site's account, its shared folders and its task

Measured on the Virtual DSM 7.2.2 on 2026-12-24, 2026-12-25 and 2026-12-30. Every value of `SYNO.Core.EventScheduler` is JSON,
strings quoted: raw, DSM refuses them (`117`). The other two take theirs raw, but for what begins as a number does:
`SYNO.Core.User` answers `3103` to a password in `4E7…`, `7+…` or `12E…`, a description `1e5` and an account named
`12345`, `4e7essai` or `7.5essai`, `get` included, and takes them all quoted. DSM's log says "is not match it's type". On
DSM 7.4 a sign-in goes through with the name quoted (the maintainer's NAS).
`SYNO.API.Auth` takes the same names and passwords raw.

- **Accounts.** `create` with `expired` `now` makes a disabled account and answers its `uid`; a name taken answers `3107`.
  `delete` takes a list of names. DSM's Task Scheduler runs a disabled account's tasks all the same. A description of 150
  characters is kept; in `/etc/passwd`, whose fields a colon separates, DSM writes one as `;,`. It replaces that file in
  one step: over 5 million reads during three creations and three deletions, none missed an account.
- **"No access"** (`set_by_user_group` with `is_deny` `true`) puts a refusal at the share's root that wins over the groups'
  rights, `users` included, and forbids passage too: never on the share holding the site. An account's permissions have
  to go before it: afterwards they stay on the folders as entries naming nobody (`user::`). `list_by_user` of a missing
  account answers `3300`. An encrypted shared folder that is locked cannot be set (`3302`), nor can one that does not
  exist (`402`). DSM goes through the list in order and stops there: those before it are set, those after it keep what
  they had, and `errors.fail_share` names it. The code tells the cause, not that name: for a missing account
  `set_by_user_group` answers `3300` and names the first of the list. `list_by_user` still tells the `is_deny` of a
  locked folder, and leaves out one whose directory is gone from the volume (`3302` too, if asked for).
- **Tasks.** `create` refuses a name taken (`117`, `DUPLICATE_PRIMARY_KEY`), `set` replaces; `get`, `run` and `delete`
  answer success for a task that is not there. `owner` maps the uid to the name. An event `bootup` runs at each start of
  the NAS. DSM hands the script to a plain `sh -c`, never a login shell: nothing of the account's own (`.profile`,
  `.bashrc`) is read before it.
- **A root task.** An administrator's session cannot create one, or change one and leave it root's
  (`SYNO.Core.EventScheduler`: `117`; `SYNO.Core.EventScheduler.Root`: `152`). `SYNO.Core.User.PasswordConfirm` `auth`,
  version 2, answers a `SynoConfirmPWToken` for the password, which `.Root` `create` and `set` take; it serves more than
  once. `get`, `run` and `delete` of a root task take the plain session.
- **What a script may hold.** DSM refuses a `%` (`117`).
- **Where the script and its output go.** DSM changes to the task's owner, then runs
  `sh -c '<script file>' > '<output file>'`: a refusal of either ends the task with code 1 before its first line. By
  default they are in `/run` and in a volume's `@tmp`, open to all. The Task Scheduler's option that saves the results
  (`config_get` and `config_set`, type `esynoscheduler`, `output_path` as `share/folder`) moves both to
  `<folder>/<task>/<time>/`, for every task of the NAS: an account refused that share runs nothing. Found on DSM 7.4.1,
  reproduced on 7.2.2.
- **How a run ended.** `last_exit_info` of `get`: `normal` for 0; `by_signal` with N for a script that exits with code N,
  signal or not.
- **systemd from a root task.** DSM 7.2.2 has systemd 219 and no `systemd-run`; a unit written in `/run/systemd/system`,
  then `daemon-reload` and `start`, runs as a disabled account.
- **systemd 219 stops a unit without waiting** for the processes its main one leaves: once that one has ended, the others
  are killed at once, whatever `TimeoutStopSec`. DSM runs a package as `pkgctl-<package>.service`, whose stop calls the
  package's own script and may take an hour.
- **What a task inherits.** Run by an administrator (`run`, and presumably the button of DSM's Task Scheduler), the script
  gets the environment of the web request: `HTTP_COOKIE` with the administrator's session, `USERNAME`, `LD_PRELOAD` and
  the rest, and an open descriptor, readable and writable, on a memory file the web server's workers share
  (`/tmp/synoscgi_*`, deleted, all zeros). Sending the session as `_sid` in the form changes nothing: DSM sets the cookie
  itself. Any process of the task's account can read that environment while DSM's shell lives. At the NAS's start, none
  of it.
- **Where a task runs.** `run` starts it below the web server's worker: at priority -10, in the systemd group of
  `synoscgi.service`, whose `KillMode` is `control-group`. Restarting that service ends every process a task left behind
  (measured); reloading it, which DSM does by itself, a package installed for instance, ends none. At the NAS's start a task
  runs at priority 0 in the group of `esynoscheduler-bootup.service`, which stays. The other scheduler,
  `SYNO.Core.TaskScheduler`, runs a task the same way, and refuses to create one for a disabled account (`117`,
  `Unsupported user` in DSM's log).
- **ACL entries for one account.** `SYNO.Core.ACL` `set` accepts `owner_type` `user`, for a site's account and for the
  package's own. A folder holds 200 entries at most (`synoacltool`: `ACL rule number exceed`), and each site adds two at
  the root of its shared folder, a refusal and its passage: about 97 sites in one shared folder.
- **What a refusal covers.** An account's refusal at a share's root reaches what inherits from it: a subfolder with an
  entry of its own allowing `users` stays open to that account. DSM's "No access" closes the whole share. A folder
  deleted and made again has only what it inherits: the refusal, for the site it belonged to.

## A package's step in Package Center's wizards

Synology's online guide says nothing of the functions a step can hold. Measured on the Virtual DSM 7.2.2 on 2026-12-25;
[SynoCommunity](https://github.com/SynoCommunity/spksrc/pull/7899) reports the same keys working on DSM 6, 7.1 and 7.4.

- **The functions.** `activate_v2` and `deactivate_v2` hold a function's text, braces included, which DSM calls with the step,
  the wizard and, for the second, the button pressed (`next` for the last one too). A `deactivate_v2` that returns `false`
  keeps the step; `goNext(step.nextId)` leaves it from a callback.
- **What they reach.** The wizard's `sendWebAPI` calls DSM with the administrator's session; parameters named in
  `encryption` are sent encrypted.
- **The fields.** DSM hands what they hold to the package's scripts, as environment variables named after their keys: a
  password has to be emptied before the step lets go.
- **The uninstall** of a package with such a step is that one page, whose button is **Uninstall**: nothing can be cancelled
  after it.
- **The same version** installs over itself with **Manual Install**, and shows the upgrade's steps.

## `SYNO.API.Auth.logout` works at version 6

The call returns HTTP 200 and invalidates the SID on the NAS. Established on the deployed NAS
during PR #38; the shape was previously unverified. It ends a session opened at version 7 as well: measured on the
Virtual DSM 7.2.2, the same SID passes `SYNO.Core.User.get` before it and gets `119` after it.

## `SYNO.Core.UserSettings.get` refuses an account that never opened DSM

On the Virtual DSM 7.2.2, on 2026-11-02, an administrator account just created with `synouser --add` was refused
with code `117` on each of its first two sign-ins through the application, while an established account's call
succeeded the same day. Signing in through `SYNO.API.Auth` does not create the settings; opening DSM's desktop
once as that account does, and every later call succeeded. DSM writes them about 3 s after the desktop shows: a
fresh account whose visit ended at once, or after 2 s, had none. The sign-in itself is never affected: until then the
application keeps its default language and formats, and the refusal is a Debug line (event 2000002).

## `SYNO.Core.ACL.set` takes a share path in `dirPaths`, and replaces the explicit entries

Established on the Virtual DSM 7.2.2 on 2026-11-02, by replaying the call with `curl` and reading the result
with `synoacltool -get`.

- **Parameters, as DSM's own permission editor sends them** (`webman/modules/Share/PermissionDialog.js`):
  `file_path` and `files` carry the real path (`/volume1/<share>/<folder>`), `dirPaths` the share path
  (`/<share>/<folder>`; for a file, its parent folder). `rules` lists the entries, `inherited` keeps the
  inherited ones; `acl_recur` comes from an editor checkbox (`acl_privilage_recur`) and was not exercised.
- **A real path in `dirPaths` is accepted and does nothing**: success, a `task_id`, and an unchanged ACL. The
  same call with the share path in `dirPaths` applied the entry within 5 s, explicit on the folder and
  inherited by its files.
- **A share path in `file_path`** is refused at once with code `403`.
- **`rules` is the complete explicit list, not an addition**: an explicit entry present before the call was
  gone after it; inherited entries stayed. The editor reads the ACL and sends every explicit entry back with the
  change.
- **The call is asynchronous**: it returns a `task_id` before the ACL changes.

### How DSM's own editor does it, and how the application now does it

Traced on 2026-11-04 in the browser while File Station's permission editor saved a share root, then replayed:

1. `get` with `type=all`, `file_path` the real path, `include_noname_rules=true`. The answer lists every entry with
   its `level` — 0 for one set on that path, 1 and more for one inherited from that many folders up — its
   `owner_id`, and `is_inherited` for the path itself.
2. `set` with every **level-0** entry sent back as it came, `owner_id` included and `level` left out, the new entry
   added, `inherited` equal to `get`'s `is_inherited` (`false` at a share root). The same call serves a share root
   and a folder.
3. `status` with the `task_id` until `finished` is `true` — 0.2 s for each folder on the Virtual DSM — then `stop`.

Measured details:

- Strings may go unquoted, as `get` and `set` send them; the editor quotes them (`file_path="/volume1/x"`), and both
  work for the four methods. `status` and `stop` quote the `task_id`, which can begin as a number.
- **A permission object missing keys is refused with `403`.** Send all thirteen, as the C# record does.
- **The least a site needs** (checked as the package user with `sudo -u`): passage only (`exe_file`, inherit
  this folder only — `---n` in `synoacltool`) on the shared folder and on each folder in between, and Read
  (`read_data`, `exe_file`, `read_attr`, `read_ext_attr`, `read_perm`, inherited by everything) on the site's
  folder. The application then reads its dll and lists its folder, and can neither list the shared folder nor the
  folder in between, nor read a file in another folder of the share.
- **A folder under Linux permissions** (its ACL removed with `synoacltool -del`, as a copy over SSH leaves it):
  `get` answers `is_acl: false` and lists entries derived from the mode bits — a root-owned `750` folder came back
  as `user:admin` rwx and `group:administrators` rx, `admin` being the real account of uid 1024. The others' bits come as
  `Everyone`, whose `owner_id` is `4294967295`, past a signed 32-bit integer. Writing that list
  back with `set` converted the folder to an ACL that gave the `admin` account root's rights, and the files inside
  kept their Linux modes, so the dll stayed unreadable (measured 2026-11-05). The grant therefore reads every
  folder first and changes none when one of them is not under ACL. A path that is not there answers `6200`.

## `synowebapi` is root-only

`/usr/syno/bin/synowebapi --exec api=<API> method=<method> version=<n> [key=value…]` runs a Web API locally, without
an HTTP session (it reports `runner=SYSTEM_ADMIN`). On the Virtual DSM 7.2.2, on 2026-12-16, the binary was
`-rwx------ root:root`: as root, `SYNO.Core.AppPortal.ReverseProxy` `list` answered; as the package user, the binary
could not even be executed ("Permission denied", for `SYNO.API.Info` too). The lifecycle scripts, which run as the
package user and cannot be declared root (next section), therefore cannot delete the sites' reverse-proxy rules
through it. It stays useful over SSH, as root, as a test oracle.

## A third-party package cannot be granted root

Synology's privilege pages document `run-as` values `package` and `root` for `defaults`, per script (`ctrl-script`)
and per `executable`, with no condition written. On the Virtual DSM 7.2.2, on 2026-12-16, a throwaway noarch package
with an empty payload, each script writing its `id -u`, was installed with `synopkg install`:

| `conf/privilege` | Result |
|---|---|
| `defaults` `package` (control, as this package) | Installed; every script ran as the package user; uninstalled |
| `ctrl-script` `postinst` and `postuninst` `root` | Refused |
| `defaults` `root` | Refused |
| one `executable` `root` | Refused |
| `ctrl-script` with `run-as` `package`, no root at all | Refused |
| `defaults` `root`, and the `ctrl-script` root case, without `thirdparty="yes"` | Refused |

Every refusal was code `319`, "invalid package privilege content", at `prepare_install`, before any script ran. So
an unsigned third-party package can neither run a script as root nor declare `ctrl-script` at all, whatever its
`INFO` says; whether a package signed by Synology may, as Container Manager's root daemon suggests, could not be
tested.

The same run showed that DSM keeps a package's user after its uninstall: the control's user (`AUTH_LOCAL`,
`/sbin/nologin`) was still there, and was removed by hand with `synouser --del` and `synogroup --del`.

## Nothing separates two processes of the package's account

Why hosted sites run as accounts of their own. Measured on the Virtual DSM 7.2.2 (kernel 4.4.302+) on 2026-12-16, with the same throwaway package:

- **Every file is the package user's.** A payload whose folder and file were owned by `root:root` in `package.tgz`
  was installed owned by the package user, who could create, append to and rename them (control: the same payload
  owned by an ordinary user, same result).
- **No user namespaces.** `/proc/self/ns/user` does not exist, and neither `unshare`, `setpriv` nor `bwrap` is
  installed, so no unprivileged sandbox can run a site under another identity.
- **No Yama.** A process of the package user read the admin UI's `/proc/<pid>/environ` and `/proc/<pid>/mem`;
  `nobody` could not. Once the admin UI marks itself not dumpable (`prctl(PR_SET_DUMPABLE, 0)`), its `/proc`
  entries belong to root and both reads are refused.

## Account Protection trusts a client by the `did` cookie

DSM's Account Protection keeps its state in `/var/lib/synosmartblock/db.sqlite`: `token` (a nonce per client, with
its address and user agent), `trust` (the tokens an account trusts), `tfail` and `tjail` (failures and jail of a
trusted token), `ufail` and `ujail` (failures and jail of an account for untrusted clients). Measured on the Virtual
DSM 7.2.2 on 2026-12-16, over loopback, at DSM's default settings:

- Every successful `SYNO.API.Auth` `login` answers a `did`, asked for or not, and, presented nothing, creates a token
  and its trust: the test account had collected 256, one per sign-in through the package.
- Presented back as a `did` cookie, or as the `device_id` parameter, the `did` creates no new token.
- Five wrong passwords from a client presenting no `did` jail the account for untrusted clients (`ujail`, the sixth
  attempt refused with `401`); the right password is then refused to any client presenting none.
- A client presenting its `did` as a cookie still signed in, after 9, 10 or 11 such failures. Through the package
  (0.8.6), the same: the browser that had signed in before signed in again, one that had not was refused.

Measured earlier, on 2026-10-31, with DSM's Auto Block on at its defaults (10 attempts in 5 minutes): Auto Block
exempts loopback. 100 failed logins through the package in 35 s, from 20 simulated client addresses, left its deny
list empty, while the same attempts from a non-loopback address of the NAS were refused with `407` from the 10th on:
DSM never sees a guesser's own address, so only the package's limit, 5 logins a minute and 20 failed
logins an hour per client address, slows one down (the hourly window not measured on the NAS).
That day, 10 failed logins jailed the package's trusted token (`tjail`) and the administrator was refused for
30 minutes. Inferred from the 2026-12-16 measurements, not measured again: the failures carried the `did` cookie the
HTTP client kept from the last login (Transport, above), so DSM counted them against the trusted client itself.

## The new package's `postinst` runs with `UPGRADE`

On an upgrade from 0.8.5 to 0.8.6 on the Virtual DSM 7.2.2 (2026-12-16), the new package's `postinst` and
`postupgrade` both ran, and the bundled archives, which 0.8.6's `postinst` drops unless `SYNOPKG_PKG_STATUS` is `UPGRADE`,
were dropped once, by `postupgrade`.

## A rule's WebSockets need DSM's pair in `customize_headers`

DSM renders each rule through `/usr/syno/share/nginx/Portal.mustache`: every `customize_headers` entry becomes a
`proxy_set_header` line in the rule's `location /`, and `/etc/nginx/nginx.conf` defines `map $http_upgrade
$connection_upgrade` (`upgrade` by default, `close` when the request asks for no upgrade). Measured on the Virtual DSM
7.2.2 on 2026-12-17, with a site answering a WebSocket echo on `/ws`, through DSM's HTTPS frontend:

- A rule without headers, as the package created them until 0.8.6: the site answered `400`, the request having lost
  its `Upgrade` header.
- The same rule after an update that added `Upgrade: $http_upgrade` and `Connection: $connection_upgrade`, then a rule
  created with them: `101 Switching Protocols`, and the echo came back. `proxy_http_version` was `1`, HTTP/1.1.
- The site received the same headers either way: the public host name, `X-Forwarded-For`, `X-Forwarded-Proto` and
  `X-Real-IP`, and `Connection: close` on an ordinary request. The rule's `location /` sets them itself: no
  `proxy_set_header` is inherited from the `http` or `server` level, which a location's own would cancel
  (`/etc/nginx/proxy.conf`, which sets such headers, is included only in DSM's own locations).

## A rule's certificate is a service of that certificate

DSM keeps the binding on the certificate's side. `SYNO.Core.Certificate.CRT` `list` gives each certificate its
`services`, and an HTTPS rule is one of them: `subscriber` is `ReverseProxy`, `service` the rule's UUID and
`display_name` its host name, followed by its port when that is not 443. Measured on the Virtual DSM 7.2.2 on
2026-12-22, with rules this package created:

- A new rule gets the certificate that is DSM's default (`is_default`), even when another one is issued for exactly
  its host name.
- An `update` that changes the host name or the port keeps the binding, the UUID staying the same.
- An `update` to HTTP takes the rule out of every certificate, and one back to HTTPS gives it the default: DSM does
  not remember the earlier choice.
- Deleting a certificate a rule uses is accepted: the rule goes to the default and the site stays served.
- Making another certificate the default moves no service.

DSM's *Certificate > Settings* screen moves a rule with `SYNO.Core.Certificate.Service` `set`, captured from the
browser: `settings` is one JSON field, an array of `{ "service": …, "old_id": …, "id": … }` where `service` is the whole
object `list` gave. The application sends the same, the object unchanged. nginx then served the chosen certificate for
that host name (`openssl s_client -servername`).

**`set` answers `success: true` for a certificate id it does not know**: nothing changes, and `data.err_settings` lists the
refused setting. Success alone proves nothing.

`SYNO.Core.Certificate` `import` takes a multipart upload, not used by the application. Sent `as_default=false`, it made
the import DSM's default; with `as_default` empty it did not. `valid_till` is OpenSSL's text, `Oct 27 14:45:29 2027 GMT`;
OpenSSL pads a one-digit day with a space, which no certificate on that DSM showed. What makes DSM set `is_broken`, and
whether it assigns such a certificate, is unknown.

On DSM 7.4 the maintainer used the site dialog on 2026-12-25: it listed the certificates, and the one chosen was
assigned. The rest of this section, the refused setting included, has not been measured there.

## nginx waits 60 s for the admin UI

DSM includes the package's `/adwh` alias (`conf.d/alias.*.conf`) in its server blocks, which set a longer
`proxy_read_timeout` only in DSM's own locations (`3600s`, socket.io; measured in `/etc/nginx/nginx.conf` on the
Virtual DSM 7.2.2, 2026-12-16): the alias got nginx's 60 s default until it set its own. (The link to the alias
measured on 2026-12-20 is named `dsm.pkg-static.AskylWebHosting-<n>.conf`, and `nginx.conf` includes `conf.d/dsm.*.conf`
there: see the next section.)

## How DSM installs the `/adwh` alias, and what it forwards

Measured on the Virtual DSM 7.2.2 on 2026-12-20, with a pre-release build of 0.9.0 installed, as root over SSH:

- **The copy.** The `web-config` resource (`nginx-static-config`, type `dsm`) copies `etc/adwh-alias.conf` to
  `/usr/local/etc/nginx/conf.d-available/<uuid>.w3conf`, a regular file, 644 `root:root`, byte-identical to the
  package's. Its date was the last install or upgrade; about ten package starts that day left it untouched.
- **The link follows the package's state.** `synopkg start` creates
  `/usr/local/etc/nginx/conf.d/dsm.pkg-static.AskylWebHosting-<n>.conf`, a link to that copy; `synopkg stop` removes the
  link and keeps the copy. `/etc/nginx/conf.d` links to `/usr/local/etc/nginx/conf.d`, and `nginx.conf` includes
  `conf.d/dsm.*.conf` in DSM's two default servers (`server_name _`, its HTTP and its HTTPS port).
- **DSM reloads nginx on both**, through `systemctl reload nginx`, whose `ExecReload` is
  `/usr/syno/bin/synow3tool --nginx=reload`; the reload loads the copy as it stands. Right after a stop, `/adwh/probe`
  answered DSM's `404` and nothing reached a listener on port `64000`: while the package is stopped, nginx forwards
  nothing to whatever holds that port.
- **nginx** runs as `nginx -c /etc/nginx/nginx.conf.run`, identical to `nginx.conf` there, version 1.23.1, built
  without an HTTP/3 module (its build options read on the instance).
- **Every cookie the browser sends reached the port.** DSM's `id` and `did` have `path=/`, so a browser sends them to
  `/adwh` too. Through the alias as it stood before the fresh review, a listener on `127.0.0.1:64000` that logged header and cookie
  names received `id`, `did`, `_SSID` and the package's own three cookies; two HTTP/2 `cookie` headers arrived merged
  into one. Other headers: `Host`, `X-Real-IP`, `X-Forwarded-For`, `X-Forwarded-Proto`, `X-Forwarded-Host`,
  `Connection` and the client's own.
- **A `set`/`if` filter works there.** The alias is included in a `server` block, where `map` is not allowed. With
  regex captures building the `Cookie` header at the top of its `location`, `nginx -t` passed and the same listener
  received only `__Host-ADWH.Session`, `ADWH.Device` and `.AspNetCore.Antiforgery.<suffix>`, in every combination
  tried: look-alike names such as `xADWH.Device` and DSM's cookies stayed out, a request carrying only DSM's cookies
  arrived with no `Cookie` header, and the two merged HTTP/2 headers were filtered the same way. Only names were
  logged, not values. The package ships that filter (`technical-architecture.md`, *Nginx Reverse Proxy Integration*); its
  final file, with the `Host` fallback, passed `nginx -t` on the same instance, the installed copy swapped in and
  restored byte for byte.

Every change was undone: the copy restored from a `cp -p` copy and compared with `cmp`, `nginx -t` passing and nginx
reloaded, the hand-made link removed, and `synopkg start` recreating its own.

## DSM logs the account of a failed loopback login

A wrong password sent to `SYNO.API.Auth` from `127.0.0.1` is written to DSM's connection log
(`/var/log/synolog/.SYNOCONNDB`) with the account: "User [<account>] from [127.0.0.1] failed to sign in to [DSM] via
[password] due to authorization failure" (Virtual DSM 7.2.2, 2026-12-16). The package's own log therefore needs not
repeat it.

## No package resource manages reverse-proxy rules

`libsynopkg.so.1` holds the resource keys DSM knows: 26 on the Virtual DSM 7.2.2, on 2026-12-16 (extracted with
`grep -ao`; all 11 keys used by the installed packages were among them). The web-related ones are `web-config`,
`certificate-config` and `webapi-desc`, and `web-config` comes in two forms: `nginx-static-config`, this package's
`/adwh` alias, and `app-portal`. None manages reverse-proxy rules.

`app-portal`, used by File Station only on that instance, is a JSON (application name, app id, alias, one `fqdn`,
`alternatePort` for HTTP and HTTPS, `https.hsts` and `http2`, root, index) and a nginx mustache of locations, which
DSM copies to `/usr/syno/etc/www/app.d/` and removes with the package: the Login Portal application portal of a
package's own interface, one host name rather than a list. Not tried for this package's interface.

## Web Station will not create a proxy service for a third-party package

Measured on 2026-12-16 with Web Station 4.3.1 and Container Manager 24.0.2 installed on the Virtual DSM by the
maintainer for the purpose, then removed:

- `SYNO.WebStation.WebService.Service` (`check`, `create`, `list`, `remove`, `update`) and
  `SYNO.WebStation.WebService.Portal` (`create`, `list`, `remove`, `update`) exist, on `entry.cgi`, version 1, Json,
  and are as unpublished as `SYNO.Core.AppPortal.ReverseProxy`.
- Over HTTPS with an administrator's session, `check` of a static service built as Web Station's interface builds it
  answered code `1022`, while every `reverse_proxy` service to a loopback port made the handler fail with an HTML
  error page: with or without the optional proxy fields, with `category` set to this package, and as
  `reverse_proxy_package`. As root, `synowebapi --exec` crashed (`std::out_of_range`) on `check` and `create` and
  answered `list`.
- Container Manager does create one `reverse_proxy` service per project, to `http://127.0.0.1:<port>`, named
  `Docker-Project-<name>`, from its daemon `docker_event_watcherd`, which runs as root and calls
  `/var/packages/WebStation/target/tools/synowebservice`. That tool is setuid root and world-executable, yet as the
  package user `service register` and `service remove-by-service` answered "Permission denied" (exit 255), while as
  root the same commands printed their usage.
- Cost while installed: Web Station about 4.5 MB RSS (`multiwatch` and four `fcgiwrap`), Container Manager about
  34 MB (`dockerd` and `containerd`).

## Unpublished APIs are a ground for rejection from Package Center

Synology's Package Developer Guideline lists, among the reasons to reject or remove a package, the use of an API
that is not included in the Synology Dev Center. Ten of the APIs in use are unpublished: `SYNO.Core.AppPortal.ReverseProxy`, which publishes every site,
`SYNO.Core.User`, the administrator check and the sites' accounts, `SYNO.Core.Share.Permission`, what those accounts
may reach, `SYNO.Core.EventScheduler`, `SYNO.Core.EventScheduler.Root` and `SYNO.Core.User.PasswordConfirm`, the task
that starts them, `SYNO.Core.ACL`, `SYNO.Core.UserSettings`, and `SYNO.Core.Certificate.CRT` and
`SYNO.Core.Certificate.Service`, a site's certificate; the others are in the File Station API Guide.
Read on 2026-12-16.
Asked through its developer application form whether published alternatives exist and whether such a package can be
accepted, Synology answered on 2026-12-18 that it is not accepting new partnership applications and offers dedicated
technical support to existing development partners only, pointing to its public developer documentation and keeping
the inquiry on file; the questions went unanswered.

## Error codes

Codes shared by several APIs:

- `-4` — authentication failed (invalid or expired SID). Any API can return it.
- `105` — insufficient privilege. Returned by administrator-only APIs such as `SYNO.Core.User`.
- `119` — no session: the request presents no SID DSM reads (measured with a `_SSID` cookie, above).

## Open questions

- Whether the `Form` vs `Json` split on other `SYNO.Core.*` APIs follows a rule, or is per-method
  accident. Currently only known empirically, one method at a time.
- Version ceilings per API. The handshake response carries `MinVersion`/`MaxVersion` for every API, but
  nothing reads them — each parameters class hardcodes its own `Version`, and the reported range has
  never been recorded from a real NAS.

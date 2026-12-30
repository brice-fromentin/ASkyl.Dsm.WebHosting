# ASkyl.Dsm.WebHosting

![.NET 10](https://img.shields.io/badge/.NET-10.0-blue?logo=dotnet)
![DSM 7.2+](https://img.shields.io/badge/DSM-7.2%2B-orange)
![Architectures](https://img.shields.io/badge/Arch-x64%20%7C%20ARMv7%20%7C%20ARMv8-success)
![License](https://img.shields.io/badge/License-GPLv3-blue.svg)

A modern .NET web application hosting manager tailored for Synology DSM 7.2+.

**User guide:** the [wiki](https://github.com/brice-fromentin/ASkyl.Dsm.WebHosting/wiki) covers installation, hosting a
website, runtimes, logs and troubleshooting.

## 📦 Installation

**Prerequisites:** Synology DSM 7.2+, a `.spk` built as below, and TCP ports **64000 to 64099** free: the package
reserves them, its interface on 64000 (on the NAS itself only) and each site on one of the others.

### Build the Package

From the repository root, run:

```bash
./src/scripts/build-spk.sh
```

The `.spk` package will be output to the `dist/` folder. Requires `curl`, `tar`, `dotnet`, `jq`, `shasum`, `pigz`.

### Install on DSM

1. Open **Package Center** in DSM
2. Click **Manual Install**
3. Select the `.spk` file from `dist/`
4. Follow the installation wizard: DSM asks for your password there, to create the scheduled task that starts the sites

The interface then appears in DSM's main menu as **ASkyl Web Hosting**, for administrators only.

Each hosted site runs under a DSM account of its own, disabled for signing in, which reads and writes in the site's
folder and is refused the NAS's other shared folders. The wiki's [Known Limitations](https://github.com/brice-fromentin/ASkyl.Dsm.WebHosting/wiki/Known-Limitations#security)
says what a site can still do.

After an upgrade from 0.9.1 or older, delete each site and add it again: those have no account to run under. From 0.8.6 or
older, the upgrade starts from scratch: no site, only the bundled runtime. Read the wiki's
[Installation and Upgrade](https://github.com/brice-fromentin/ASkyl.Dsm.WebHosting/wiki/Installation-and-Upgrade) page
first.

---

## 🚀 Overview

`ASkyl.Dsm.WebHosting` provides a lightweight management interface directly integrated into Synology DiskStation Manager to deploy, configure, and monitor .NET-based web applications.

### Key Architecture Features

* **Framework:** Powered by **.NET 10** (`net10.0`).
* **UI Stack:** Built as a **Blazor Web App using the Interactive Server render mode**, utilizing Microsoft **FluentUI** components.
* **Security:** the DSM session stays on the server; the browser only holds Strict, HttpOnly, Secure cookies, and only
  DSM administrators can sign in.
* **Light on the NAS:** the interface runs on the server over one WebSocket per open tab, with no .NET runtime for the
  browser to download, and each site runs as a native process behind DSM's own reverse proxy.
* **Isolated sites:** each site runs under its own disabled DSM account, started by DSM itself, and
  cannot open the files of the interface, of the other sites or of the NAS's other shared folders.
* **Multi-Arch Support:** Actively tested on `x64` architectures; built and packaged to support `armv7` and `armv8` systems.

---

> **Note:** This project also serves as an experimental sandbox for evaluating AI-driven coding assistants in professional .NET ecosystem developments.

## 🤝 Contributing

External contributions are limited to translations: see [CONTRIBUTING.md](CONTRIBUTING.md).

---

## 🛠️ Roadmap & TODO

### 📦 Macro Features

* [ ] **Certificate Management:** An HTTPS site can be given any of the certificates DSM holds, from its own dialog.
  Still to do: automated SSL/TLS certificate handling for reverse proxy configurations.
* [ ] **Advanced Logging:** Each hosted application's `stdout` and `stderr` go to a log file of its own.
  Still to do: real-time viewing.
* [ ] **Prepare for Uninstall:** one action in the interface that, with the administrator's session, offers a file an
  import can rebuild everything from, then removes every site with its reverse-proxy rule, its DSM account and
  its folder access. On a real uninstall (never an upgrade) the package refuses to go on while a site remains, pointing
  to that action, with a way out when the interface cannot start.
* [ ] **Deployment Pipelines:** Support direct application deployment from compressed packages (.zip/.tar.gz).
* [ ] **Auto-Restart on Assembly Change:** Detect overwritten assemblies and automatically restart the affected website.
* [ ] **Submit to Synology Package Center:** Get the package reviewed and listed in the official Synology repository.
  On hold: Synology answered on 2026-12-18 that it is not accepting new partnership applications and offers dedicated
  technical support to existing development partners only. Its developer program, which leads to Package Center,
  starts with that application, so, as we read it, a new package has no way in for now. Its guideline would also
  reject a package using an API outside its Dev Center, and publishing sites, the administrator check, the
  sites' accounts and their folder access rely on unpublished `SYNO.Core` APIs.

### 🐛 Micro & Edge Cases

* [ ] **Uninstalling a preview runtime:** a preview numbers its .NET runtime apart from its ASP.NET Core (no stable
  release does), and the uninstall looks for both under the ASP.NET Core number, so the .NET runtime stays on disk.

### 🧪 Technical & Quality Assurance

* [ ] **Integration Testing:** Implement comprehensive test suites for `DownloaderService`.

### 🏗️ Improvements

* [ ] **Site Editing in a Side Panel:** evaluate Fluent's drawer, the admin-console pattern, against the site dialog for adding and editing a site.
* [x] **Blazor Server instead of WebAssembly:** evaluated against the least-overhead goal and adopted in 0.9.0: the
  admin UI runs as Interactive Server, with no .NET runtime for the browser to download and one set of services
  instead of the client's HTTP proxies; a circuit per tab measured no heavier on the NAS than the WebAssembly client
  (spike, one run).
* [ ] **Health Checks:** real website liveness — a site counts as running purely because its process exists, so one
  that has wedged still reports healthy. Plus a `/health` endpoint; DSM connectivity is already diagnosed on the login page.
* [ ] **Configuration Migration:** Version `websites.json` schema, migration tool, backup/restore
* [ ] **Multi-Language E2E Testing:** Validate localization across all supported cultures

### 🚫 Out of Scope

* **Web Station and Container Manager:** sites run as native processes behind DSM's reverse proxy, the lightest
  option on a NAS.

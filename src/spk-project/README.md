# Askyl DSM Web Hosting - Synology SPK Package

This directory contains the complete structure for creating a Synology package (.spk) for the Askyl DSM Web Hosting application.

**Author:** Brice FROMENTIN  
**Maintainer:** Brice FROMENTIN  
**Target DSM:** 7.2+

## Overview

Askyl DSM Web Hosting is a .NET web hosting management system designed to run on Synology NAS devices. This package provides:

- .NET web application listening on `127.0.0.1:64000` only, in the TCP range `64000`–`64099` the package reserves
- Reached through DSM's own nginx at `/adwh`, on DSM's HTTP or HTTPS port, by the `adwh-alias.conf` alias
- Automated service management and port configuration

## Package Structure

```text
spk-project/
├── INFO                            # Package metadata and configuration
├── package.tgz                     # Application files archive (auto-generated)
├── scripts/                        # Lifecycle management scripts
│   ├── preinst                     # Pre-installation script
│   ├── postinst                    # Post-installation script
│   ├── preuninst                   # Pre-uninstallation script
│   ├── postuninst                  # Post-uninstallation script
│   ├── preupgrade                  # Pre-upgrade script: stop, port check
│   ├── postupgrade                 # Post-upgrade script: port registration refresh
│   ├── start-stop-status           # Service control script
│   ├── start-sites.sh              # What DSM's scheduled task runs as root: starts each site as its own account
│   ├── adwh-site@.service          # The systemd unit it starts, one instance per site
│   └── common-functions.sh         # Shared functions library
├── conf/                           # SPK configuration files
│   ├── privilege                   # User privilege configuration
│   └── resource                    # Resource allocation (ports, nginx)
├── wizard/                         # The step added to Package Center's wizards (built into WIZARD_UIFILES)
│   ├── task-check.js               # Installation, upgrade: passes by itself when DSM has the task already
│   ├── task-save.js                # Installation, upgrade: creates the task with the administrator's password
│   ├── task-delete.js              # Uninstall: deletes the task
│   ├── steps.jq                    # Puts the step together
│   └── texts.json                  # Its texts, in English and French
├── package/                        # Application content (packaged to package.tgz)
│   ├── bin/                        # Run on the NAS by its path under target/bin
│   │   ├── dotnet                  # Keeps `dotnet` on PATH over SSH, through /usr/local/bin
│   │   └── site.sh                 # A site's keeper: runs it as its own account, on the interface's orders
│   ├── etc/                        # Configuration files
│   │   ├── adwh-alias.conf         # Nginx alias /adwh → 127.0.0.1:64000
│   │   └── adwh.sc                 # Port configuration file
│   ├── ui/                         # DSM main menu entry (dsmuidir)
│   │   ├── config                  # Menu entry: title, icon, URL
│   │   └── images/icon.png         # Menu icon
│   ├── runtimes/downloads/         # Bundled ASP.NET Core archives (filled by the build); postinst replaces
│   │                               # runtimes/ with a link to var/runtimes once the matching one is extracted
│   └── admin-ui/                   # Published .NET application files
├── PACKAGE_ICON.PNG                # 72x72 package icon
├── PACKAGE_ICON_256.PNG            # 256x256 high-res icon
└── LICENSE                         # Package license
```

## Key Features

### DSM Integration

- **Admin Link**: DSM main menu entry from `ui/config`, opening `adwh` on DSM's own address
- **Service Control**: Integrated start/stop/status management through DSM

### Network Configuration

- **Ports 64000–64099**: declared in `adwh.sc` with `port_forward="no"`, which `postupgrade` makes DSM reread; 64000
  for the .NET application, loopback only, the others for the hosted sites. Installation and upgrade refuse while
  another service holds 64000
- **`/adwh`**: on DSM's own HTTP/HTTPS ports, through its nginx and certificate

### Security Features

- TLS and its certificate are DSM's own: the package configures none
- Signing in needs HTTPS, since the session cookies are Secure; opened over HTTP, the login page offers HTTPS
- X-Frame-Options, X-Content-Type-Options, Referrer-Policy and a Content Security Policy on the application's
  responses; no HSTS, which would cover DSM's whole host name on every port: DSM's own setting decides

## Building the Package

Use the provided build script to create the SPK package:

```bash
# From the repository root
./src/scripts/build-spk.sh
```

The generated `.spk` file will be available in the `dist/` directory.

## Installation

1. Upload the generated `.spk` file to your Synology NAS via Package Center
2. Install the package through DSM's Package Center: its wizard asks for your DSM password, to create the scheduled task
   that starts the sites. `synopkg install` shows no wizard, so no site starts until the package is installed over it from
   Package Center
3. Access the application via the DSM menu item "ASkyl Web Hosting"
4. The application is available at `/adwh` on DSM's own address, such as `https://YOUR_NAS_IP:5001/adwh`

## Technical Requirements

- **DSM Version**: 7.2 or higher
- **Architecture**: armv7, armv8 and x86_64 (`arch` in `INFO`)
- **Ports**: 64000–64099, on the NAS itself only
- **Services**: nginx reloaded when the package starts or stops (`startstop_restart_services`), so `/adwh` follows it

## Configuration Files

### INFO

Contains package metadata, port configuration, and DSM integration settings. It has no `version=` line: `build-spk.sh` adds the `<Version>` of `Directory.Build.props` to the INFO it packages.

### conf/resource

Defines nginx configuration and port allocation for the Synology resource manager.

### package/etc/adwh.sc

Port service configuration file following official Synology documentation for firewall and port forwarding integration.

## Environment Variables

The package scripts use various environment variables for configuration and Synology DSM integration:

### Synology Package Variables (Automatically Set)

| Variable | Description | Example Value |
|----------|-------------|---------------|
| `SYNOPKG_PKGNAME` | Package name as defined in INFO file | `AskylWebHosting` |
| `SYNOPKG_PKGDEST` | Package installation directory | `/var/packages/AskylWebHosting/target` |
| `SYNOPKG_PKGVAR` | Package variable data directory, the real path behind `/var/packages/AskylWebHosting/var` | `/volume1/@appdata/AskylWebHosting` (DSM 7.2.2) |
| `SYNOPKG_DSM_ARCH` | Target DSM architecture | `x86_64` |
| `SYNOPKG_PKG_PROGRESS_PATH` | Installation progress file path | `/tmp/synopkg_progress.XXXXX` |
| `SYNOPKG_TEMP_LOGFILE` | Temporary log file for user messages | `/tmp/synopkg_temp.log` |

### Package-Defined Variables

| Variable | Description | Default Value | Usage |
|----------|-------------|---------------|-------|
| `PACKAGE_DIR` | Package installation directory | `$SYNOPKG_PKGDEST` or `/var/packages/AskylWebHosting/target` | Application files location |
| `VAR_DIR` | Package variable data directory | `$SYNOPKG_PKGVAR` or `/var/packages/AskylWebHosting/var` | `websites.json`, runtimes, logs, PID file: kept by an upgrade, emptied by an uninstall |
| `LOG_FILE` | Default log file path | `$VAR_DIR/logs/install.log` | Installation and upgrade logs |

### Application-Specific Variables

| Variable | Description | Value | Usage |
|----------|-------------|-------|-------|
| `ASPNETCORE_URLS` | .NET application binding | `http://127.0.0.1:$ADMIN_UI_PORT` (64000) | Loopback only, behind nginx's `/adwh` |
| `ADWH_VAR_DIR` | The application's state folder | `$VAR_DIR` | `websites.json` and the Serilog logs, kept across upgrades |
| `APP_DIR` | Application directory | `$PACKAGE_DIR/admin-ui` | .NET application files |
| `APP_NAME` | Application executable name | `Askyl.Dsm.WebHosting.Ui` | Main DLL name |
| `PID_FILE` | Service process ID file | `$VAR_DIR/admin-ui.pid` | Process management |
| `SERVICE_LOG_FILE` | Service control logs | `$VAR_DIR/logs/service.log` | Start/stop operations |
| `APP_LOG_FILE` | Application output logs | `$VAR_DIR/logs/application.log` | .NET app stdout/stderr |

### Usage Examples

```bash
# Access package directory
echo "Application files in: $PACKAGE_DIR/admin-ui"

# Check variable directory
ls -la "$VAR_DIR/logs/"

# Update installation progress (in scripts)
update_progress 0.5 "Installing .NET runtime"

# Log to specific file
log_info "Custom message" "/path/to/custom.log"
```

## Development Notes

- All service and configuration files are centralized in `package/etc/`
- The package uses official Synology APIs and follows DSM developer guidelines
- No custom DSM UI components: a DSM main menu entry from `ui/config`

## References

- [Official Synology Developer Guide](https://help.synology.com/developer-guide/)
- [Synology Package Structure](https://help.synology.com/developer-guide/synology_package/introduction.html)
- [DSM Integration Guide](https://help.synology.com/developer-guide/integrate_dsm/integration.html)
- [Port Configuration](https://help.synology.com/developer-guide/integrate_dsm/ports.html)

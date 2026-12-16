#!/bin/bash

# Common functions for SPK package scripts
# Usage: source "$(dirname "$0")/common-functions.sh", after `set -euo pipefail`: every script stops at a command that
# fails unless it says otherwise, so DSM's optional variables are read with a default, and a pipeline that may stop
# reading early (head, grep -q) is avoided, its writer's SIGPIPE failing it under pipefail

#region Environment Variables

PACKAGE_DIR="${SYNOPKG_PKGDEST:-/var/packages/AskylWebHosting/target}"
VAR_DIR="${SYNOPKG_PKGVAR:-/var/packages/AskylWebHosting/var}"
LOG_FILE="${LOG_FILE:-$VAR_DIR/logs/install.log}"

#endregion

#region Core Logging Functions

# Centralized logging function with timestamp and level formatting
# Usage: log_to <level> <message> [destination_file]
log_to() {
    local level="$1"
    local message="$2"
    local logfile="${3:-$LOG_FILE}"
    # Best effort: preinst runs before anything created var/logs, and a log that cannot be written must not stop the
    # script it reports on
    { mkdir -p "$(dirname "$logfile")" && echo "$(date '+%Y-%m-%d %H:%M:%S')	$level	$message" >> "$logfile"; } 2>/dev/null || true
}

# Logging functions with standardized levels and optional destination
# Usage: log_info <message> [destination_file]
log_info() {
    log_to "[INF]" "$1" "${2:-}"
}

log_warning() {
    log_to "[WRN]" "$1" "${2:-}"
}

log_error() {
    log_to "[ERR]" "$1" "${2:-}"
}

log_fatal() {
    log_to "[FTL]" "$1" "${2:-}"
}

#endregion

#region Debug Logging (Beta Mode Support)

# Initialize beta mode detection (static-like variable)
_init_beta_mode() {
    if [ -z "${_BETA_MODE_INITIALIZED:-}" ]; then
        local info_file="$(dirname "$(dirname "$0")")/INFO"
        if [ -f "$info_file" ] && grep -q '^beta="yes"' "$info_file" 2>/dev/null;
        then
            _IS_BETA_MODE=true
        else
            _IS_BETA_MODE=false
        fi
        _BETA_MODE_INITIALIZED=true
    fi
}

log_debug() {
    local message="$1"

    # Initialize beta mode detection only once
    _init_beta_mode

    if [ "$_IS_BETA_MODE" = "true" ]; then
        # Beta mode: use separate debug log file
        { echo "$(date '+%Y-%m-%d %H:%M:%S')	[DBG]	$message" >> /tmp/adwh-debug.log; } 2>/dev/null || true
    else
        # Release mode: use standard logging system
        log_to "[DBG]" "$message" "$LOG_FILE"
    fi
}

#endregion

#region Package Installation Progress

# Update package installation progress
# Usage: update_progress <progress_value> [description]
# progress_value: float between 0.0 and 1.0 (e.g., 0.5 for 50%)
# description: optional description for logging
update_progress() {
    local progress="$1"
    local description="${2:-}"

    if [ -n "${SYNOPKG_PKG_PROGRESS_PATH:-}" ] && [ -n "$progress" ]; then
        if flock -x "$SYNOPKG_PKG_PROGRESS_PATH" -c "echo $progress > \"$SYNOPKG_PKG_PROGRESS_PATH\"" 2>/dev/null;
        then
            if [ -n "$description" ]; then
                log_debug "Progress updated to $(awk "BEGIN {printf \"%.0f%%\", $progress * 100}") - $description"
            else
                log_debug "Progress updated to $(awk "BEGIN {printf \"%.0f%%\", $progress * 100}")"
            fi
        else
            log_debug "Failed to update progress to $progress"
        fi
    fi
}

#endregion

#region Synology Package Center Integration

# Log to Synology Package Center temp file for user-facing messages
log_temp() {
    local message="$1"
    if [ -n "${SYNOPKG_TEMP_LOGFILE:-}" ]; then
        echo "$message" > "$SYNOPKG_TEMP_LOGFILE"
    fi
}

# Log fatal error with both technical and user-facing messages
log_fatal_with_temp() {
    local technical_message="$1"
    local user_message="$2"
    log_fatal "$technical_message"
    log_temp "$user_message"
}

#endregion

#region Log File Management

# Start logging for script execution
# Usage: start_log <script_name> [logfile]
start_log() {
    local script_name="$1"
    local logfile="${2:-$LOG_FILE}"

    # Create log directory
    mkdir -p "$(dirname "$logfile")"

    # Set global LOG_FILE for subsequent calls
    LOG_FILE="$logfile"

    # Log start message
    log_info "-------------------- STARTING $script_name --------------------"
}

#endregion

#region File Management

BACKUP_DIR="$VAR_DIR/upgrade-backup"

# Backup file to upgrade-backup directory with logging
# Usage: backup_file <source_file>
backup_file() {
    local source="$1"
    local filename=$(basename "$source")
    local backup_file="$BACKUP_DIR/$filename"

    # Create backup directory if it doesn't exist
    mkdir -p "$BACKUP_DIR"

    if [ -f "$source" ]; then
        cp -f "$source" "$backup_file" && log_info "Backed up $source to $backup_file" || log_error "Failed to backup $source"
    else
        log_info "No file to backup at $source"
    fi
}

# Restore file from upgrade-backup directory with logging
# Usage: restore_file <target_file>
restore_file() {
    local target="$1"
    local filename=$(basename "$target")
    local backup_file="$BACKUP_DIR/$filename"

    if [ -f "$backup_file" ]; then
        if [ -f "$target" ]; then
            log_info "Target $target already exists, overwriting with backup"
        fi
        
        cp -f "$backup_file" "$target" && log_info "Restored $target from $backup_file" || log_error "Failed to restore $target"
    else
        log_info "No backup file found at $backup_file"
    fi
}

#endregion

#region .NET Runtime Management

# Prints the name of the bundled runtime archive matching the OS architecture; fails on any other.
runtime_archive_name() {
    case "$(uname -m)" in
        x86_64|amd64) echo "aspnetcore-runtime-linux-x64.tar.gz" ;;
        aarch64|arm64) echo "aspnetcore-runtime-linux-arm64.tar.gz" ;;
        armv7l|armv7) echo "aspnetcore-runtime-linux-arm.tar.gz" ;;
        *) return 1 ;;
    esac
}

# Prints the ASP.NET Core version a runtime archive holds, nothing when it cannot be read. awk reads the whole listing:
# a reader stopping at the first match would fail the pipeline with tar's SIGPIPE.
# Usage: archive_runtime_version <archive>
archive_runtime_version() {
    { tar -tzf "$1" 2>/dev/null || true; } | awk -F/ '$1 == "." && $2 == "shared" && $3 == "Microsoft.AspNetCore.App" && $4 != "" && version == "" { version = $4 } END { print version }'
}

# The bundled runtime's version, recorded when it is extracted: its archives are dropped once the package is installed
BUNDLED_VERSION_FILE="$PACKAGE_DIR/runtimes/bundled-version"

# Prints the bundled runtime's version from its record, else, for a package that kept its archives (0.8.5 and older),
# from the archive matching the OS; nothing when neither says.
# Usage: bundled_runtime_version
bundled_runtime_version() {
    local archive

    if [ -s "$BUNDLED_VERSION_FILE" ]; then
        cat "$BUNDLED_VERSION_FILE"
    elif archive="$PACKAGE_DIR/runtimes/downloads/$(runtime_archive_name)" && [ -f "$archive" ]; then
        archive_runtime_version "$archive"
    fi
}

# Removes the three bundled runtime archives and the release metadata once the runtime is extracted: 144 MB on 10.0.16 the
# package kept for as long as it was installed. Only those names: the application downloads into the same folder.
# Usage: drop_runtime_archives (end of a fresh postinst, end of postupgrade)
drop_runtime_archives() {
    local downloads="$PACKAGE_DIR/runtimes/downloads"

    rm -f "$downloads/aspnetcore-runtime-linux-x64.tar.gz" "$downloads/aspnetcore-runtime-linux-arm64.tar.gz" \
          "$downloads/aspnetcore-runtime-linux-arm.tar.gz" "$downloads"/releases-*.json
    log_info "Removed the bundled runtime archives"
}

# Detects architecture and installs the .NET runtime by extracting the correct archive.
install_dotnet_runtime() {
    log_info "Starting .NET runtime installation..."

    # Detect system architecture from OS
    local OS_ARCH=$(uname -m)
    local ARCHIVE_NAME=""
    log_info "Detected OS architecture: $OS_ARCH"

    if ! ARCHIVE_NAME=$(runtime_archive_name); then
        log_fatal_with_temp "Unsupported OS architecture: $OS_ARCH" \
                           "This package does not support your Synology model's architecture."
        log_debug "Error: Unsupported OS architecture: $OS_ARCH. Supported: x86_64, aarch64, armv7l"
        return 1
    fi

    log_info "Using archive: $ARCHIVE_NAME"

    local RUNTIMES_DIR="$PACKAGE_DIR/runtimes"
    local DOWNLOADS_DIR="$RUNTIMES_DIR/downloads"
    local SOURCE_ARCHIVE="$DOWNLOADS_DIR/$ARCHIVE_NAME"

    if [ ! -f "$SOURCE_ARCHIVE" ]; then
        log_fatal_with_temp "Runtime archive not found at $SOURCE_ARCHIVE" ".NET installation failed - runtime archive is missing."
        log_debug "Error: Runtime archive not found for $OS_ARCH. Looked for $SOURCE_ARCHIVE"
        return 1
    fi

    log_info "Found runtime archive: $SOURCE_ARCHIVE"
    log_info "Extracting to $RUNTIMES_DIR..."

    if tar -xzf "$SOURCE_ARCHIVE" -C "$RUNTIMES_DIR" --strip-components=1;
    then
        log_info ".NET runtime extracted successfully"
        # Best effort, as before it was recorded: without it an upgrade keeps the old bundled runtime beside the new one
        archive_runtime_version "$SOURCE_ARCHIVE" > "$BUNDLED_VERSION_FILE" || log_warning "Failed to record the bundled runtime's version"
    else
        log_fatal_with_temp "Failed to extract runtime archive with exit code $?" ".NET installation failed - could not extract archive."
        log_debug "Error: tar command failed for $SOURCE_ARCHIVE"
        return 1
    fi
}

# Verifies the .NET runtime installation.
verify_dotnet_runtime() {
    log_info "Verifying .NET runtime installation..."
    local RUNTIMES_DIR="$PACKAGE_DIR/runtimes"
    local DOTNET_RUNTIME_PATH="$RUNTIMES_DIR/dotnet"

    if [ -f "$DOTNET_RUNTIME_PATH" ]; then
        log_info ".NET runtime found at: $DOTNET_RUNTIME_PATH"
        
        # Test if dotnet executable works
        if "$DOTNET_RUNTIME_PATH" --info >> /tmp/adwh-install.log 2>&1; then
            log_info ".NET runtime verification successful"
        else
            log_warning ".NET runtime exists but failed version check"
            log_debug "Warning: .NET runtime verification failed. Check /tmp/adwh-install.log for details."
            return 1
        fi
    else
        log_error ".NET runtime not found at expected location: $DOTNET_RUNTIME_PATH"
        log_debug "Error: .NET runtime installation failed. Runtime not found at $DOTNET_RUNTIME_PATH"
        return 1
    fi
}

#endregion

#region Port Configuration

# The admin UI's port, first of the range adwh.sc declares to DSM: WebSiteConstants.AdminUiPort, held together by
# ServiceConfigurationTests
ADMIN_UI_PORT=64000

# A process listening on the admin UI's port, which servicetool does not see (measured on DSM 7.2.2): /proc/net/tcp
# lists it, the port in hexadecimal, 0A for listening. ADWH_PROC_NET_TCP replaces those files in tests only.
# Usage: admin_port_listened
admin_port_listened() {
    local files=() file port_hex
    for file in ${ADWH_PROC_NET_TCP:-/proc/net/tcp /proc/net/tcp6}; do
        # gawk stops at a file it cannot open, before its END block: tcp6 is missing when IPv6 is off
        [ -r "$file" ] && files+=("$file")
    done
    [ ${#files[@]} -gt 0 ] || return 1
    port_hex=$(printf ':%04X' "$ADMIN_UI_PORT")
    awk -v port="$port_hex" '$4 == "0A" && substr($2, length($2) - 4) == port { found = 1 } END { exit !found }' "${files[@]}"
}

# Another package declaring the admin UI's port in its .sc file, as servicetool reports it: this package's own
# declaration, adwh_http in adwh.sc, is left out, being there after an install and missing before 64000 was reserved.
# Measured on DSM 7.2.2: servicetool answers the package user, one line per declaring service, the line ending at its
# name; a name that merely starts with ours is another's.
# ADWH_SERVICETOOL replaces the tool in tests only.
# Usage: admin_port_declared
admin_port_declared() {
    local tool="${ADWH_SERVICETOOL:-/usr/syno/bin/servicetool}"
    # Its answer, whatever its exit code: under pipefail a non-zero one would fail the match (0 on DSM 7.2.2, measured)
    [ -x "$tool" ] && { "$tool" --conf-port-conflict-check --tcp "$ADMIN_UI_PORT" 2>/dev/null || true; } \
        | grep "IsConflict: true" | grep -v "ServiceName: adwh_http$" > /dev/null
}

# DSM copies the port-config protocol file at install only when it has none, so an upgrade keeps the old one: this
# asks the worker to reread it. Measured on DSM 7.2.2: allowed to the package user.
# Usage: update_port_config (postupgrade)
update_port_config() {
    if /usr/syno/sbin/synopkghelper update "${SYNOPKG_PKGNAME:-AskylWebHosting}" port-config >>"$LOG_FILE" 2>&1; then
        log_info "Port configuration updated"
    else
        log_warning "Failed to update the port configuration"
    fi
}

#endregion

#region Runtime Carry-Over

# Runtimes installed from the application live in target, which DSM replaces on upgrade: preupgrade copies them
# out, postupgrade puts them back once the new package's runtime is extracted.

# Usage: backup_runtimes (preupgrade, the old package still installed); fails when the copy is incomplete
backup_runtimes() {
    local runtimes_dir="$PACKAGE_DIR/runtimes"
    local backup="$BACKUP_DIR/runtimes"
    local dir error version

    # A copy left by an interrupted upgrade must never come back, least of all after an uninstall
    rm -rf "$backup"

    # Copied, not moved: refusing the upgrade on a failure leaves the old package every runtime, whereas a partial copy
    # would come back as a broken runtime
    for dir in host shared; do
        if [ ! -d "$runtimes_dir/$dir" ]; then
            continue
        fi

        if error=$({ mkdir -p "$backup" && cp -a "$runtimes_dir/$dir" "$backup/"; } 2>&1); then
            log_info "Backed up $runtimes_dir/$dir"
        else
            # Logged once the partial copy is gone: on a full volume the log could not grow before
            rm -rf "$backup"
            log_fatal_with_temp "Failed to back up $runtimes_dir/$dir: $error" \
                               "The upgrade could not copy the installed .NET runtimes and changed nothing. The reason is in the package's install.log."
            return 1
        fi
    done

    # Without it, postupgrade keeps the old package's own runtime too: one runtime too many, never one too few
    if [ -d "$backup" ] && version=$(bundled_runtime_version) && [ -n "$version" ]; then
        echo "$version" > "$backup/bundled-version" && log_info "Previous bundled runtime: $version"
    fi

    # The copy is complete: a log line or the best-effort version file failing to write must not refuse the upgrade
    return 0
}

# Usage: restore_runtimes (postupgrade, after install_dotnet_runtime)
restore_runtimes() {
    local runtimes_dir="$PACKAGE_DIR/runtimes"
    local backup="$BACKUP_DIR/runtimes"
    local old_bundled="" new_bundled="" dir path version failed=0

    if [ ! -d "$backup" ]; then
        log_info "No runtimes to restore"
        return 0
    fi

    if [ -f "$backup/bundled-version" ]; then
        old_bundled=$(cat "$backup/bundled-version")
    fi

    new_bundled=$(bundled_runtime_version)

    # The three folders an installation from the interface adds and its uninstallation deletes, each listed once, and
    # Microsoft.NETCore.App before the ASP.NET Core version that needs it, so the check below knows whether it came back
    for dir in "$backup"/host/fxr/* "$backup"/shared/Microsoft.NETCore.App/* "$backup"/shared/Microsoft.AspNetCore.App/*; do
        if [ ! -d "$dir" ]; then
            continue
        fi

        path="${dir#"$backup"/}"
        version="${dir##*/}"

        # Shipped by the new package
        if [ -e "$runtimes_dir/$path" ]; then
            continue
        fi

        # The old package's runtime, superseded by a patch of its channel; from another channel its sites still need it
        if [ "$version" = "$old_bundled" ] && [ "${old_bundled%.*}" = "${new_bundled%.*}" ]; then
            log_info "Dropped $path, superseded by the bundled $new_bundled"
            continue
        fi

        # Without its .NET runtime, a version roll-forward picks would fail every start, the interface's own included
        if [ "${path%/*}" = "shared/Microsoft.AspNetCore.App" ] && [ -d "$backup/shared/Microsoft.NETCore.App/$version" ]; then
            log_error "Left out runtime $path: its Microsoft.NETCore.App did not come back"
            failed=1
            continue
        fi

        if mkdir -p "$(dirname "$runtimes_dir/$path")" && mv "$dir" "$runtimes_dir/$path" 2>>"$LOG_FILE"; then
            log_info "Restored runtime $path"
        else
            log_error "Failed to restore runtime $path"
            failed=1
        fi
    done

    # Kept after a failure, for diagnosis; the next preupgrade clears it
    if [ "$failed" -eq 0 ]; then
        rm -rf "$backup"
    fi
}

#endregion

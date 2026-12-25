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

#region Package Installation Progress

# Update package installation progress
# Usage: update_progress <progress_value> [description]
# progress_value: float between 0.0 and 1.0 (e.g., 0.5 for 50%)
# description: optional, for the caller's reading; nothing is logged
update_progress() {
    local progress="$1"

    if [ -n "${SYNOPKG_PKG_PROGRESS_PATH:-}" ] && [ -n "$progress" ]; then
        flock -x "$SYNOPKG_PKG_PROGRESS_PATH" -c "echo $progress > \"$SYNOPKG_PKG_PROGRESS_PATH\"" 2>/dev/null || true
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

# The runtimes, the bundled one and those installed from the application alike, live in var, which DSM keeps across
# upgrades; target/runtimes, by which the start script, bin/dotnet and the application reach them, is a link to it
RUNTIMES_DIR="$VAR_DIR/runtimes"

# The bundled runtime's version, recorded when it is extracted: the next upgrade reads the one it replaces there
BUNDLED_VERSION_FILE="$RUNTIMES_DIR/bundled-version"

# Removes the previous bundled runtime once the new package bundles a later patch of its channel; from another channel
# it stays, since its sites still need it.
# Usage: drop_superseded_runtime <previous bundled version> <new bundled version>
drop_superseded_runtime() {
    local previous="$1" bundled="$2" dir

    if [ -z "$previous" ] || [ "$previous" = "$bundled" ] || [ "${previous%.*}" != "${bundled%.*}" ]; then
        return 0
    fi

    for dir in host/fxr shared/Microsoft.NETCore.App shared/Microsoft.AspNetCore.App; do
        rm -rf "${RUNTIMES_DIR:?}/$dir/$previous"
        log_info "Dropped $dir/$previous, superseded by the bundled $bundled"
    done
}

# Extracts the bundled runtime matching the OS architecture into var, drops the one it supersedes, then replaces
# target/runtimes, the package's folder holding the three archives, with the link to var: the archives go with it.
install_dotnet_runtime() {
    log_info "Starting .NET runtime installation..."

    # Detect system architecture from OS
    local OS_ARCH=$(uname -m)
    local ARCHIVE_NAME="" previous="" bundled
    log_info "Detected OS architecture: $OS_ARCH"

    if ! ARCHIVE_NAME=$(runtime_archive_name); then
        log_fatal_with_temp "Unsupported OS architecture: $OS_ARCH" \
                           "This package does not support your Synology model's architecture."
        return 1
    fi

    log_info "Using archive: $ARCHIVE_NAME"

    local SOURCE_ARCHIVE="$PACKAGE_DIR/runtimes/downloads/$ARCHIVE_NAME"

    if [ ! -f "$SOURCE_ARCHIVE" ]; then
        log_fatal_with_temp "Runtime archive not found at $SOURCE_ARCHIVE" ".NET installation failed - runtime archive is missing."
        return 1
    fi

    log_info "Found runtime archive: $SOURCE_ARCHIVE"
    log_info "Extracting to $RUNTIMES_DIR..."

    if [ -s "$BUNDLED_VERSION_FILE" ]; then
        previous=$(cat "$BUNDLED_VERSION_FILE")
    fi

    if mkdir -p "$RUNTIMES_DIR" && tar -xzf "$SOURCE_ARCHIVE" -C "$RUNTIMES_DIR" --strip-components=1; then
        log_info ".NET runtime extracted successfully"
    else
        log_fatal_with_temp "Failed to extract runtime archive with exit code $?" ".NET installation failed - could not extract archive."
        return 1
    fi

    bundled=$(archive_runtime_version "$SOURCE_ARCHIVE")
    drop_superseded_runtime "$previous" "$bundled"
    # Best effort, as before it was recorded: without it the next upgrade keeps this runtime beside its successor
    echo "$bundled" > "$BUNDLED_VERSION_FILE" || log_warning "Failed to record the bundled runtime's version"

    if rm -rf "$PACKAGE_DIR/runtimes" && ln -s "$RUNTIMES_DIR" "$PACKAGE_DIR/runtimes"; then
        log_info "Linked $PACKAGE_DIR/runtimes to $RUNTIMES_DIR"
    else
        log_fatal_with_temp "Failed to link $PACKAGE_DIR/runtimes to $RUNTIMES_DIR" ".NET installation failed - could not link the runtimes."
        return 1
    fi
}

# Verifies the .NET runtime installation, through the link, as the start script runs it.
verify_dotnet_runtime() {
    log_info "Verifying .NET runtime installation..."
    local DOTNET_RUNTIME_PATH="$PACKAGE_DIR/runtimes/dotnet"

    if [ -f "$DOTNET_RUNTIME_PATH" ]; then
        log_info ".NET runtime found at: $DOTNET_RUNTIME_PATH"
        
        # Test if dotnet executable works
        if "$DOTNET_RUNTIME_PATH" --info >> "$LOG_FILE" 2>&1; then
            log_info ".NET runtime verification successful"
        else
            log_warning ".NET runtime exists but failed version check"
            return 1
        fi
    else
        log_error ".NET runtime not found at expected location: $DOTNET_RUNTIME_PATH"
        return 1
    fi
}

#endregion

#region Hosted Sites

# How long a keeper waiting for the package gets to find its pipe open again and read its last order
KEEPER_FAREWELL_SECONDS=2

# Sends every site's keeper away: each runs as its site's account, which this script cannot signal, and would wait for a
# package that never comes back. Each pipe is held open meanwhile, or the order would go with it.
# Usage: dismiss_site_keepers (preuninst, the interface stopped)
dismiss_site_keepers() {
    local pipe
    for pipe in "$VAR_DIR"/sites/*/orders; do
        [ -p "$pipe" ] || continue
        ( exec 9<> "$pipe"; echo end >&9; sleep "$KEEPER_FAREWELL_SECONDS" ) &
    done
    wait
}

#endregion

#region Port Configuration

# The admin UI's port, first of the range adwh.sc declares to DSM: WebSiteConstants.ReservedPortFirst, held together by
# ServiceConfigurationTests
ADMIN_UI_PORT=64000

# The sockets listening on the admin UI's port, which servicetool does not see (measured on DSM 7.2.2), one
# "uid inode" line each: /proc/net/tcp lists them, the port in hexadecimal, 0A for listening, the owner's uid and the
# socket's inode in the 8th and 10th columns. ADWH_PROC_NET_TCP replaces those files in tests only.
# Usage: admin_port_listeners
admin_port_listeners() {
    local files=() file port_hex
    for file in ${ADWH_PROC_NET_TCP:-/proc/net/tcp /proc/net/tcp6}; do
        # gawk stops at a file it cannot open: tcp6 is missing when IPv6 is off
        [ -r "$file" ] && files+=("$file")
    done
    [ ${#files[@]} -gt 0 ] || return 0
    port_hex=$(printf ':%04X' "$ADMIN_UI_PORT")
    awk -v port="$port_hex" '$4 == "0A" && substr($2, length($2) - 4) == port { print $8, $10 }' "${files[@]}"
}

# A process listening on the admin UI's port
# Usage: admin_port_listened
admin_port_listened() {
    [ -n "$(admin_port_listeners)" ]
}

# The interface's assembly: start runs $APP_NAME.dll, and is_app_process finds it in a command line
APP_NAME="Askyl.Dsm.WebHosting.Ui"

# How long a process squatting the interface's port gets to free it after TERM, then after KILL
SQUATTER_STOP_SECONDS=3

# Whether the PID is this package's interface: var keeps the PID file across a power cut, when the number may name
# another process. ps -o args= answers on DSM and on macOS, where the script tests run; /proc does not exist on macOS.
# -ww: DSM's procps-ng cuts the line to COLUMNS even into a pipe, which drops the dll's name (measured, COLUMNS=40)
is_app_process() {
    local args
    args=$(ps -ww -p "$1" -o args= 2>/dev/null) || return 1
    [[ "$args" == *"$APP_NAME.dll"* ]]
}

# The processes holding one of the sockets whose inodes are given, each once: their fd folders link to socket:[inode].
# ADWH_PROC_DIR replaces /proc in tests only.
socket_holders() {
    local link target inode
    for link in "${ADWH_PROC_DIR:-/proc}"/[0-9]*/fd/*; do
        target=$(readlink "$link" 2>/dev/null) || continue
        for inode in "$@"; do
            if [ "$target" = "socket:[$inode]" ]; then
                link=${link%/fd/*}
                echo "${link##*/}"
            fi
        done
    done | sort -u
}

# Whether the interface's port is free within $1 seconds
admin_port_freed_within() {
    local waited=0
    while admin_port_listened; do
        [ "$waited" -lt "$1" ] || return 1
        sleep 1
        waited=$((waited + 1))
    done
}

# Frees the interface's port from processes of the package's own user that are not the interface: only a hosted site's
# code can be one, since a site runs as that user, so it can kill the interface and listen in its place, where DSM's
# /adwh alias sends administrators. The kernel shows a process's descriptors to its own user only: a holder under
# another user, or one hiding them, is left alone, and the check refuses as before.
stop_port_squatter() {
    local me uid inode inodes=() holders pid
    me=$(id -u)
    while read -r uid inode; do
        [ "$uid" = "$me" ] || return 1
        inodes+=("$inode")
    done < <(admin_port_listeners)
    [ ${#inodes[@]} -gt 0 ] || return 1
    holders=$(socket_holders "${inodes[@]}")
    [ -n "$holders" ] || return 1

    for pid in $holders; do
        # The interface itself, its PID file lost: no squatter
        if is_app_process "$pid"; then
            return 1
        fi
    done

    for pid in $holders; do
        log_warning "Port $ADMIN_UI_PORT held by process $pid of this package's user, not the interface, stopping it: $(ps -ww -p "$pid" -o args= 2>/dev/null || true)"
        kill "$pid" 2>/dev/null || true
    done

    admin_port_freed_within "$SQUATTER_STOP_SECONDS" && return 0
    log_warning "Port $ADMIN_UI_PORT still held after ${SQUATTER_STOP_SECONDS}s, force killing: $holders"
    # Word splitting on purpose: one PID per word
    kill -9 $holders 2>/dev/null || true
    admin_port_freed_within "$SQUATTER_STOP_SECONDS"
}

# Whether the admin UI's port is free, once a process of the package's own user squatting it is stopped
# Usage: admin_port_free (start, preinst, preupgrade)
admin_port_free() {
    ! admin_port_listened || stop_port_squatter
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

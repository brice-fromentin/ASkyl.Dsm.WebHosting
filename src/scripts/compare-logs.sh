#!/usr/bin/env bash
#
# Compares two deployment log sets and prints what changed between them.
#
# Reading a deployed log is what found the PR #38 logout call shape and the PR #39 validation-cache
# defect. Neither was visible in source: the cache class looks correct until you notice IDsmSession is
# Scoped. This script does not decide anything — it surfaces what moved, so the reading starts from a
# short list instead of a 300 KB file.
#
#   ./src/scripts/compare-logs.sh                  compares the two most recent sets in logs-review/
#   ./src/scripts/compare-logs.sh OLD NEW          each argument is a .zip, a directory, or a .txt
#
# The application produces the .zip itself, through the log download endpoint: its name carries the
# time it was taken, which orders the sets; a copy keeps it, unlike a modification time.
#
# OUTPUT IS LOCAL INFRASTRUCTURE DATA. It carries hostnames, ports and deployment paths, exactly what
# AGENTS.md section 3 forbids transcribing. Read it, act on it, never paste it into a document, a commit
# message or a pull request description.

set -eu

# Durations are written with a dot. Under a comma-decimal locale awk reads 12.5 as 12 and sort orders
# them wrongly, so every number below would be quietly false — the same trap the vulnerable-package
# check documents for its own output.
export LC_ALL=C

REVIEW_DIR="${LOG_REVIEW_DIR:-logs-review}"
EVENT_ID_SOURCES="src/Askyl.Dsm.WebHosting.Ui"
SLOWEST_COUNT=10
BOOT_DIFF_LIMIT=40
DELTA_ROWS=12
WORK_DIR="$(mktemp -d)"

trap 'rm -rf "$WORK_DIR"' EXIT

# Every event id below is read after its "EventId:{ Id: " prefix, never as a bare "Id: N": a continuation
# line, such as an exception's, may hold "SiteId: 3" in its text.

# --- input resolution ---------------------------------------------------------------------------

# Turns a .zip, a directory or a single file into one flat text stream: the application's *.txt and the
# package's own *.log (install, service, application output), read one by one so a path with spaces
# survives.
collect() {
    local source="$1" target="$2" root=""

    if [ -d "$source" ]; then
        root="$source"
    elif [ "${source##*.}" = "zip" ]; then
        root="$WORK_DIR/$(basename "$source" .zip)-x"
        mkdir -p "$root"
        unzip -qo "$source" -d "$root"
    else
        cat "$source" > "$target"
    fi

    if [ -n "$root" ]; then
        : > "$target"
        find "$root" -type f \( -name '*.txt' -o -name '*.log' \) | sort | while IFS= read -r file; do
            cat "$file" >> "$target"
        done
    fi

    if [ ! -s "$target" ]; then
        printf 'No log content found in %s\n' "$source" >&2
        exit 1
    fi
}

if [ "$#" -eq 2 ]; then
    OLD_SOURCE="$1"
    NEW_SOURCE="$2"
elif [ "$#" -eq 0 ]; then
    if [ ! -d "$REVIEW_DIR" ]; then
        printf 'Create %s and drop the two most recent log archives in it, or pass two paths.\n' "$REVIEW_DIR" >&2
        exit 1
    fi

    # Newest two sets, archives, logs or folders: ordered by the time their name carries, as the
    # application names its archives, else by modification time, which a plain copy resets.
    #
    # Deliberately no `mapfile` and no `stat`: macOS ships bash 3.2, where mapfile does not exist, and
    # stat's options differ between BSD and GNU. `date -r FILE` reads a modification time on both.
    NEW_SOURCE=""
    OLD_SOURCE=""

    while IFS= read -r entry; do
        [ -z "$entry" ] && continue

        if [ -z "$NEW_SOURCE" ]; then
            NEW_SOURCE="$entry"
        elif [ -z "$OLD_SOURCE" ]; then
            OLD_SOURCE="$entry"
        fi
    done <<EOF
$(for entry in "$REVIEW_DIR"/*; do
    # No case here: bash 3.2 misparses its patterns inside a command substitution
    if [ -f "$entry" ]; then
        [ "${entry%.zip}" != "$entry" ] || [ "${entry%.txt}" != "$entry" ] || continue
    elif [ ! -d "$entry" ]; then
        continue
    fi
    key=$(basename "$entry" | grep -oE '[0-9]{4}-[0-9]{2}-[0-9]{2}_[0-9]{6}' | tail -1 || true)
    [ -n "$key" ] || key=$(date -r "$entry" '+%Y-%m-%d_%H%M%S')
    printf '%s\t%s\n' "$key" "$entry"
done | sort -r | head -2 | cut -f2-)
EOF

    if [ -z "$OLD_SOURCE" ]; then
        printf 'Need two log sets in %s. Drop the archive from the previous deployment beside the new one.\n' "$REVIEW_DIR" >&2
        exit 1
    fi
else
    printf 'Usage: %s [previous current]\n' "$0" >&2
    exit 1
fi

collect "$OLD_SOURCE" "$WORK_DIR/old.txt"
collect "$NEW_SOURCE" "$WORK_DIR/new.txt"

# The build the last boot of a set names: two archives of one build compare nothing new
build_of() {
    grep -oE 'Application starting, version [^ ]+' "$1" | tail -1 | awk '{ print $NF }'
}

printf '\n══ Deployment log review ══\n'
printf '  previous : %s  (%s)\n' "$OLD_SOURCE" "$(build_of "$WORK_DIR/old.txt")"
printf '  current  : %s  (%s)\n\n' "$NEW_SOURCE" "$(build_of "$WORK_DIR/new.txt")"

# --- service attribution ------------------------------------------------------------------------

# Each class that logs declares its events inside itself, one `EventId = N` per `[LoggerMessage]`, wherever it sits in
# the attribute: the owner of N is the class declared nearest above it and less indented, so a nested class declared
# earlier in the body is passed over. An id no longer declared, from an older set, goes to the nearest id declared below
# it in its own block of 100,000, the end of the block its class used; none there reads `?`.
if [ -d "$EVENT_ID_SOURCES" ]; then
    find "$EVENT_ID_SOURCES" -name '*.cs' -exec awk '
        FNR == 1 { split("", owner) }
        /^[ \t]*([a-z]+[ \t]+)*class[ \t]+[A-Za-z_]/ {
            depth = match($0, /[^ \t]/) - 1
            name = $0
            sub(/^[ \t]*([a-z]+[ \t]+)*class[ \t]+/, "", name)
            match(name, /^[A-Za-z_][A-Za-z0-9_]*/)
            for (level in owner) if (level + 0 >= depth) delete owner[level]
            owner[depth] = substr(name, 1, RLENGTH)
        }
        match($0, /EventId = [0-9]+/) {
            id = substr($0, RSTART + 10, RLENGTH - 10)
            depth = match($0, /[^ \t]/) - 1
            enclosing = -1
            for (level in owner) if (level + 0 < depth && level + 0 > enclosing) enclosing = level + 0
            if (enclosing >= 0) print id, owner[enclosing]
        }
    ' {} + | sort -n > "$WORK_DIR/owners.txt"

    # An attribute written another way (a positional id, or outside any class) would be credited to a neighbour
    attributes=$(find "$EVENT_ID_SOURCES" -name '*.cs' -exec grep -ho '\[LoggerMessage' {} + | wc -l | tr -d ' ')
    read_ids=$(wc -l < "$WORK_DIR/owners.txt" | tr -d ' ')
    if [ "$attributes" != "$read_ids" ]; then
        echo "warning: $attributes [LoggerMessage] attributes but $read_ids event ids read: some owners may be wrong" >&2
    fi
else
    : > "$WORK_DIR/owners.txt"
fi

owner_of() {
    awk -v id="$1" 'int($1 / 100000) == int(id / 100000) && $1 <= id { name = $2 } END { print (name == "" ? "?" : name) }' "$WORK_DIR/owners.txt"
}

ids_of() { grep -oE 'EventId:[{] Id: [0-9]+' "$1" | awk '{print $NF}'; }

# From either set: an id that disappeared is named only in the previous one
name_of_id() {
    grep -hoE "EventId:[{] Id: $1, Name: \"[A-Za-z]+\"" "$WORK_DIR/new.txt" "$WORK_DIR/old.txt" | head -1 | sed -E 's/.*Name: "([A-Za-z]+)"/\1/'
}

# --- 1. event ids that never appeared before ------------------------------------------------------

printf '── 1. New event ids ─────────────────────────────────────────\n'
ids_of "$WORK_DIR/old.txt" | sort -u > "$WORK_DIR/old-ids.txt"
ids_of "$WORK_DIR/new.txt" | sort -u > "$WORK_DIR/new-ids.txt"

if comm -13 "$WORK_DIR/old-ids.txt" "$WORK_DIR/new-ids.txt" | grep -q .; then
    comm -13 "$WORK_DIR/old-ids.txt" "$WORK_DIR/new-ids.txt" | while read -r id; do
        printf '  %-9s %-30s %s\n' "$id" "$(owner_of "$id")" "$(name_of_id "$id")"
    done
else
    printf '  none\n'
fi

# --- 2. how much each event id moved --------------------------------------------------------------

printf '\n── 2. Count changes, largest first ──────────────────────────\n'
ids_of "$WORK_DIR/old.txt" | sort | uniq -c | awk '{print $2, $1}' | sort > "$WORK_DIR/old-counts.txt"
ids_of "$WORK_DIR/new.txt" | sort | uniq -c | awk '{print $2, $1}' | sort > "$WORK_DIR/new-counts.txt"

# Ids that appeared or vanished first, whatever their volume: ranked by size alone, a 0 -> 1 error sank
# under high-volume noise. The rest by size, and what the list leaves out is said, never dropped silently.
join -a1 -a2 -e 0 -o 0,1.2,2.2 "$WORK_DIR/old-counts.txt" "$WORK_DIR/new-counts.txt" \
    | awk '{ delta = $3 - $2; if (delta != 0) printf "%d %d %d %d %d\n", ($2 == 0 || $3 == 0), (delta < 0 ? -delta : delta), $1, $2, $3 }' \
    | sort -k1,1rn -k2,2rn > "$WORK_DIR/deltas.txt"

if [ -s "$WORK_DIR/deltas.txt" ]; then
    shown=0

    while read -r edge _ id before after; do
        if [ "$edge" -eq 0 ] && [ "$shown" -ge "$DELTA_ROWS" ]; then
            continue
        fi

        printf '  %-9s %-30s %6s -> %-6s %s\n' "$id" "$(owner_of "$id")" "$before" "$after" "$(name_of_id "$id")"
        shown=$((shown + 1))
    done < "$WORK_DIR/deltas.txt"

    total=$(wc -l < "$WORK_DIR/deltas.txt" | tr -d ' ')

    if [ "$shown" -lt "$total" ]; then
        printf '  ... and %s smaller changes not shown\n' "$((total - shown))"
    fi
else
    printf '  no change\n'
fi

# --- 3. warnings and errors -----------------------------------------------------------------------

printf '\n── 3. Warnings and errors in the current log ────────────────\n'

# The level field, never "[ERR]" anywhere in the line: a hosted site relaying its own output carries
# that text, while its errors arrive as 2500002 at Information with ASP.NET's "fail:" prefix.
APP_PROBLEM='^[0-9-]+ [0-9:.]+ [+-][0-9:]+ \[(WRN|ERR|FTL)\]'
SCRIPT_PROBLEM="^[0-9-]+ [0-9:]+$(printf '\t')\\[(WRN|ERR|FTL)\\]"

grep -E "$APP_PROBLEM" "$WORK_DIR/new.txt" > "$WORK_DIR/app-problems.txt" || true
grep -oE 'EventId:[{] Id: [0-9]+' "$WORK_DIR/app-problems.txt" | awk '{print $NF}' | sort | uniq -c | sort -rn > "$WORK_DIR/problems.txt" || true

without_id=$(grep -vc 'EventId:[{] Id: [0-9]' "$WORK_DIR/app-problems.txt" || true)
site_problems=$(grep 'EventId:[{] Id: 2500002,' "$WORK_DIR/new.txt" | grep -cE '(fail|warn|crit): ' || true)
script_problems=$(grep -cE "$SCRIPT_PROBLEM" "$WORK_DIR/new.txt" || true)

if [ -s "$WORK_DIR/problems.txt" ]; then
    while read -r count id; do
        printf '  %5sx  %-9s %-30s %s\n' "$count" "$id" "$(owner_of "$id")" "$(name_of_id "$id")"
    done < "$WORK_DIR/problems.txt"
fi

[ "$without_id" -gt 0 ] && printf '  %5sx  %-9s %s\n' "$without_id" "-" "warning or error without an event id: framework or Serilog itself"
[ "$site_problems" -gt 0 ] && printf '  %5sx  %-9s %s\n' "$site_problems" "2500002" "hosted site output carrying fail:, warn: or crit:"
[ "$script_problems" -gt 0 ] && printf '  %5sx  %-9s %s\n' "$script_problems" "-" "package script lines at WRN, ERR or FTL"

if [ ! -s "$WORK_DIR/problems.txt" ] && [ "$without_id" -eq 0 ] && [ "$site_problems" -eq 0 ] && [ "$script_problems" -eq 0 ]; then
    printf '  none\n'
fi

# --- 4. startup sequence --------------------------------------------------------------------------

# The last boot in each file. A registration that moved, a middleware that vanished or a configuration
# that resolved elsewhere all show up as a difference in this sequence.
#
# The application's boot runs from 3000001 ApplicationStarting (0.7.0 and later; 2800004
# ResolvingConfigPath before) to 1800010 HostingServiceStarted. "Application started" is no marker:
# Microsoft.Hosting.Lifetime writes it at Information, which production filters out, and the only such
# text left is a hosted site's own, relayed. A boot that never reached 1800010 is the one shown, if last.
# Compared by event id, which a renamed log method keeps (0.8.7 prefixed every one with Log, and so every
# event name), and shown by name.
printf '\n── 4. Startup sequence ──────────────────────────────────────\n'

last_boot() {
    awk '
        /EventId:[{] Id: 3000001,/ { block = ""; inside = 1 }
        /EventId:[{] Id: 2800004,/ { if (!inside) { block = ""; inside = 1 } }
        inside && match($0, /EventId:[{] Id: [0-9]+/) { block = block substr($0, RSTART + 14, RLENGTH - 14) "\n" }
        /EventId:[{] Id: 1800010,/ { if (inside) { last = block; inside = 0 } }
        END { printf "%s", (inside ? block : last) }
    ' "$1"
}

last_boot "$WORK_DIR/old.txt" > "$WORK_DIR/old-boot.txt"
last_boot "$WORK_DIR/new.txt" > "$WORK_DIR/new-boot.txt"

if [ ! -s "$WORK_DIR/new-boot.txt" ]; then
    printf '  no startup found in the current log\n'
elif diff -q "$WORK_DIR/old-boot.txt" "$WORK_DIR/new-boot.txt" >/dev/null 2>&1; then
    printf '  identical (%s steps)\n' "$(wc -l < "$WORK_DIR/new-boot.txt" | tr -d ' ')"
else
    diff "$WORK_DIR/old-boot.txt" "$WORK_DIR/new-boot.txt" | grep -E '^[<>]' > "$WORK_DIR/boot-diff.txt" || true
    differing=$(wc -l < "$WORK_DIR/boot-diff.txt" | tr -d ' ')

    # Comparing two consecutive deployments yields a handful of lines. Hundreds means the two files
    # are not comparable — different sessions, or a boot marker the parser could not bracket — and
    # printing them all would bury the four sections that are still meaningful.
    if [ "$differing" -gt "$BOOT_DIFF_LIMIT" ]; then
        printf '  %s differences over %s and %s steps — too far apart to be read as a sequence.\n' \
            "$differing" \
            "$(wc -l < "$WORK_DIR/old-boot.txt" | tr -d ' ')" \
            "$(wc -l < "$WORK_DIR/new-boot.txt" | tr -d ' ')"
        printf '  Compare two consecutive deployments instead, or inspect the boot blocks by hand.\n'
    else
        while read -r sign id; do
            if [ "$sign" = "<" ]; then label='removed:'; else label='added:  '; fi
            printf '  %s %s\n' "$label" "$(name_of_id "$id")"
        done < "$WORK_DIR/boot-diff.txt"
    fi
fi

# --- 5. slowest DSM calls -------------------------------------------------------------------------

# Production logs no request duration: what it times is each call to DSM, 2000001 ApiRequest. Named by
# API, never by URL, which carries the NAS's address. A validation cache that misses shows here as
# SYNO.Core.User calls multiplying from one set to the next.
printf '\n── 5. Slowest DSM calls ─────────────────────────────────────\n'

# milliseconds, API, status, method: one line per call
dsm_calls() {
    grep 'EventId:[{] Id: 2000001,' "$1" | sed -nE 's#.*DSM API request: ([A-Z]+) [^ ]*/([^/ ]+) - Status ([0-9]+) \(([0-9.]+)ms\).*#\4 \2 \3 \1#p' | sort -rn
}

summarise() {
    dsm_calls "$1" | awk -v label="$2" '
        { v[NR] = $1 }
        END {
            if (NR == 0) { printf "  %-10s no DSM call\n", label; exit }
            printf "  %-10s max %8.1fms   median %8.1fms   count %d\n", label, v[1], v[int(NR/2) + 1], NR
        }'
}

summarise "$WORK_DIR/old.txt" "previous"
summarise "$WORK_DIR/new.txt" "current"

printf '\n  top %s in the current log:\n' "$SLOWEST_COUNT"
dsm_calls "$WORK_DIR/new.txt" | head -"$SLOWEST_COUNT" | awk '{ printf "    %8.1fms  %-40s %s %s\n", $1, $2, $4, $3 }'

printf '\nRemember: this output is local infrastructure data. Do not transcribe it anywhere.\n\n'

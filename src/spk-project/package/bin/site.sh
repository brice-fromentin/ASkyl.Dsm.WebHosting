#!/bin/bash

# A site's keeper: the DSM task of the same name runs it as the site's own account, when the NAS starts and when an
# administrator starts the site. It does what the package orders and says what happens; it decides nothing.
# Usage: site.sh <the site's folder under the package's var, named after the account>
#
# Orders, one per line: "start <run>", "stop", "kill", "end". Events: "ready <pid>", "exit <run> <code>". The package
# numbers each run, so the end of one is never taken for the next one's. "output" is the site's own. The package holds
# the pipes open: the end of "orders" means that it is gone, and no site runs without it.

# How long the site gets to stop by itself once the package is gone; otherwise the package counts
ORPHAN_STOP_SECONDS=10

# Opened both ways, so an event never waits for a package that is not there
tell() {
    echo "$1" 1<> "$folder/events"
}

# To the site and every process it started: they share a process group of their own
signal_site() {
    [ -n "$site" ] && kill "-$1" -- "-$site" 2>/dev/null
}

# Ends what is left of the site, and whatever it started that left its process group: DSM hands the task that brings a
# keeper the session of the administrator who asked for it, which any process of this account could read
clear_site() {
    signal_site KILL
    # Every process this account may signal but this one: only for an account the package made, and where /proc is
    if [[ "${folder##*/}" == adwh-* ]] && [ -d /proc/1 ]; then
        kill -KILL -1 2>/dev/null
    fi
}

# "command" holds NUL-ended words: the working directory, the program, its argument, then NAME=value pairs. In a subshell,
# which the program replaces: a variable of the site's may have the name of one of this script's
run_site() (
    adwh_words=() adwh_odd=()
    while IFS= read -r -d '' adwh_word; do
        adwh_words+=("$adwh_word")
    done < "$folder/command"

    cd "${adwh_words[0]}" || exit
    for adwh_word in "${adwh_words[@]:3}"; do
        # Exported, so no other account reads it in a command line; a name the shell cannot hold, or keeps to itself, has
        # to go through env
        [[ "${adwh_word%%=*}" =~ ^[A-Za-z_][A-Za-z0-9_]*$ ]] && export "$adwh_word" 2>/dev/null || adwh_odd+=("$adwh_word")
    done

    if [ ${#adwh_odd[@]} -gt 0 ]; then
        exec /usr/bin/env "${adwh_odd[@]}" "${adwh_words[@]:1:2}"
    fi

    exec "${adwh_words[@]:1:2}"
)

# The package starts a run once the previous one has ended: what is left of that one goes first
start_site() {
    if [ -n "$site" ]; then
        clear_site
        wait "$site" 2>/dev/null
    fi

    run="$1"
    # The subshell outlives TERM, to say how the site ended
    ( trap : TERM; run_site < /dev/null 1<> "$folder/output" 2>&1 3<&-; tell "exit $run $?" ) &
    site=$!
    echo "$$ $site" > "$state"
}

# Read whole before it runs: an upgrade replaces this file under a keeper waiting for the package
main() {
    local folder="$1" site="" run="" state="$1/home/.keeper" order number previous descriptor waited=0

    # Never as another account than the folder's: it would be the wrong site's rights
    if [ "$(id -un)" != "${folder##*/}" ]; then
        exit 1
    fi

    # What DSM's own processes had open comes along, some of it writable: no business of the site's
    for descriptor in /dev/fd/*; do
        descriptor="${descriptor##*/}"
        # 255 is this script, as bash reads it
        [ "$descriptor" -gt 2 ] && [ "$descriptor" != 255 ] && eval "exec $descriptor<&-"
    done

    set -m
    # An earlier keeper and its site, left when someone killed one or ran the task twice
    for previous in $(cat "$state" 2>/dev/null); do
        [ "$previous" = "$$" ] || kill -KILL -- "-$previous" "$previous" 2>/dev/null
    done
    echo "$$" > "$state"

    # Waits for the package, however long
    exec 3< "$folder/orders" || exit 1
    tell "ready $$"

    while read -r order number <&3; do
        case "$order" in
            start) start_site "$number" ;;
            stop) signal_site TERM ;;
            kill) signal_site KILL && tell "exit $run 137" ;;
            end)
                clear_site
                rm -f "$state"
                exit 0
                ;;
        esac
    done

    signal_site TERM
    while [ -n "$site" ] && kill -0 -- "-$site" 2>/dev/null && [ "$waited" -lt "$ORPHAN_STOP_SECONDS" ]; do
        sleep 1
        waited=$((waited + 1))
    done
    clear_site

    # Until the package is back, perhaps upgraded: its own keeper then takes over
    exec 3<&-
    : < "$folder/orders"
    exec /bin/bash "$0" "$folder"
}

main "$@"

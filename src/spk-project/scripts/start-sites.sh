#!/bin/sh

# What DSM's task "ASkyl DSM Web Hosting" runs as root, when the NAS starts and when an administrator starts or deletes a
# site: hands each site's keeper to systemd, as the DSM account of that site. One already running is left alone.
#
# Root's, like all of this folder: DSM keeps it so, and the package's own account cannot change it. That account writes in
# var/sites, of which this takes nothing but names, and nothing the package can write is run from here.
package=/var/packages/AskylWebHosting

cp "$package/scripts/adwh-site@.service" /run/systemd/system/
systemctl daemon-reload

for folder in "$package"/var/sites/adwh-*; do
    # A folder still being made, or being deleted, has a name no account bears
    if [ -d "$folder" ] && id "${folder##*/}" > /dev/null 2>&1; then
        systemctl start --no-block "adwh-site@${folder##*/}.service"
    fi
done

# The keeper of a site deleted since has left, unless the site's code froze it. Killed, not asked: the package gave the
# site its time to stop
systemctl list-units --no-legend 'adwh-site@*' | while read -r unit _; do
    account="${unit#*@}"

    if [ ! -d "$package/var/sites/${account%.service}" ]; then
        systemctl stop --no-block "$unit"
        systemctl kill --signal=KILL "$unit" 2> /dev/null
    fi
done

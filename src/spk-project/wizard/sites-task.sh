# ASkyl DSM Web Hosting. When the NAS starts, and when an administrator starts a site: hands each site's keeper to
# systemd, as the DSM account of that site. One already running is left alone. Root itself runs no file of the package's.
# systemd stops units in the reverse order: "Before" has a NAS that shuts down stop the package first, which gives each site
# its time to stop, where systemd would kill it at once.
package=/var/packages/AskylWebHosting
units=

for folder in "$package"/var/sites/adwh-*; do
    account="${folder##*/}"

    # A folder still being made, or being deleted, has a name no account bears
    if [ -d "$folder" ] && id "$account" > /dev/null 2>&1; then
        cat > "/run/systemd/system/$account.service" << UNIT
[Unit]
Description=ASkyl DSM Web Hosting, $account
Before=pkgctl-${package##*/}.service
[Service]
User=$account
ExecStart=/usr/bin/env -i PATH=$PATH /bin/bash $package/target/bin/site.sh $package/var/sites/$account
StandardOutput=null
Restart=on-failure
UNIT
        units="$units $account.service"
    fi
done

if [ -n "$units" ]; then
    systemctl daemon-reload
    systemctl start --no-block $units
fi

# The keeper of a site deleted since has left, unless the site's code froze it. Killed, not asked: the package gave the
# site its time to stop
for unit in /run/systemd/system/adwh-*.service; do
    account="$(basename "$unit" .service)"

    if [ -f "$unit" ] && [ ! -d "$package/var/sites/$account" ]; then
        systemctl stop --no-block "$account.service"
        systemctl kill --signal=KILL "$account.service" 2> /dev/null
        rm -f "$unit"
    fi
done

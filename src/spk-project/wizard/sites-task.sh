# ASkyl DSM Web Hosting. When the NAS starts, and when an administrator starts a site: hands each site's keeper to
# systemd, as the DSM account of that site. One already running is left alone. Root itself runs no file of the package's.
package=/var/packages/AskylWebHosting
units=

for folder in "$package"/var/sites/adwh-*; do
    account="${folder##*/}"

    # A folder still being made, or being deleted, has a name no account bears
    if [ -d "$folder" ] && id "$account" > /dev/null 2>&1; then
        cat > "/run/systemd/system/$account.service" << UNIT
[Unit]
Description=ASkyl DSM Web Hosting, $account
[Service]
User=$account
ExecStart=/usr/bin/env -i PATH=$PATH /bin/bash $package/target/bin/site.sh $package/var/sites/$account
StandardOutput=null
Restart=on-failure
TimeoutStopSec=10
UNIT
        units="$units $account.service"
    fi
done

if [ -n "$units" ]; then
    systemctl daemon-reload
    systemctl start --no-block $units
fi

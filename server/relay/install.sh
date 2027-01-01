#!/usr/bin/env bash
# Installs or updates the room relay on a systemd server. It introduces players
# to each other and carries the traffic of those who cannot connect directly.
#
#   sudo ./install.sh            install or update
#   sudo ./install.sh --remove   remove everything this script installed
set -euo pipefail
cd "$(dirname "$0")"

name=goodbyeahmet-relay
dir=/opt/$name
unit=/etc/systemd/system/$name.service
secret=/etc/$name.secret

if [[ ${1:-} == --remove ]]; then
    systemctl disable --now $name 2>/dev/null || true
    rm -rf "$dir" "$unit" "$secret" "/var/lib/$name" "/var/lib/private/$name"
    systemctl daemon-reload
    echo "Removed."
    exit
fi

source ./relay.env
arch=$(uname -m)
sum_name=EASYTIER_SHA256_$arch
sum=${!sum_name:?unsupported processor: $arch}

tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
curl -fsSL -o "$tmp/easytier.zip" \
    "https://github.com/EasyTier/EasyTier/releases/download/$EASYTIER_VERSION/easytier-linux-$arch-$EASYTIER_VERSION.zip"
echo "$sum  $tmp/easytier.zip" | sha256sum -c --quiet -
python3 -m zipfile -e "$tmp/easytier.zip" "$tmp"
install -d "$dir"
install -m 755 "$tmp"/easytier-linux-"$arch"/easytier-{core,cli} "$dir"

# The relay's own network is never used by players, so its secret stays here.
[[ -s $secret ]] || (umask 077; echo "ET_NETWORK_SECRET=$(head -c 32 /dev/urandom | base64 -w0)" > "$secret")

cat > "$unit" <<UNIT
[Unit]
Description=GoodbyeAhmet room relay
After=network-online.target
Wants=network-online.target

[Service]
EnvironmentFile=$secret
ExecStart=$dir/easytier-core --no-tun true --disable-upnp true --network-name $name --hostname relay \\
    --listeners tcp://0.0.0.0:$RELAY_PORT udp://0.0.0.0:$RELAY_PORT --rpc-portal 127.0.0.1:15888 \\
    --relay-network-whitelist "$ROOM_PATTERN" --foreign-relay-bps-limit $ROOM_BYTES_PER_SECOND \\
    --console-log-level warn
Restart=always
RestartSec=5
MemoryMax=$MEMORY_MAX
CPUQuota=$CPU_QUOTA
DynamicUser=yes
StateDirectory=$name
WorkingDirectory=/var/lib/$name
CapabilityBoundingSet=
NoNewPrivileges=yes
PrivateTmp=yes
PrivateDevices=yes
ProtectHome=yes
ProtectSystem=strict
ProtectKernelTunables=yes
ProtectKernelModules=yes
ProtectControlGroups=yes
RestrictAddressFamilies=AF_INET AF_INET6 AF_NETLINK AF_UNIX

[Install]
WantedBy=multi-user.target
UNIT
systemctl daemon-reload
systemctl enable -q $name
systemctl restart $name

if command -v ufw >/dev/null && ufw status | grep -q '^Status: active'; then
    ufw allow "$RELAY_PORT" comment "$name" >/dev/null
fi

sleep 3
systemctl is-active --quiet $name || { journalctl -u $name -n 20 --no-pager; exit 1; }
echo "Running on port $RELAY_PORT (TCP and UDP)."

#!/usr/bin/env bash
# Creates tun0 for our stack. The kernel gets 10.0.0.1; our stack answers as 10.0.0.2.
# Needs root once:   sudo scripts/tun-up.sh   (or from Windows: wsl -u root bash scripts/tun-up.sh <wsl-user>)
# After that, the owning user can open tun0 without root.
set -euo pipefail

owner="${1:-${SUDO_USER:-$(whoami)}}"

if ! ip link show tun0 >/dev/null 2>&1; then
  ip tuntap add dev tun0 mode tun user "$owner"
fi
ip addr replace 10.0.0.1/24 dev tun0
# Without this the kernel sends IPv6 router solicitations into tun0, which would show up as noise.
sysctl -qw net.ipv6.conf.tun0.disable_ipv6=1
ip link set tun0 up

echo "tun0 is up for user '$owner': kernel 10.0.0.1, our stack 10.0.0.2"

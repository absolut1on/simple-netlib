#!/usr/bin/env bash
# Removes tun0. Needs root:   sudo scripts/tun-down.sh
set -euo pipefail

if ip link show tun0 >/dev/null 2>&1; then
  ip tuntap del dev tun0 mode tun
  echo "tun0 removed"
else
  echo "tun0 does not exist"
fi

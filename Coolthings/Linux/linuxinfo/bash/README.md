# linuxinfo (Bash)

## Requirements

- Bash 4.0+
- Linux system with standard CLI tools

## Install

1. Download the script to your personal bin directory:

```bash
mkdir -p "$HOME/bin"
curl -fsSL "https://raw.githubusercontent.com/000Matvey000/OneCoolThing/main/Coolthings/Linux/linuxinfo/bash/linuxinfo" -o "$HOME/bin/linuxinfo"
chmod +x "$HOME/bin/linuxinfo"
```

2. Add `~/bin` to your Bash startup PATH if it is not already configured:

```bash
touch "$HOME/.bashrc"
if ! grep -Fqs 'export PATH="$HOME/bin:$PATH"' "$HOME/.bashrc"; then
  printf '\n# linuxinfo personal bin\nexport PATH="$HOME/bin:$PATH"\n' >> "$HOME/.bashrc"
fi
```

3. Reload your shell startup file:

```bash
source "$HOME/.bashrc"
```

4. Verify installation:

```bash
linuxinfo --help
```

## Run from a local clone (optional)

```bash
chmod +x /absolute/path/to/Coolthings/Linux/linuxinfo/bash/linuxinfo
/absolute/path/to/Coolthings/Linux/linuxinfo/bash/linuxinfo
```

## Examples

### Overview and health

```bash
# Default overview dashboard.
# Native Linux command(s):
#   uname -a
#   cat /etc/os-release
#   uptime
#   free -h
#   df -h /
linuxinfo

# Overview without ANSI colors (useful for logs/pipes).
# Native Linux command(s):
#   (same commands as above; these are plain-text by default)
#   uname -a
#   cat /etc/os-release
linuxinfo --no-color system

# Overview in JSON format.
# Native Linux command(s):
#   No single built-in equivalent; combine shell commands like:
#   hostname; uname -r; free -k; df -Pk /
#   then format manually (for example with jq/printf).
linuxinfo --json system

# Health summary (CPU/memory/disk/load/services).
# Native Linux command(s):
#   top -bn1 | head -n 15
#   free -h
#   df -h /
#   systemctl list-units --type=service --state=failed --no-pager
linuxinfo health
```

### CPU, memory, disk, hardware

```bash
# CPU summary with default extras.
# Native Linux command(s):
#   lscpu
#   cat /proc/cpuinfo | grep -m1 'model name'
#   ps -eo pid,user,%cpu,%mem,comm --sort=-%cpu | head -n 11
linuxinfo cpu

# CPU utilization snapshot only.
# Native Linux command(s):
#   top -bn1 | grep '%Cpu'
#   # or (if installed): mpstat 1 1
linuxinfo cpu usage

# CPU summary + top CPU processes.
# Native Linux command(s):
#   lscpu
#   ps -eo pid,user,%cpu,%mem,comm --sort=-%cpu | head -n 11
linuxinfo cpu top

# Memory summary.
# Native Linux command(s):
#   free -h
linuxinfo memory

# Memory summary + top memory processes.
# Native Linux command(s):
#   free -h
#   ps -eo pid,user,%cpu,%mem,rss,comm --sort=-%mem | head -n 11
linuxinfo ram top

# Disk and filesystem listing.
# Native Linux command(s):
#   lsblk -o NAME,SIZE,FSTYPE,MOUNTPOINT,TYPE
#   df -hT
linuxinfo disk list

# Disk usage summary.
# Native Linux command(s):
#   df -hT
linuxinfo disk usage

# Largest items under a target folder.
# Native Linux command(s):
#   du -xh /var/log | sort -hr | head -n 20
linuxinfo disk largest /var/log

# Storage alias for disk list.
# Native Linux command(s):
#   lsblk -o NAME,SIZE,FSTYPE,MOUNTPOINT,TYPE
#   df -hT
linuxinfo storage list

# Hardware summary.
# Native Linux command(s):
#   lscpu
#   lsblk -o NAME,SIZE,TYPE,MOUNTPOINT
linuxinfo hardware

# Disk hardware details.
# Native Linux command(s):
#   lsblk -o NAME,SIZE,FSTYPE,MOUNTPOINT,MODEL
linuxinfo hardware disks
```

### Networking

```bash
# Network overview.
# Native Linux command(s):
#   ip -brief addr
#   ip route
#   awk '/^nameserver/{print $2}' /etc/resolv.conf
linuxinfo net

# Interface/IP listing.
# Native Linux command(s):
#   ip -brief addr
#   # fallback: ifconfig
linuxinfo net interfaces

# Active network connections.
# Native Linux command(s):
#   ss -tunap
#   # fallback: netstat -tunap
linuxinfo net connections

# Listening ports via network command group.
# Native Linux command(s):
#   ss -tuln
#   # fallback: netstat -tuln
linuxinfo net ports

# DNS resolver details via network command group.
# Native Linux command(s):
#   grep -E '^(nameserver|search|options)' /etc/resolv.conf
linuxinfo net dns

# ICMP ping via network command group.
# Native Linux command(s):
#   ping -c 4 1.1.1.1
linuxinfo net ping 1.1.1.1

# Routing table shortcut command.
# Native Linux command(s):
#   ip route
#   # fallback: route -n
linuxinfo routes

# Listening ports shortcut command.
# Native Linux command(s):
#   ss -tuln
#   # fallback: netstat -tuln
linuxinfo ports

# DNS shortcut command.
# Native Linux command(s):
#   grep -E '^(nameserver|search|options)' /etc/resolv.conf
linuxinfo dns
```

### File system search and tree

```bash
# Directory-only tree view.
# Native Linux command(s):
#   tree -d -L 2 /etc
#   # fallback: find /etc -maxdepth 2 -type d
linuxinfo tree /etc --depth 2 --dirs

# File-only tree view.
# Native Linux command(s):
#   tree -f -L 3 /var/log
#   # fallback: find /var/log -maxdepth 3 -type f
linuxinfo tree /var/log --depth 3 --files

# Tree that includes hidden paths.
# Native Linux command(s):
#   tree -a -L 2 "$HOME"
linuxinfo tree "$HOME" --depth 2 --hidden

# Find recent log files.
# Native Linux command(s):
#   find /var/log -name "*.log" -type f -mtime -7
linuxinfo find "*.log" /var/log --type file --modified 7d

# Case-insensitive JSON search in home.
# Native Linux command(s):
#   find "$HOME" -iname "*.json" -type f
linuxinfo find --name "*.json" --path "$HOME" --type file -i

# Service-unit discovery in systemd folders.
# Native Linux command(s):
#   find /etc/systemd -name "*.service" -type f
linuxinfo find --name "*.service" --path /etc/systemd --type file
```

### Processes, users, services, logs

```bash
# Top process list.
# Native Linux command(s):
#   ps -eo pid,user,%cpu,%mem,lstart,comm --sort=-%cpu | head -n 16
linuxinfo ps top

# Process search by text.
# Native Linux command(s):
#   ps -eo pid,user,%cpu,%mem,lstart,cmd | grep -i ssh
linuxinfo ps find ssh

# Inspect a single PID.
# Native Linux command(s):
#   ps -p 1 -o pid,user,%cpu,%mem,lstart,cmd
linuxinfo ps pid 1

# Current user/session summary.
# Native Linux command(s):
#   id
#   who
#   last -n 5
linuxinfo user

# Alias to user/session summary.
# Native Linux command(s):
#   id
#   who
#   last -n 5
linuxinfo sessions

# Running services list.
# Native Linux command(s):
#   systemctl list-units --type=service --state=running --no-pager
linuxinfo services running

# Failed services list.
# Native Linux command(s):
#   systemctl list-units --type=service --state=failed --no-pager
linuxinfo services failed

# Detailed status for one service.
# Native Linux command(s):
#   systemctl status ssh --no-pager
linuxinfo services status ssh

# Recent system logs.
# Native Linux command(s):
#   journalctl -n 50 --no-pager
linuxinfo logs system

# Recent kernel logs.
# Native Linux command(s):
#   journalctl -k -n 50 --no-pager
linuxinfo logs kernel

# Recent logs for one service.
# Native Linux command(s):
#   journalctl -u ssh -n 50 --no-pager
linuxinfo logs service ssh
```

### Utility commands

```bash
# Kernel details.
# Native Linux command(s):
#   uname -a
linuxinfo kernel

# Human-readable uptime.
# Native Linux command(s):
#   uptime
linuxinfo uptime

# Hostname details.
# Native Linux command(s):
#   hostname
#   hostnamectl
linuxinfo hostname

# Environment dump (filtered).
# Native Linux command(s):
#   env | sort
linuxinfo environment

# File metadata/type details.
# Native Linux command(s):
#   file /etc/hosts
#   # fallback: stat /etc/hosts
linuxinfo file /etc/hosts

# Permission details for a path.
# Native Linux command(s):
#   ls -ld /etc/hosts
linuxinfo permissions /etc/hosts

# Human-readable path size.
# Native Linux command(s):
#   du -sh /var/log
linuxinfo size /var/log

# Count files/directories under a path.
# Native Linux command(s):
#   find /var/log -type f | wc -l
#   find /var/log -type d | wc -l
linuxinfo count /var/log
```

## Troubleshooting

- If color is noisy in redirected output, use `--no-color` or `--plain`.
- If `ip`, `ss`, or `lsblk` are missing, install distro equivalents or use fallback output.

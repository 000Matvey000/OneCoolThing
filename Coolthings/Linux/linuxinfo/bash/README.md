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
linuxinfo
linuxinfo --no-color system
linuxinfo --json system
linuxinfo health
```

### CPU, memory, disk, hardware

```bash
linuxinfo cpu
linuxinfo cpu usage
linuxinfo cpu top
linuxinfo memory
linuxinfo ram top
linuxinfo disk list
linuxinfo disk usage
linuxinfo disk largest /var/log
linuxinfo storage list
linuxinfo hardware
linuxinfo hardware disks
```

### Networking

```bash
linuxinfo net
linuxinfo net interfaces
linuxinfo net connections
linuxinfo net ports
linuxinfo net dns
linuxinfo net ping 1.1.1.1
linuxinfo routes
linuxinfo ports
linuxinfo dns
```

### File system search and tree

```bash
linuxinfo tree /etc --depth 2 --dirs
linuxinfo tree /var/log --depth 3 --files
linuxinfo tree "$HOME" --depth 2 --hidden
linuxinfo find "*.log" /var/log --type file --modified 7d
linuxinfo find --name "*.json" --path "$HOME" --type file -i
linuxinfo find --name "*.service" --path /etc/systemd --type file
```

### Processes, users, services, logs

```bash
linuxinfo ps top
linuxinfo ps find ssh
linuxinfo ps pid 1
linuxinfo user
linuxinfo sessions
linuxinfo services running
linuxinfo services failed
linuxinfo services status ssh
linuxinfo logs system
linuxinfo logs kernel
linuxinfo logs service ssh
```

### Utility commands

```bash
linuxinfo kernel
linuxinfo uptime
linuxinfo hostname
linuxinfo environment
linuxinfo file /etc/hosts
linuxinfo permissions /etc/hosts
linuxinfo size /var/log
linuxinfo count /var/log
```

## Troubleshooting

- If color is noisy in redirected output, use `--no-color` or `--plain`.
- If `ip`, `ss`, or `lsblk` are missing, install distro equivalents or use fallback output.

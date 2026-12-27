# linuxinfo examples

These examples work with either utility variant (`bash/linuxinfo` or `zsh/linuxinfo`) once it is installed as `linuxinfo`.

## Core checks

```bash
linuxinfo
linuxinfo system
linuxinfo --no-color system
linuxinfo --json system
linuxinfo health
linuxinfo kernel
linuxinfo uptime
linuxinfo hostname
linuxinfo environment
```

## CPU and memory

```bash
linuxinfo cpu
linuxinfo cpu usage
linuxinfo cpu top
linuxinfo memory
linuxinfo ram top
```

## Disk and hardware

```bash
linuxinfo disk list
linuxinfo disk usage
linuxinfo disk largest /var/log
linuxinfo storage list
linuxinfo hardware
linuxinfo hardware disks
linuxinfo hardware usb
linuxinfo hardware pci
```

## Network diagnostics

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

## File system investigations

```bash
linuxinfo tree /etc --depth 2 --dirs
linuxinfo tree /var/log --depth 3 --files
linuxinfo tree "$HOME" --depth 2 --hidden
linuxinfo find "*.conf" /etc --type file
linuxinfo find "*.log" /var/log --type file --modified 7d
linuxinfo find --name "*.json" --path "$HOME" --type file -i
linuxinfo find --name "*.service" --path /etc/systemd --type file
linuxinfo file /etc/hosts
linuxinfo permissions /etc/hosts
linuxinfo size /var/log
linuxinfo count /var/log
```

## Process, user, service, and log troubleshooting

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

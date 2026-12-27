# linuxinfo (Bash)

## Requirements

- Bash 4.0+
- Linux system with standard CLI tools

## Run

```bash
chmod +x /absolute/path/to/Coolthings/Linux/linuxinfo/bash/linuxinfo
/absolute/path/to/Coolthings/Linux/linuxinfo/bash/linuxinfo
```

## Examples

```bash
linuxinfo
linuxinfo cpu top
linuxinfo memory
linuxinfo disk usage
linuxinfo disk largest /var/log
linuxinfo net interfaces
linuxinfo net ports
linuxinfo tree /etc --depth 2 --dirs
linuxinfo find "*.log" /var/log --type file
linuxinfo ps find ssh
linuxinfo services failed
linuxinfo logs kernel
linuxinfo health
```

## Troubleshooting

- If color is noisy in redirected output, use `--no-color` or `--plain`.
- If `ip`, `ss`, or `lsblk` are missing, install distro equivalents or use fallback output.

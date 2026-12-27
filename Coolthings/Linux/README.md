# linuxinfo (Linux Swiss Army Knife)

`linuxinfo` is a lightweight Linux CLI utility inspired by `macinfo`.

It provides one command for common diagnostics:

- System overview
- CPU / memory / disk usage
- Network and ports
- Directory tree and file finder
- Process, user, session, service, and log views
- System health summary

## Layout

```text
Coolthings/Linux/
├── README.md
└── linuxinfo/
    ├── bash/
    │   ├── linuxinfo
    │   └── README.md
    ├── zsh/
    │   ├── linuxinfo
    │   └── README.md
    ├── examples/
    │   └── README.md
    └── tests/
        └── run-tests.sh
```

## Supported distributions

Tested for common command compatibility on:

- Ubuntu / Debian
- Fedora / Rocky / AlmaLinux
- Arch Linux
- Linux Mint
- Raspberry Pi OS

The utility detects missing optional tools and degrades gracefully.

## Installation

### Bash version

```bash
chmod +x /absolute/path/to/Coolthings/Linux/linuxinfo/bash/linuxinfo
/absolute/path/to/Coolthings/Linux/linuxinfo/bash/linuxinfo --help
```

### Zsh version

```bash
chmod +x /absolute/path/to/Coolthings/Linux/linuxinfo/zsh/linuxinfo
/absolute/path/to/Coolthings/Linux/linuxinfo/zsh/linuxinfo --help
```

Optional PATH setup:

```bash
mkdir -p "$HOME/bin"
cp /absolute/path/to/Coolthings/Linux/linuxinfo/bash/linuxinfo "$HOME/bin/linuxinfo"
chmod +x "$HOME/bin/linuxinfo"
```

### Run tests

```bash
bash /absolute/path/to/Coolthings/Linux/linuxinfo/tests/run-tests.sh
```

## Global options

- `--help`, `-h`
- `--version`, `-v`
- `--no-color`
- `--plain`
- `--json` (overview output)

## Dependencies

Core commands used where available:

- `awk`, `sed`, `grep`, `find`, `df`, `du`, `ps`, `uname`, `hostname`

Optional commands used when available:

- `ip`, `lsblk`, `ss`, `systemctl`, `journalctl`, `lscpu`, `lsusb`, `lspci`

## Known limitations

- Some service and log commands require `systemd` (`systemctl`/`journalctl`).
- Some detailed hardware/network output depends on distro package availability.
- `--json` is currently focused on the overview dashboard.

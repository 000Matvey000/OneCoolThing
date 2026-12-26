# linuxinfo examples

## Quick checks

```bash
linuxinfo
linuxinfo health
linuxinfo cpu
linuxinfo memory
linuxinfo disk usage
```

## Troubleshooting workflow

```bash
linuxinfo ps top
linuxinfo net ports
linuxinfo services failed
linuxinfo logs kernel
```

## File system investigations

```bash
linuxinfo disk largest /var/log
linuxinfo tree /var/log --depth 2
linuxinfo find "*.log" /var/log --type file --modified 7d
```

## User/session checks

```bash
linuxinfo user
linuxinfo sessions
linuxinfo environment
```

# winfo (Windows diagnostics utility)

`winfo` is a Windows-focused PowerShell utility inspired by `linuxinfo`.

It provides one command for common diagnostics:

- System overview
- CPU / memory / disk usage
- Network and ports
- Directory tree and file finder
- Process, user/session, service, and log views
- System health summary

## Requirements

- Windows PowerShell 5.1+ or PowerShell 7+
- Windows (the utility uses Windows CIM/counter/network/service cmdlets)

## Install

1. Download `winfo.ps1` to your personal bin directory:

```powershell
$bin = Join-Path $HOME "bin"
New-Item -ItemType Directory -Path $bin -Force | Out-Null
Invoke-WebRequest -Uri "https://raw.githubusercontent.com/000Matvey000/OneCoolThing/main/Coolthings/PowerShell/winfo/winfo.ps1" -OutFile (Join-Path $bin "winfo.ps1")
Unblock-File -Path (Join-Path $bin "winfo.ps1")
```

2. Add `~/bin` to startup PATH (if missing) and create a `winfo` function:

```powershell
if (-not (Test-Path $PROFILE)) {
    New-Item -ItemType File -Path $PROFILE -Force | Out-Null
}

$pathLine = 'if (-not (($env:PATH -split '';'') -contains (Join-Path $HOME ''bin''))) { $env:PATH = "$env:PATH;$HOME\bin" }'
$functionLine = 'function winfo { & (Join-Path $HOME ''bin\winfo.ps1'') @args }'

if (-not (Select-String -Path $PROFILE -SimpleMatch $pathLine -Quiet)) {
    Add-Content -Path $PROFILE -Value $pathLine
}

if (-not (Select-String -Path $PROFILE -SimpleMatch $functionLine -Quiet)) {
    Add-Content -Path $PROFILE -Value $functionLine
}
```

3. Reload your profile:

```powershell
. $PROFILE
```

4. Verify installation:

```powershell
winfo --help
```

## Run from a local clone (optional)

```powershell
powershell -ExecutionPolicy Bypass -File .\winfo.ps1 --help
# or
pwsh -ExecutionPolicy Bypass -File .\winfo.ps1 --help
```

## Examples

### Overview and health

```powershell
# System dashboard.
# Native PowerShell command(s):
#   Get-CimInstance Win32_OperatingSystem
#   Get-CimInstance Win32_Processor
#   Get-CimInstance Win32_LogicalDisk -Filter "DriveType=3"
winfo

# JSON system overview.
# Native PowerShell command(s):
#   (no single built-in equivalent; combine multiple cmdlets and ConvertTo-Json)
#   Get-CimInstance Win32_OperatingSystem | ConvertTo-Json
winfo --json system

# System health summary.
# Native PowerShell command(s):
#   Get-Counter '\Processor(_Total)\% Processor Time'
#   Get-CimInstance Win32_OperatingSystem
#   Get-CimInstance Win32_Service | Where-Object { $_.StartMode -eq 'Auto' -and $_.State -ne 'Running' }
winfo health
```

### CPU, memory, disk, hardware

```powershell
# CPU summary.
# Native PowerShell command(s):
#   Get-CimInstance Win32_Processor
winfo cpu

# CPU utilization snapshot.
# Native PowerShell command(s):
#   Get-Counter '\Processor(_Total)\% Processor Time'
winfo cpu usage

# CPU summary + top CPU processes.
# Native PowerShell command(s):
#   Get-Process | Sort-Object CPU -Descending | Select-Object -First 10
winfo cpu top

# Memory summary.
# Native PowerShell command(s):
#   Get-CimInstance Win32_OperatingSystem | Select-Object TotalVisibleMemorySize,FreePhysicalMemory
winfo memory

# Memory summary + top memory processes.
# Native PowerShell command(s):
#   Get-Process | Sort-Object WS -Descending | Select-Object -First 10
winfo ram top

# Disk usage table.
# Native PowerShell command(s):
#   Get-CimInstance Win32_LogicalDisk -Filter "DriveType=3"
winfo disk list

# Largest files under a folder.
# Native PowerShell command(s):
#   Get-ChildItem C:\Windows\Logs -File -Recurse | Sort-Object Length -Descending | Select-Object -First 20
winfo disk largest C:\Windows\Logs

# Hardware summary.
# Native PowerShell command(s):
#   Get-CimInstance Win32_ComputerSystem
#   Get-CimInstance Win32_Processor
winfo hardware

# Disk hardware details.
# Native PowerShell command(s):
#   Get-PhysicalDisk
#   # fallback: Get-CimInstance Win32_LogicalDisk -Filter "DriveType=3"
winfo hardware disks
```

### Networking

```powershell
# Network overview.
# Native PowerShell command(s):
#   Get-NetIPAddress -AddressFamily IPv4
#   Get-NetRoute -DestinationPrefix '0.0.0.0/0'
winfo net

# Interfaces.
# Native PowerShell command(s):
#   Get-NetIPAddress -AddressFamily IPv4
winfo net interfaces

# Active connections.
# Native PowerShell command(s):
#   Get-NetTCPConnection
winfo net connections

# Listening ports.
# Native PowerShell command(s):
#   Get-NetTCPConnection -State Listen
winfo net ports

# DNS servers.
# Native PowerShell command(s):
#   Get-DnsClientServerAddress -AddressFamily IPv4
winfo net dns

# Ping host.
# Native PowerShell command(s):
#   Test-Connection -TargetName 1.1.1.1 -Count 4
winfo net ping 1.1.1.1

# Routes shortcut.
# Native PowerShell command(s):
#   Get-NetRoute
winfo routes

# Ports shortcut.
# Native PowerShell command(s):
#   Get-NetTCPConnection -State Listen
winfo ports
```

### File system search and tree

```powershell
# Directory tree view.
# Native PowerShell command(s):
#   Get-ChildItem C:\Windows -Directory -Recurse
winfo tree C:\Windows --depth 2 --dirs

# File tree view.
# Native PowerShell command(s):
#   Get-ChildItem C:\Windows\Logs -File -Recurse
winfo tree C:\Windows\Logs --depth 2 --files

# Find recent log files.
# Native PowerShell command(s):
#   Get-ChildItem C:\Windows\Logs -File -Recurse | Where-Object { $_.Name -like '*.log' -and $_.LastWriteTime -ge (Get-Date).AddDays(-7) }
winfo find "*.log" C:\Windows\Logs --type file --modified 7d

# Case-insensitive JSON search.
# Native PowerShell command(s):
#   Get-ChildItem $HOME -File -Recurse | Where-Object { $_.Name -ilike '*.json' }
winfo find --name "*.json" --path $HOME --type file -i

# File metadata details.
# Native PowerShell command(s):
#   Get-Item C:\Windows\win.ini
#   Get-FileHash C:\Windows\win.ini
winfo file C:\Windows\win.ini

# ACL/permissions for a path.
# Native PowerShell command(s):
#   Get-Acl C:\Windows\win.ini
winfo permissions C:\Windows\win.ini
```

### Processes, users, services, logs

```powershell
# Top processes.
# Native PowerShell command(s):
#   Get-Process | Sort-Object CPU -Descending | Select-Object -First 15
winfo ps top

# Process search by text.
# Native PowerShell command(s):
#   Get-CimInstance Win32_Process | Where-Object { $_.Name -like '*powershell*' -or $_.CommandLine -like '*powershell*' }
winfo ps find powershell

# Process by PID.
# Native PowerShell command(s):
#   Get-CimInstance Win32_Process -Filter "ProcessId=1"
winfo ps pid 1

# Current user/session overview.
# Native PowerShell command(s):
#   whoami
#   quser
winfo user

# Running services.
# Native PowerShell command(s):
#   Get-Service | Where-Object Status -eq Running
winfo services running

# Automatic services not running.
# Native PowerShell command(s):
#   Get-CimInstance Win32_Service | Where-Object { $_.StartMode -eq 'Auto' -and $_.State -ne 'Running' }
winfo services failed

# Service status by name.
# Native PowerShell command(s):
#   Get-Service -Name "*w32time*"
winfo services status w32time

# Recent system logs.
# Native PowerShell command(s):
#   Get-WinEvent -LogName System -MaxEvents 50
winfo logs system

# Recent kernel-related logs.
# Native PowerShell command(s):
#   Get-WinEvent -LogName System -MaxEvents 300 | Where-Object ProviderName -like '*Kernel*' | Select-Object -First 50
winfo logs kernel
```

### Utility commands

```powershell
# Kernel/OS build details.
# Native PowerShell command(s):
#   Get-CimInstance Win32_OperatingSystem | Select-Object Caption,Version,BuildNumber
winfo kernel

# Uptime.
# Native PowerShell command(s):
#   (Get-Date) - (Get-CimInstance Win32_OperatingSystem).LastBootUpTime
winfo uptime

# Hostname/FQDN.
# Native PowerShell command(s):
#   $env:COMPUTERNAME
#   [System.Net.Dns]::GetHostEntry($env:COMPUTERNAME).HostName
winfo hostname

# Environment variables (filtered).
# Native PowerShell command(s):
#   Get-ChildItem Env: | Sort-Object Name
winfo environment

# Human-readable size.
# Native PowerShell command(s):
#   Get-ChildItem C:\Windows\Logs -File -Recurse | Measure-Object Length -Sum
winfo size C:\Windows\Logs

# File and directory counts.
# Native PowerShell command(s):
#   (Get-ChildItem C:\Windows\Logs -File -Recurse).Count
#   (Get-ChildItem C:\Windows\Logs -Directory -Recurse).Count
winfo count C:\Windows\Logs
```

## Troubleshooting

- If script execution is blocked, run from a trusted path and check your execution policy:

  ```powershell
  Get-ExecutionPolicy -List
  ```

- If some network cmdlets are unavailable on older Windows editions, `winfo` will use basic fallbacks where possible.
- Some log/service/hardware views may need elevated PowerShell for complete output.

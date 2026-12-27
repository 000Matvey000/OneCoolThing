[CmdletBinding()]
param(
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$CliArgs = @()
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$script:ScriptName = "winfo"
$script:Version = "1.0.0"
$script:OutputMode = "text"

function Test-CommandAvailable {
    param([Parameter(Mandatory = $true)][string]$Name)
    return [bool](Get-Command -Name $Name -ErrorAction SilentlyContinue)
}

function Write-Section {
    param([Parameter(Mandatory = $true)][string]$Title)
    Write-Output ""
    Write-Output "== $Title =="
}

function Write-KeyValue {
    param(
        [Parameter(Mandatory = $true)][string]$Key,
        [Parameter(Mandatory = $true)][string]$Value
    )
    Write-Output ("  {0,-22} {1}" -f $Key, $Value)
}

function Write-IndentedText {
    param([Parameter(Mandatory = $true)][string]$Text)
    if ([string]::IsNullOrWhiteSpace($Text)) { return }
    ($Text -split "`r?`n") | ForEach-Object {
        if (-not [string]::IsNullOrWhiteSpace($_)) {
            Write-Output "  $_"
        }
    }
}

function Write-IndentedTable {
    param(
        [object[]]$Rows
    )
    if (-not $Rows -or $Rows.Count -eq 0) {
        Write-Output "  n/a"
        return
    }
    $formatted = ($Rows | Format-Table -AutoSize | Out-String -Width 320).TrimEnd()
    Write-IndentedText -Text $formatted
}

function Format-Bytes {
    param([double]$Bytes)
    if ($Bytes -lt 0) { $Bytes = 0 }
    $units = @("B", "KB", "MB", "GB", "TB", "PB")
    $idx = 0
    while ($Bytes -ge 1024 -and $idx -lt ($units.Count - 1)) {
        $Bytes = $Bytes / 1024
        $idx++
    }
    return ("{0:N1} {1}" -f $Bytes, $units[$idx])
}

function Format-Kilobytes {
    param([double]$Kilobytes)
    return (Format-Bytes -Bytes ($Kilobytes * 1KB))
}

function Get-UptimeSpan {
    $os = Get-CimInstance Win32_OperatingSystem
    return (New-TimeSpan -Start $os.LastBootUpTime -End (Get-Date))
}

function Get-UptimeText {
    $span = Get-UptimeSpan
    return ("{0}d {1}h {2}m" -f [int]$span.Days, [int]$span.Hours, [int]$span.Minutes)
}

function Get-CpuSnapshot {
    $cpus = @(Get-CimInstance Win32_Processor)
    if ($cpus.Count -eq 0) {
        return [pscustomobject]@{
            Model    = "n/a"
            Physical = "n/a"
            Logical  = "n/a"
        }
    }

    $model = ($cpus[0].Name).Trim()
    $physical = ($cpus | Measure-Object -Property NumberOfCores -Sum).Sum
    $logical = ($cpus | Measure-Object -Property NumberOfLogicalProcessors -Sum).Sum

    return [pscustomobject]@{
        Model    = $model
        Physical = $physical
        Logical  = $logical
    }
}

function Get-CpuUsagePercent {
    if (Test-CommandAvailable -Name "Get-Counter") {
        try {
            $counter = Get-Counter "\Processor(_Total)\% Processor Time" -SampleInterval 1 -MaxSamples 1 -ErrorAction Stop
            return [math]::Round($counter.CounterSamples[0].CookedValue, 0)
        }
        catch {
            Write-Warning "Unable to query CPU counter; using fallback perf class."
        }
    }

    try {
        $perf = Get-CimInstance Win32_PerfFormattedData_PerfOS_Processor -Filter "Name='_Total'" -ErrorAction Stop
        return [int]$perf.PercentProcessorTime
    }
    catch {
        Write-Warning "Unable to query CPU usage."
        return $null
    }
}

function Get-MemorySnapshot {
    $os = Get-CimInstance Win32_OperatingSystem
    $totalKb = [double]$os.TotalVisibleMemorySize
    $freeKb = [double]$os.FreePhysicalMemory
    $usedKb = [math]::Max(0.0, ($totalKb - $freeKb))
    $usedPct = if ($totalKb -gt 0) { ($usedKb * 100 / $totalKb) } else { 0 }

    $swapTotalKb = [math]::Max(0.0, ([double]$os.TotalVirtualMemorySize - $totalKb))
    $swapFreeKb = [math]::Max(0.0, ([double]$os.FreeVirtualMemory - $freeKb))
    $swapUsedKb = [math]::Max(0.0, ($swapTotalKb - $swapFreeKb))
    $swapPct = if ($swapTotalKb -gt 0) { ($swapUsedKb * 100 / $swapTotalKb) } else { 0 }

    return [pscustomobject]@{
        TotalKb    = $totalKb
        UsedKb     = $usedKb
        FreeKb     = $freeKb
        UsedPct    = $usedPct
        SwapTotalKb = $swapTotalKb
        SwapUsedKb  = $swapUsedKb
        SwapFreeKb  = $swapFreeKb
        SwapPct     = $swapPct
    }
}

function Get-SystemDriveSnapshot {
    $drive = ($env:SystemDrive | ForEach-Object { $_.TrimEnd("\") })
    if ([string]::IsNullOrWhiteSpace($drive)) { $drive = "C:" }

    $disk = Get-CimInstance Win32_LogicalDisk -Filter "DeviceID='$drive'" | Select-Object -First 1
    if (-not $disk) {
        return [pscustomobject]@{
            Drive      = $drive
            TotalBytes = 0
            UsedBytes  = 0
            FreeBytes  = 0
            UsedPct    = 0
        }
    }

    $total = [double]$disk.Size
    $free = [double]$disk.FreeSpace
    $used = [math]::Max(0.0, ($total - $free))
    $usedPct = if ($total -gt 0) { ($used * 100 / $total) } else { 0 }

    return [pscustomobject]@{
        Drive      = $drive
        TotalBytes = $total
        UsedBytes  = $used
        FreeBytes  = $free
        UsedPct    = $usedPct
    }
}

function Get-PrimaryIPv4 {
    if ((Test-CommandAvailable -Name "Get-NetRoute") -and (Test-CommandAvailable -Name "Get-NetIPAddress")) {
        $route = Get-NetRoute -DestinationPrefix "0.0.0.0/0" -ErrorAction SilentlyContinue |
            Sort-Object RouteMetric, InterfaceMetric |
            Select-Object -First 1

        if ($route) {
            $ip = Get-NetIPAddress -InterfaceIndex $route.InterfaceIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue |
                Where-Object { $_.IPAddress -and $_.IPAddress -notlike "169.254.*" } |
                Select-Object -First 1 -ExpandProperty IPAddress
            if ($ip) { return $ip }
        }
    }

    if (Test-CommandAvailable -Name "ipconfig") {
        $line = ipconfig | Select-String -Pattern "IPv4 Address|IPv4-adress|IPv4-Adresse" | Select-Object -First 1
        if ($line) {
            return (($line.ToString() -replace ".*:\s*", "").Trim())
        }
    }

    return ""
}

function Get-DefaultGateway {
    if (Test-CommandAvailable -Name "Get-NetRoute") {
        $route = Get-NetRoute -DestinationPrefix "0.0.0.0/0" -ErrorAction SilentlyContinue |
            Sort-Object RouteMetric, InterfaceMetric |
            Select-Object -First 1
        if ($route) {
            return $route.NextHop
        }
    }
    return ""
}

function Get-DnsServers {
    if (Test-CommandAvailable -Name "Get-DnsClientServerAddress") {
        return @(Get-DnsClientServerAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
            ForEach-Object { $_.ServerAddresses } |
            Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
            Sort-Object -Unique)
    }
    return @()
}

function Get-LogicalDisks {
    return @(Get-CimInstance Win32_LogicalDisk -Filter "DriveType=3")
}

function Show-Overview {
    $os = Get-CimInstance Win32_OperatingSystem
    $cpu = Get-CpuSnapshot
    $mem = Get-MemorySnapshot
    $drive = Get-SystemDriveSnapshot
    $ip = Get-PrimaryIPv4
    $dns = @(Get-DnsServers)

    if ($script:OutputMode -eq "json") {
        $obj = [ordered]@{
            hostname                 = $env:COMPUTERNAME
            os                       = $os.Caption
            kernel                   = $os.BuildNumber
            architecture             = $os.OSArchitecture
            uptime                   = Get-UptimeText
            user                     = "$env:USERDOMAIN\$env:USERNAME"
            shell                    = "PowerShell $($PSVersionTable.PSVersion)"
            cpu_model                = $cpu.Model
            cpu_physical_cores       = $cpu.Physical
            cpu_logical_cores        = $cpu.Logical
            ram_total_kb             = [math]::Round($mem.TotalKb, 0)
            ram_available_kb         = [math]::Round($mem.FreeKb, 0)
            swap_total_kb            = [math]::Round($mem.SwapTotalKb, 0)
            swap_used_kb             = [math]::Round($mem.SwapUsedKb, 0)
            system_drive             = $drive.Drive
            system_drive_total_bytes = [math]::Round($drive.TotalBytes, 0)
            system_drive_used_bytes  = [math]::Round($drive.UsedBytes, 0)
            system_drive_used_percent = [math]::Round($drive.UsedPct, 0)
            primary_ip               = $ip
            dns_servers              = $dns
        }

        Write-Output ($obj | ConvertTo-Json -Depth 4 -Compress)
        return
    }

    Write-Section "System Overview"
    Write-KeyValue "Hostname" ($env:COMPUTERNAME)
    Write-KeyValue "OS" ($os.Caption)
    Write-KeyValue "Kernel Build" ($os.BuildNumber)
    Write-KeyValue "Architecture" ($os.OSArchitecture)
    Write-KeyValue "Uptime" (Get-UptimeText)
    Write-KeyValue "User" ("$env:USERDOMAIN\$env:USERNAME")
    Write-KeyValue "Shell" ("PowerShell $($PSVersionTable.PSVersion)")
    Write-KeyValue "CPU" ($cpu.Model)
    Write-KeyValue "CPU Cores" ("physical $($cpu.Physical) / logical $($cpu.Logical)")
    Write-KeyValue "RAM" ("used $(Format-Kilobytes $mem.UsedKb) / $(Format-Kilobytes $mem.TotalKb)")

    if ($mem.SwapTotalKb -gt 0) {
        Write-KeyValue "Swap" ("used $(Format-Kilobytes $mem.SwapUsedKb) / $(Format-Kilobytes $mem.SwapTotalKb) ({0:N0}%)" -f $mem.SwapPct)
    }
    else {
        Write-KeyValue "Swap" "not configured"
    }

    Write-KeyValue "System Drive" ("$($drive.Drive) used $(Format-Bytes $drive.UsedBytes) / $(Format-Bytes $drive.TotalBytes) ({0:N0}%)" -f $drive.UsedPct)
    Write-KeyValue "Primary IPv4" ($(if ($ip) { $ip } else { "n/a" }))
    $gateway = Get-DefaultGateway
    Write-KeyValue "Default Gateway" ($(if ($gateway) { $gateway } else { "n/a" }))
    Write-KeyValue "DNS" ($(if ($dns.Count -gt 0) { $dns -join ", " } else { "n/a" }))
}

function Show-Cpu {
    param([string]$Sub = "")

    $cpu = Get-CpuSnapshot
    $usage = Get-CpuUsagePercent
    $os = Get-CimInstance Win32_OperatingSystem

    Write-Section "CPU"
    Write-KeyValue "Model" ($cpu.Model)
    Write-KeyValue "Architecture" ($os.OSArchitecture)
    Write-KeyValue "Cores" ("physical $($cpu.Physical) / logical $($cpu.Logical)")
    Write-KeyValue "Usage" ($(if ($null -ne $usage) { "$usage%" } else { "n/a" }))

    if ($Sub -eq "top" -or [string]::IsNullOrWhiteSpace($Sub)) {
        Write-Section "Top CPU Processes"
        $rows = @(Get-Process -ErrorAction SilentlyContinue |
            Sort-Object CPU -Descending |
            Select-Object -First 10 `
                Id,
                ProcessName,
                @{ Name = "CPU(s)"; Expression = { if ($_.CPU) { [math]::Round($_.CPU, 2) } else { 0 } } },
                @{ Name = "WorkingSetMB"; Expression = { [math]::Round($_.WS / 1MB, 2) } })
        Write-IndentedTable -Rows $rows
    }
}

function Show-Memory {
    param([string]$Sub = "")

    $mem = Get-MemorySnapshot
    Write-Section "Memory"
    Write-KeyValue "Total" (Format-Kilobytes $mem.TotalKb)
    Write-KeyValue "Used" (Format-Kilobytes $mem.UsedKb)
    Write-KeyValue "Available" (Format-Kilobytes $mem.FreeKb)
    Write-KeyValue "Utilization" ("{0:N0}%" -f $mem.UsedPct)

    if ($mem.SwapTotalKb -gt 0) {
        Write-KeyValue "Swap" ("$(Format-Kilobytes $mem.SwapUsedKb) / $(Format-Kilobytes $mem.SwapTotalKb) ({0:N0}%)" -f $mem.SwapPct)
    }
    else {
        Write-KeyValue "Swap" "not configured"
    }

    if ($Sub -eq "top" -or [string]::IsNullOrWhiteSpace($Sub)) {
        Write-Section "Top Memory Processes"
        $rows = @(Get-Process -ErrorAction SilentlyContinue |
            Sort-Object WS -Descending |
            Select-Object -First 10 `
                Id,
                ProcessName,
                @{ Name = "WorkingSetMB"; Expression = { [math]::Round($_.WS / 1MB, 2) } },
                @{ Name = "CPU(s)"; Expression = { if ($_.CPU) { [math]::Round($_.CPU, 2) } else { 0 } } })
        Write-IndentedTable -Rows $rows
    }
}

function Show-Disk {
    param(
        [string]$Sub = "usage",
        [string]$PathArg = ""
    )

    switch ($Sub) {
        "" { $Sub = "usage" }
        "list" { }
        "usage" { }
        "largest" { }
        default { throw "Unknown disk subcommand: $Sub" }
    }

    if ($Sub -eq "largest") {
        $target = if ([string]::IsNullOrWhiteSpace($PathArg)) { "." } else { $PathArg }
        if (-not (Test-Path -LiteralPath $target -PathType Container)) {
            throw "Directory not found: $target"
        }

        Write-Section "Largest items in $target"
        $rows = @(Get-ChildItem -LiteralPath $target -File -Recurse -Force -ErrorAction SilentlyContinue |
            Sort-Object Length -Descending |
            Select-Object -First 20 `
                FullName,
                @{ Name = "Size"; Expression = { Format-Bytes -Bytes $_.Length } })
        Write-IndentedTable -Rows $rows
        return
    }

    Write-Section "Disk Usage"
    $rows = @(Get-LogicalDisks | ForEach-Object {
            $total = [double]$_.Size
            $free = [double]$_.FreeSpace
            $used = [math]::Max(0.0, ($total - $free))
            $pct = if ($total -gt 0) { [math]::Round(($used * 100 / $total), 0) } else { 0 }
            [pscustomobject]@{
                Drive      = $_.DeviceID
                Label      = $_.VolumeName
                FileSystem = $_.FileSystem
                Used       = (Format-Bytes -Bytes $used)
                Free       = (Format-Bytes -Bytes $free)
                Total      = (Format-Bytes -Bytes $total)
                UsedPct    = "$pct%"
            }
        })
    Write-IndentedTable -Rows $rows
}

function Get-NetworkInterfaces {
    if (Test-CommandAvailable -Name "Get-NetIPAddress") {
        return @(Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
            Where-Object { $_.IPAddress -and $_.IPAddress -notlike "169.254.*" } |
            Select-Object InterfaceAlias, IPAddress, PrefixLength)
    }
    return @()
}

function Show-Network {
    param(
        [string]$Sub = "overview",
        [string]$Extra = ""
    )

    switch ($Sub) {
        "" { $Sub = "overview" }
        "overview" { }
        "interfaces" { }
        "connections" { }
        "ports" { }
        "dns" { }
        "ping" { }
        default { throw "Unknown network subcommand: $Sub" }
    }

    switch ($Sub) {
        "overview" {
            Write-Section "Network"
            Write-KeyValue "Interfaces" ""
            $ifaces = @(Get-NetworkInterfaces)
            if ($ifaces.Count -gt 0) {
                Write-IndentedTable -Rows $ifaces
            }
            else {
                Write-Output "  n/a"
            }

            $gateway = Get-DefaultGateway
            Write-KeyValue "Default Gateway" ($(if ($gateway) { $gateway } else { "n/a" }))
            $dns = @(Get-DnsServers)
            Write-KeyValue "DNS" ($(if ($dns.Count -gt 0) { $dns -join ", " } else { "n/a" }))
        }
        "interfaces" {
            Write-Section "Network Interfaces"
            $ifaces = @(Get-NetworkInterfaces)
            Write-IndentedTable -Rows $ifaces
        }
        "connections" {
            Write-Section "Active Connections"
            if (Test-CommandAvailable -Name "Get-NetTCPConnection") {
                $rows = @(Get-NetTCPConnection -ErrorAction SilentlyContinue |
                    Select-Object -First 100 LocalAddress, LocalPort, RemoteAddress, RemotePort, State, OwningProcess)
                Write-IndentedTable -Rows $rows
            }
            else {
                Write-IndentedText -Text (netstat -ano | Out-String)
            }
        }
        "ports" {
            Write-Section "Listening Ports"
            if (Test-CommandAvailable -Name "Get-NetTCPConnection") {
                $rows = @(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue |
                    Select-Object LocalAddress, LocalPort, OwningProcess, State)
                Write-IndentedTable -Rows $rows
            }
            else {
                Write-IndentedText -Text (netstat -ano | Select-String "LISTENING" | Out-String)
            }
        }
        "dns" {
            Write-Section "DNS"
            $dns = @(Get-DnsServers)
            if ($dns.Count -gt 0) {
                $rows = @($dns | ForEach-Object { [pscustomobject]@{ Server = $_ } })
                Write-IndentedTable -Rows $rows
            }
            else {
                Write-Output "  n/a"
            }
        }
        "ping" {
            if ([string]::IsNullOrWhiteSpace($Extra)) {
                throw "Usage: winfo net ping <host>"
            }
            Write-Section "Ping $Extra"
            $rows = @(Test-Connection -TargetName $Extra -Count 4 -ErrorAction SilentlyContinue |
                Select-Object Address, ResponseTime, Status)
            Write-IndentedTable -Rows $rows
        }
    }
}

function Show-Tree {
    param(
        [string]$Root = ".",
        [string[]]$TreeArgs = @()
    )

    $depth = 3
    $mode = "all"
    $showHidden = $false

    for ($i = 0; $i -lt $TreeArgs.Count; $i++) {
        $arg = $TreeArgs[$i]
        switch ($arg) {
            "--depth" {
                if ($i + 1 -ge $TreeArgs.Count) { throw "Missing value for --depth" }
                $nextValue = $TreeArgs[$i + 1]
                $parsedDepth = 0
                if (-not [int]::TryParse($nextValue, [ref]$parsedDepth) -or $parsedDepth -lt 0) {
                    throw "--depth must be a non-negative integer"
                }
                $depth = $parsedDepth
                $i++
            }
            "--files" { $mode = "files" }
            "--dirs" { $mode = "dirs" }
            "--hidden" { $showHidden = $true }
            default {
                if ($arg.StartsWith("--")) {
                    throw "Unknown tree option: $arg"
                }
            }
        }
    }

    if (-not (Test-Path -LiteralPath $Root -PathType Container)) {
        throw "Directory not found: $Root"
    }

    $resolvedRoot = (Resolve-Path -LiteralPath $Root).Path.TrimEnd("\")
    Write-Section "Tree: $resolvedRoot"

    $items = @(Get-ChildItem -LiteralPath $resolvedRoot -Recurse -Force -ErrorAction SilentlyContinue | Sort-Object FullName)
    $count = 0
    $dirCount = 0
    $fileCount = 0

    foreach ($item in $items) {
        $isDir = [bool]$item.PSIsContainer
        if ($mode -eq "files" -and $isDir) { continue }
        if ($mode -eq "dirs" -and -not $isDir) { continue }
        if (-not $showHidden -and (($item.Attributes -band [IO.FileAttributes]::Hidden) -ne 0)) { continue }

        $relative = $item.FullName.Substring($resolvedRoot.Length).TrimStart("\")
        if ([string]::IsNullOrWhiteSpace($relative)) { continue }

        $parts = @($relative -split "\\")
        if ($parts.Count -gt $depth) { continue }

        $level = [math]::Max(0, $parts.Count - 1)
        $prefix = ("|  " * $level)

        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            $target = ""
            try {
                $target = (Get-Item -LiteralPath $item.FullName -Force).LinkTarget
            }
            catch { }
            if ([string]::IsNullOrWhiteSpace($target)) {
                Write-Output "  $prefix|- $($item.Name)"
            }
            else {
                Write-Output "  $prefix|- $($item.Name) -> $target"
            }
        }
        else {
            Write-Output "  $prefix|- $($item.Name)"
        }

        $count++
        if ($isDir) { $dirCount++ } else { $fileCount++ }
    }

    Write-KeyValue "Items" "$count (dirs: $dirCount, files: $fileCount)"
}

function Parse-ModifiedDays {
    param([string]$Value)
    $match = [regex]::Match($Value, "^(?<days>\d+)d$")
    if (-not $match.Success) {
        throw "Invalid --modified value: $Value (expected Nd, for example 7d)"
    }
    return [int]$match.Groups["days"].Value
}

function Parse-SizeFilter {
    param([string]$Value)
    $match = [regex]::Match($Value, "^(?<op>[+-]?)(?<num>\d+)(?<unit>[KkMmGgTt]?)$")
    if (-not $match.Success) {
        throw "Invalid --size value: $Value (examples: +100M, -1G, 50K)"
    }

    $num = [double]$match.Groups["num"].Value
    $unit = $match.Groups["unit"].Value.ToUpperInvariant()
    $multiplier = switch ($unit) {
        "K" { 1KB }
        "M" { 1MB }
        "G" { 1GB }
        "T" { 1TB }
        default { 1 }
    }

    return [pscustomobject]@{
        Operator = $match.Groups["op"].Value
        Bytes    = [double]($num * $multiplier)
    }
}

function Show-Find {
    param([string[]]$FindArgs = @())

    $name = ""
    $root = "."
    $typeFilter = ""
    $sizeExpr = ""
    $modifiedExpr = ""
    $ignoreCase = $false

    for ($i = 0; $i -lt $FindArgs.Count; $i++) {
        $arg = $FindArgs[$i]
        switch ($arg) {
            "--name" {
                if ($i + 1 -ge $FindArgs.Count) { throw "Missing value for --name" }
                $name = $FindArgs[$i + 1]
                $i++
            }
            "--path" {
                if ($i + 1 -ge $FindArgs.Count) { throw "Missing value for --path" }
                $root = $FindArgs[$i + 1]
                $i++
            }
            "--type" {
                if ($i + 1 -ge $FindArgs.Count) { throw "Missing value for --type" }
                $typeFilter = $FindArgs[$i + 1]
                $i++
            }
            "--size" {
                if ($i + 1 -ge $FindArgs.Count) { throw "Missing value for --size" }
                $sizeExpr = $FindArgs[$i + 1]
                $i++
            }
            "--modified" {
                if ($i + 1 -ge $FindArgs.Count) { throw "Missing value for --modified" }
                $modifiedExpr = $FindArgs[$i + 1]
                $i++
            }
            "-i" { $ignoreCase = $true }
            "--ignore-case" { $ignoreCase = $true }
            default {
                if ($arg.StartsWith("--")) { throw "Unknown find option: $arg" }
                if ([string]::IsNullOrWhiteSpace($name)) {
                    $name = $arg
                }
                elseif ($root -eq ".") {
                    $root = $arg
                }
            }
        }
    }

    if ([string]::IsNullOrWhiteSpace($name)) { $name = "*" }
    if (-not (Test-Path -LiteralPath $root -PathType Container)) {
        throw "Search root not found: $root"
    }

    if (-not [string]::IsNullOrWhiteSpace($typeFilter) -and $typeFilter -notin @("file", "dir")) {
        throw "Invalid --type value: $typeFilter (expected file or dir)"
    }

    $sizeRule = $null
    if (-not [string]::IsNullOrWhiteSpace($sizeExpr)) {
        $sizeRule = Parse-SizeFilter -Value $sizeExpr
    }

    $modifiedDays = $null
    if (-not [string]::IsNullOrWhiteSpace($modifiedExpr)) {
        $modifiedDays = Parse-ModifiedDays -Value $modifiedExpr
    }

    Write-Section "Find"
    Write-KeyValue "Root" ((Resolve-Path -LiteralPath $root).Path)
    Write-KeyValue "Pattern" $name

    $cutoff = if ($null -ne $modifiedDays) { (Get-Date).AddDays(-$modifiedDays) } else { $null }

    $matches = 0
    $items = @(Get-ChildItem -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue)
    foreach ($item in $items) {
        $isMatch = if ($ignoreCase) {
            $item.Name -ilike $name
        }
        else {
            $item.Name -clike $name
        }

        if (-not $isMatch) { continue }
        if ($typeFilter -eq "file" -and $item.PSIsContainer) { continue }
        if ($typeFilter -eq "dir" -and -not $item.PSIsContainer) { continue }
        if ($null -ne $cutoff -and $item.LastWriteTime -lt $cutoff) { continue }

        if ($sizeRule -and $item.PSIsContainer) { continue }
        if ($sizeRule -and -not $item.PSIsContainer) {
            $len = [double]$item.Length
            switch ($sizeRule.Operator) {
                "+" { if ($len -le $sizeRule.Bytes) { continue } }
                "-" { if ($len -ge $sizeRule.Bytes) { continue } }
                default { if ($len -ne $sizeRule.Bytes) { continue } }
            }
        }

        $size = if ($item.PSIsContainer) { 0 } else { [double]$item.Length }
        $kind = if ($item.PSIsContainer) { "Directory" } else { "File" }
        Write-Output ("  {0} | {1} bytes | {2} | {3}" -f $item.FullName, [math]::Round($size, 0), $item.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"), $kind)
        $matches++
    }

    Write-KeyValue "Matches" "$matches"
    Write-KeyValue "Note" "Use --type file|dir, --size +100M, --modified 7d"
}

function Show-Processes {
    param(
        [string]$Sub = "top",
        [string]$Arg = ""
    )

    switch ($Sub) {
        "" { $Sub = "top" }
        "top" { }
        "find" { }
        "pid" { }
        default { throw "Unknown process subcommand: $Sub" }
    }

    switch ($Sub) {
        "top" {
            Write-Section "Top Processes"
            $rows = @(Get-Process -ErrorAction SilentlyContinue |
                Sort-Object CPU -Descending |
                Select-Object -First 15 `
                    Id,
                    ProcessName,
                    @{ Name = "CPU(s)"; Expression = { if ($_.CPU) { [math]::Round($_.CPU, 2) } else { 0 } } },
                    @{ Name = "WorkingSetMB"; Expression = { [math]::Round($_.WS / 1MB, 2) } })
            Write-IndentedTable -Rows $rows
        }
        "find" {
            if ([string]::IsNullOrWhiteSpace($Arg)) {
                throw "Usage: winfo ps find <name>"
            }
            Write-Section "Process search: $Arg"
            $rows = @(Get-CimInstance Win32_Process -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -like "*$Arg*" -or $_.CommandLine -like "*$Arg*" } |
                Select-Object -First 50 ProcessId, Name, CommandLine)
            Write-IndentedTable -Rows $rows
        }
        "pid" {
            if ([string]::IsNullOrWhiteSpace($Arg)) {
                throw "Usage: winfo ps pid <pid>"
            }
            $pidValue = 0
            if (-not [int]::TryParse($Arg, [ref]$pidValue)) {
                throw "PID must be an integer: $Arg"
            }
            Write-Section "Process PID $pidValue"
            $rows = @(Get-CimInstance Win32_Process -Filter "ProcessId=$pidValue" -ErrorAction SilentlyContinue |
                Select-Object ProcessId, Name, ExecutablePath, CommandLine)
            if ($rows.Count -eq 0) {
                throw "Process not found for PID: $pidValue"
            }
            Write-IndentedTable -Rows $rows
        }
    }
}

function Show-UserSessions {
    Write-Section "User / Sessions"
    Write-KeyValue "Current User" ("$env:USERDOMAIN\$env:USERNAME")
    Write-KeyValue "Computer" $env:COMPUTERNAME
    Write-KeyValue "Identity" ($(try { whoami } catch { "n/a" }))
    Write-KeyValue "Home" $HOME
    Write-KeyValue "Shell" ("PowerShell $($PSVersionTable.PSVersion)")
    Write-KeyValue "Logged-in users" ""

    if (Test-CommandAvailable -Name "quser") {
        Write-IndentedText -Text (quser 2>$null | Out-String)
    }
    elseif (Test-CommandAvailable -Name "query") {
        Write-IndentedText -Text (query user 2>$null | Out-String)
    }
    else {
        Write-Output "  query/quser is not available"
    }
}

function Show-Services {
    param(
        [string]$Sub = "running",
        [string]$Name = ""
    )

    switch ($Sub) {
        "" { $Sub = "running" }
        "running" { }
        "failed" { }
        "status" { }
        default { throw "Unknown services subcommand: $Sub" }
    }

    switch ($Sub) {
        "running" {
            Write-Section "Running services"
            $rows = @(Get-Service -ErrorAction SilentlyContinue |
                Where-Object { $_.Status -eq "Running" } |
                Sort-Object DisplayName |
                Select-Object -First 100 Status, Name, DisplayName)
            Write-IndentedTable -Rows $rows
        }
        "failed" {
            Write-Section "Auto services not running"
            $rows = @(Get-CimInstance Win32_Service -ErrorAction SilentlyContinue |
                Where-Object { $_.StartMode -eq "Auto" -and $_.State -ne "Running" } |
                Sort-Object Name |
                Select-Object -First 100 Name, State, StartMode, ExitCode)
            Write-IndentedTable -Rows $rows
        }
        "status" {
            if ([string]::IsNullOrWhiteSpace($Name)) {
                throw "Usage: winfo services status <name>"
            }
            Write-Section "Service status: $Name"
            $rows = @(Get-Service -Name "*$Name*" -ErrorAction SilentlyContinue |
                Select-Object Status, Name, DisplayName, StartType)
            if ($rows.Count -eq 0) {
                throw "Service not found: $Name"
            }
            Write-IndentedTable -Rows $rows
        }
    }
}

function Format-EventMessage {
    param([string]$Message)
    if ([string]::IsNullOrWhiteSpace($Message)) { return "(no message)" }
    $clean = (($Message -replace "\s+", " ").Trim())
    if ($clean.Length -gt 140) {
        return ($clean.Substring(0, 140) + "...")
    }
    return $clean
}

function Show-Logs {
    param(
        [string]$Sub = "system",
        [string]$ServiceName = ""
    )

    if (-not (Test-CommandAvailable -Name "Get-WinEvent")) {
        throw "Get-WinEvent is not available on this system."
    }

    switch ($Sub) {
        "" { $Sub = "system" }
        "system" { }
        "kernel" { }
        "service" { }
        default { throw "Unknown logs subcommand: $Sub" }
    }

    $events = @()
    switch ($Sub) {
        "system" {
            Write-Section "Recent system logs"
            $events = @(Get-WinEvent -LogName System -MaxEvents 50 -ErrorAction SilentlyContinue)
        }
        "kernel" {
            Write-Section "Kernel logs"
            $events = @(Get-WinEvent -LogName System -MaxEvents 300 -ErrorAction SilentlyContinue |
                Where-Object { $_.ProviderName -like "*Kernel*" } |
                Select-Object -First 50)
        }
        "service" {
            if ([string]::IsNullOrWhiteSpace($ServiceName)) {
                throw "Usage: winfo logs service <name>"
            }
            Write-Section "Logs for service: $ServiceName"
            $events = @(Get-WinEvent -LogName System -MaxEvents 500 -ErrorAction SilentlyContinue |
                Where-Object {
                    $_.ProviderName -like "*$ServiceName*" -or
                    $_.Message -like "*$ServiceName*"
                } |
                Select-Object -First 50)
            if ($events.Count -eq 0) {
                $events = @(Get-WinEvent -LogName Application -MaxEvents 500 -ErrorAction SilentlyContinue |
                    Where-Object {
                        $_.ProviderName -like "*$ServiceName*" -or
                        $_.Message -like "*$ServiceName*"
                    } |
                    Select-Object -First 50)
            }
        }
    }

    $rows = @($events | Select-Object `
            @{ Name = "Time"; Expression = { $_.TimeCreated } },
            Id,
            @{ Name = "Level"; Expression = { $_.LevelDisplayName } },
            @{ Name = "Provider"; Expression = { $_.ProviderName } },
            @{ Name = "Message"; Expression = { Format-EventMessage -Message $_.Message } })
    Write-IndentedTable -Rows $rows
}

function Show-Health {
    Write-Section "System Health"

    $cpu = Get-CpuUsagePercent
    $mem = Get-MemorySnapshot
    $drive = Get-SystemDriveSnapshot
    $uptime = Get-UptimeText

    Write-KeyValue "CPU" ($(if ($null -ne $cpu) { "$cpu%" } else { "n/a" }))
    Write-KeyValue "Memory" ("{0:N0}%" -f $mem.UsedPct)
    Write-KeyValue "Disk $($drive.Drive)" ("{0:N0}%" -f $drive.UsedPct)
    Write-KeyValue "Swap" ($(if ($mem.SwapTotalKb -gt 0) { ("{0:N0}%" -f $mem.SwapPct) } else { "n/a" }))
    Write-KeyValue "Uptime" $uptime

    $failedCount = @(Get-CimInstance Win32_Service -ErrorAction SilentlyContinue |
        Where-Object { $_.StartMode -eq "Auto" -and $_.State -ne "Running" }).Count
    Write-KeyValue "Auto services down" "$failedCount"
}

function Show-Kernel {
    Write-Section "Kernel"
    $os = Get-CimInstance Win32_OperatingSystem
    Write-KeyValue "Name" $os.Caption
    Write-KeyValue "Version" $os.Version
    Write-KeyValue "Build" $os.BuildNumber
}

function Show-UptimeCmd {
    Write-Section "Uptime"
    Write-KeyValue "Uptime" (Get-UptimeText)
}

function Show-HostnameCmd {
    Write-Section "Hostname"
    Write-KeyValue "ComputerName" $env:COMPUTERNAME
    try {
        $fqdn = [System.Net.Dns]::GetHostEntry($env:COMPUTERNAME).HostName
        Write-KeyValue "FQDN" $fqdn
    }
    catch {
        Write-KeyValue "FQDN" "n/a"
    }
}

function Show-Environment {
    Write-Section "Environment"
    $rows = @(Get-ChildItem Env: |
        Sort-Object Name |
        Where-Object { $_.Name -notmatch "TOKEN|KEY|SECRET|PASSWORD|PASS" } |
        Select-Object @{ Name = "Entry"; Expression = { "$($_.Name)=$($_.Value)" } })
    Write-IndentedTable -Rows $rows
}

function Show-FileInfo {
    param([string]$Target = "")
    if ([string]::IsNullOrWhiteSpace($Target)) {
        throw "Usage: winfo file <path>"
    }
    if (-not (Test-Path -LiteralPath $Target)) {
        throw "Path not found: $Target"
    }

    Write-Section "File info: $Target"
    $item = Get-Item -LiteralPath $Target -Force
    $rows = @([pscustomobject]@{
            FullName      = $item.FullName
            Type          = if ($item.PSIsContainer) { "Directory" } else { "File" }
            Size          = if ($item.PSIsContainer) { "n/a" } else { (Format-Bytes -Bytes $item.Length) }
            LastWriteTime = $item.LastWriteTime
            Attributes    = $item.Attributes
        })
    Write-IndentedTable -Rows $rows

    if (-not $item.PSIsContainer -and (Test-CommandAvailable -Name "Get-FileHash")) {
        $hash = Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256 -ErrorAction SilentlyContinue
        if ($hash) {
            Write-KeyValue "SHA256" $hash.Hash
        }
    }
}

function Show-Permissions {
    param([string]$Target = "")
    if ([string]::IsNullOrWhiteSpace($Target)) {
        throw "Usage: winfo permissions <path>"
    }
    if (-not (Test-Path -LiteralPath $Target)) {
        throw "Path not found: $Target"
    }

    Write-Section "Permissions: $Target"
    $acl = Get-Acl -LiteralPath $Target
    Write-KeyValue "Owner" $acl.Owner
    $rows = @($acl.Access | Select-Object IdentityReference, FileSystemRights, AccessControlType, IsInherited)
    Write-IndentedTable -Rows $rows
}

function Show-Size {
    param([string]$Target = "")
    if ([string]::IsNullOrWhiteSpace($Target)) {
        throw "Usage: winfo size <path>"
    }
    if (-not (Test-Path -LiteralPath $Target)) {
        throw "Path not found: $Target"
    }

    Write-Section "Size: $Target"
    $item = Get-Item -LiteralPath $Target -Force
    if (-not $item.PSIsContainer) {
        Write-KeyValue "Size" (Format-Bytes -Bytes $item.Length)
        return
    }

    $sum = (Get-ChildItem -LiteralPath $item.FullName -File -Recurse -Force -ErrorAction SilentlyContinue |
        Measure-Object -Property Length -Sum).Sum
    if ($null -eq $sum) { $sum = 0 }
    Write-KeyValue "Total" (Format-Bytes -Bytes ([double]$sum))
}

function Show-Count {
    param([string]$Target = "")
    if ([string]::IsNullOrWhiteSpace($Target)) {
        throw "Usage: winfo count <path>"
    }
    if (-not (Test-Path -LiteralPath $Target -PathType Container)) {
        throw "Not a directory: $Target"
    }

    Write-Section "Count: $Target"
    $fileCount = @(Get-ChildItem -LiteralPath $Target -File -Recurse -Force -ErrorAction SilentlyContinue).Count
    $dirCount = @(Get-ChildItem -LiteralPath $Target -Directory -Recurse -Force -ErrorAction SilentlyContinue).Count + 1
    Write-KeyValue "Files" "$fileCount"
    Write-KeyValue "Directories" "$dirCount"
}

function Show-Routes {
    Write-Section "Routes"
    if (Test-CommandAvailable -Name "Get-NetRoute") {
        $rows = @(Get-NetRoute -ErrorAction SilentlyContinue |
            Where-Object { $_.AddressFamily -eq "IPv4" } |
            Sort-Object RouteMetric |
            Select-Object -First 100 DestinationPrefix, NextHop, InterfaceAlias, RouteMetric)
        Write-IndentedTable -Rows $rows
    }
    elseif (Test-CommandAvailable -Name "route") {
        Write-IndentedText -Text (route print | Out-String)
    }
    else {
        Write-Output "  route command is not available"
    }
}

function Show-Dns {
    Show-Network -Sub "dns"
}

function Show-Hardware {
    param([string]$Sub = "summary")

    switch ($Sub) {
        "" { $Sub = "summary" }
        "summary" { }
        "usb" { }
        "pci" { }
        "disks" { }
        default { throw "Unknown hardware subcommand: $Sub" }
    }

    switch ($Sub) {
        "summary" {
            Write-Section "Hardware"
            $cs = Get-CimInstance Win32_ComputerSystem
            $cpu = Get-CpuSnapshot
            Write-KeyValue "Manufacturer" $cs.Manufacturer
            Write-KeyValue "Model" $cs.Model
            Write-KeyValue "CPU" $cpu.Model
            Write-KeyValue "RAM" (Format-Bytes -Bytes ([double]$cs.TotalPhysicalMemory))

            Write-Section "Disk devices"
            $rows = @(Get-LogicalDisks | Select-Object DeviceID, VolumeName, FileSystem, `
                    @{ Name = "Size"; Expression = { Format-Bytes -Bytes ([double]$_.Size) } }, `
                    @{ Name = "Free"; Expression = { Format-Bytes -Bytes ([double]$_.FreeSpace) } })
            Write-IndentedTable -Rows $rows
        }
        "usb" {
            Write-Section "USB"
            if (Test-CommandAvailable -Name "Get-PnpDevice") {
                $rows = @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue |
                    Where-Object { $_.Class -eq "USB" } |
                    Select-Object -First 100 Status, Class, FriendlyName)
                Write-IndentedTable -Rows $rows
            }
            else {
                $rows = @(Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue |
                    Where-Object { $_.PNPDeviceID -like "USB*" } |
                    Select-Object -First 100 Name, Manufacturer, PNPDeviceID)
                Write-IndentedTable -Rows $rows
            }
        }
        "pci" {
            Write-Section "PCI"
            $rows = @(Get-CimInstance Win32_PnPEntity -ErrorAction SilentlyContinue |
                Where-Object { $_.PNPDeviceID -like "PCI*" } |
                Select-Object -First 100 Name, Manufacturer, PNPDeviceID)
            Write-IndentedTable -Rows $rows
        }
        "disks" {
            Write-Section "Disks"
            if (Test-CommandAvailable -Name "Get-PhysicalDisk") {
                $rows = @(Get-PhysicalDisk -ErrorAction SilentlyContinue |
                    Select-Object FriendlyName, MediaType, HealthStatus, `
                    @{ Name = "Size"; Expression = { Format-Bytes -Bytes ([double]$_.Size) } })
                Write-IndentedTable -Rows $rows
            }
            else {
                $rows = @(Get-LogicalDisks | Select-Object DeviceID, VolumeName, FileSystem, `
                        @{ Name = "Size"; Expression = { Format-Bytes -Bytes ([double]$_.Size) } }, `
                        @{ Name = "Free"; Expression = { Format-Bytes -Bytes ([double]$_.FreeSpace) } })
                Write-IndentedTable -Rows $rows
            }
        }
    }
}

function Show-Help {
    @"
winfo - Windows diagnostics utility

Usage:
  winfo [command] [subcommand] [options]

Global options:
  -h, --help         Show help
  -v, --version      Show version
  --no-color         Accepted for compatibility (text output is plain by default)
  --plain            Same as --no-color
  --json             JSON output (overview/system)

Main commands:
  system|overview              System dashboard (default)
  cpu [usage|info|top]
  memory|ram [top]
  disk|storage [list|usage|largest <path>]
  network|net [interfaces|connections|ports|dns|ping <host>]
  tree [path] [--depth N] [--files|--dirs] [--hidden]
  find [pattern] [path] [--name PAT] [--path ROOT] [--size +100M] [--modified 7d] [--type file|dir] [-i]
  processes|ps [top|find <name>|pid <pid>]
  user|users|sessions
  services [running|failed|status <name>]
  logs [system|kernel|service <name>]
  health

Additional commands:
  kernel | uptime | hostname | environment
  file <path> | permissions <path> | size <path> | count <path>
  ports | routes | dns
  hardware [usb|pci|disks]

Examples:
  winfo
  winfo cpu top
  winfo memory
  winfo disk largest C:\Windows\Logs
  winfo net ping 1.1.1.1
  winfo tree C:\Windows --depth 2 --dirs
  winfo find "*.log" C:\Windows\Logs --type file
"@ | Write-Output
}

function Show-CommandHelp {
    param([string]$Command = "")
    switch ($Command) {
        "disk" { Write-Output "Usage: winfo disk [list|usage|largest <path>]" }
        "storage" { Write-Output "Usage: winfo storage [list|usage|largest <path>]" }
        "tree" { Write-Output "Usage: winfo tree [path] [--depth N] [--files|--dirs] [--hidden]" }
        "find" { Write-Output "Usage: winfo find [pattern] [path] [--name PAT] [--path ROOT] [--size +100M] [--modified 7d] [--type file|dir] [-i]" }
        default { Show-Help }
    }
}

function Normalize-Primary {
    param([string]$Primary)
    switch ($Primary) {
        "overview" { return "system" }
        "ram" { return "memory" }
        "storage" { return "disk" }
        "net" { return "network" }
        "ps" { return "processes" }
        "users" { return "user" }
        "sessions" { return "user" }
        default { return $Primary }
    }
}

function Parse-GlobalOptions {
    param([string[]]$ArgsList)
    $remaining = New-Object System.Collections.Generic.List[string]
    foreach ($arg in $ArgsList) {
        switch ($arg) {
            "--no-color" { continue }
            "--plain" { continue }
            "--json" { $script:OutputMode = "json"; continue }
            "-h" { Show-Help; exit 0 }
            "--help" { Show-Help; exit 0 }
            "-v" { Write-Output "$script:ScriptName $script:Version"; exit 0 }
            "--version" { Write-Output "$script:ScriptName $script:Version"; exit 0 }
            default { $remaining.Add($arg) }
        }
    }
    return , $remaining.ToArray()
}

function Main {
    param([string[]]$InputArgs = @())

    $argsList = Parse-GlobalOptions -ArgsList $InputArgs

    if ($argsList.Count -eq 0) {
        Show-Overview
        return
    }

    if ($argsList[0] -eq "help") {
        $helpCmd = if ($argsList.Count -gt 1) { $argsList[1] } else { "" }
        Show-CommandHelp -Command $helpCmd
        return
    }

    $command = Normalize-Primary -Primary $argsList[0]
    $sub = if ($argsList.Count -gt 1) { $argsList[1] } else { "" }

    switch ($command) {
        "system" { Show-Overview }
        "cpu" {
            if ($sub -in @("", "usage", "info", "top")) {
                Show-Cpu -Sub $sub
            }
            else {
                throw "Unknown cpu subcommand: $sub"
            }
        }
        "memory" {
            if ($sub -in @("", "top")) {
                Show-Memory -Sub $sub
            }
            else {
                Show-Memory -Sub ""
            }
        }
        "disk" {
            $pathArg = if ($argsList.Count -gt 2) { $argsList[2] } else { "" }
            Show-Disk -Sub $sub -PathArg $pathArg
        }
        "network" {
            $extra = if ($argsList.Count -gt 2) { $argsList[2] } else { "" }
            Show-Network -Sub $sub -Extra $extra
        }
        "tree" {
            if ($argsList.Count -gt 1 -and -not $argsList[1].StartsWith("--")) {
                $root = $argsList[1]
                $treeArgs = if ($argsList.Count -gt 2) { $argsList[2..($argsList.Count - 1)] } else { @() }
                Show-Tree -Root $root -TreeArgs $treeArgs
            }
            else {
                $treeArgs = if ($argsList.Count -gt 1) { $argsList[1..($argsList.Count - 1)] } else { @() }
                Show-Tree -Root "." -TreeArgs $treeArgs
            }
        }
        "find" {
            $findArgs = if ($argsList.Count -gt 1) { $argsList[1..($argsList.Count - 1)] } else { @() }
            Show-Find -FindArgs $findArgs
        }
        "processes" {
            $processArg = if ($argsList.Count -gt 2) { $argsList[2] } else { "" }
            Show-Processes -Sub $sub -Arg $processArg
        }
        "user" { Show-UserSessions }
        "services" {
            $serviceName = if ($argsList.Count -gt 2) { $argsList[2] } else { "" }
            Show-Services -Sub $sub -Name $serviceName
        }
        "logs" {
            $serviceName = if ($argsList.Count -gt 2) { $argsList[2] } else { "" }
            Show-Logs -Sub $sub -ServiceName $serviceName
        }
        "health" { Show-Health }
        "kernel" { Show-Kernel }
        "uptime" { Show-UptimeCmd }
        "hostname" { Show-HostnameCmd }
        "environment" { Show-Environment }
        "file" {
            $target = if ($argsList.Count -gt 1) { $argsList[1] } else { "" }
            Show-FileInfo -Target $target
        }
        "permissions" {
            $target = if ($argsList.Count -gt 1) { $argsList[1] } else { "" }
            Show-Permissions -Target $target
        }
        "size" {
            $target = if ($argsList.Count -gt 1) { $argsList[1] } else { "" }
            Show-Size -Target $target
        }
        "count" {
            $target = if ($argsList.Count -gt 1) { $argsList[1] } else { "" }
            Show-Count -Target $target
        }
        "ports" { Show-Network -Sub "ports" }
        "routes" { Show-Routes }
        "dns" { Show-Dns }
        "hardware" { Show-Hardware -Sub $sub }
        default {
            throw "Unknown command: $($argsList[0])"
        }
    }
}

try {
    Main -InputArgs $CliArgs
}
catch {
    [Console]::Error.WriteLine("ERROR: {0}" -f $_.Exception.Message)
    exit 1
}

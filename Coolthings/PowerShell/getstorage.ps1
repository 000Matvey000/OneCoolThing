# ============================================================
# Hyper-V Host Disk Space Analysis
# READ-ONLY: Does not delete or modify any files
# ============================================================

$Drive = "C:"
$TopFiles = 30
$TopFolders = 20

Write-Host "`n========================================" -ForegroundColor Cyan
Write-Host " HYPER-V HOST DISK SPACE ANALYSIS" -ForegroundColor Cyan
Write-Host "========================================" -ForegroundColor Cyan

# ------------------------------------------------------------
# 1. DISK SPACE SUMMARY
# ------------------------------------------------------------

Write-Host "`n[1] DISK SPACE SUMMARY" -ForegroundColor Yellow

Get-CimInstance Win32_LogicalDisk |
Where-Object { $_.DriveType -eq 3 } |
Select-Object DeviceID,
    @{Name="TotalGB";Expression={[math]::Round($_.Size/1GB,2)}},
    @{Name="UsedGB";Expression={[math]::Round(($_.Size-$_.FreeSpace)/1GB,2)}},
    @{Name="FreeGB";Expression={[math]::Round($_.FreeSpace/1GB,2)}},
    @{Name="UsedPercent";Expression={
        if ($_.Size -gt 0) {
            [math]::Round((($_.Size-$_.FreeSpace)/$_.Size)*100,2)
        }
    }} |
Format-Table -AutoSize


# ------------------------------------------------------------
# 2. LARGEST FILES ON SELECTED DRIVE
# ------------------------------------------------------------

Write-Host "`n[2] TOP $TopFiles LARGEST FILES ON $Drive" -ForegroundColor Yellow

Get-ChildItem -Path "$Drive\" -File -Recurse -Force `
    -ErrorAction SilentlyContinue |
Sort-Object Length -Descending |
Select-Object -First $TopFiles `
    FullName,
    @{Name="SizeGB";Expression={[math]::Round($_.Length/1GB,2)}} |
Format-Table -AutoSize -Wrap


# ------------------------------------------------------------
# 3. FIND HYPER-V VIRTUAL DISKS
# ------------------------------------------------------------

Write-Host "`n[3] HYPER-V VIRTUAL DISK FILES" -ForegroundColor Yellow

$VirtualDisks = Get-ChildItem -Path "$Drive\" -Recurse -Force `
    -Include *.vhd,*.vhdx,*.avhdx `
    -File -ErrorAction SilentlyContinue

$VirtualDisks |
Sort-Object Length -Descending |
Select-Object FullName,
    Extension,
    @{Name="SizeGB";Expression={[math]::Round($_.Length/1GB,2)}} |
Format-Table -AutoSize -Wrap


# ------------------------------------------------------------
# 4. HYPER-V CHECKPOINT FILES
# ------------------------------------------------------------

Write-Host "`n[4] HYPER-V CHECKPOINT FILES" -ForegroundColor Yellow

$Checkpoints = $VirtualDisks |
Where-Object { $_.Extension -eq ".avhdx" }

if ($Checkpoints) {

    $Checkpoints |
    Select-Object FullName,
        @{Name="SizeGB";Expression={[math]::Round($_.Length/1GB,2)}} |
    Format-Table -AutoSize -Wrap

    $TotalCheckpointGB = ($Checkpoints |
        Measure-Object Length -Sum).Sum / 1GB

    Write-Host "Total Checkpoint Size: $([math]::Round($TotalCheckpointGB,2)) GB" `
        -ForegroundColor Red

}
else {
    Write-Host "No checkpoint files found on $Drive."
}


# ------------------------------------------------------------
# 5. LARGEST TOP-LEVEL FOLDERS
# ------------------------------------------------------------

Write-Host "`n[5] TOP $TopFolders LARGEST FOLDERS ON $Drive" -ForegroundColor Yellow

$Folders = Get-ChildItem -Path "$Drive\" -Directory -Force `
    -ErrorAction SilentlyContinue

$FolderSizes = foreach ($Folder in $Folders) {

    $Size = (
        Get-ChildItem -Path $Folder.FullName -File -Recurse -Force `
            -ErrorAction SilentlyContinue |
        Measure-Object -Property Length -Sum
    ).Sum

    [PSCustomObject]@{
        Folder = $Folder.FullName
        SizeGB = [math]::Round($Size/1GB,2)
    }
}

$FolderSizes |
Sort-Object SizeGB -Descending |
Select-Object -First $TopFolders |
Format-Table -AutoSize -Wrap


# ------------------------------------------------------------
# 6. HYPER-V VM DISK INFORMATION
# ------------------------------------------------------------

Write-Host "`n[6] HYPER-V VM DISK INFORMATION" -ForegroundColor Yellow

if (Get-Module -ListAvailable -Name Hyper-V) {

    Import-Module Hyper-V

    Get-VM | ForEach-Object {

        $VM = $_

        Get-VMHardDiskDrive -VMName $VM.Name |
        ForEach-Object {

            $Disk = $_

            try {

                $VHD = Get-VHD -Path $Disk.Path -ErrorAction Stop

                [PSCustomObject]@{
                    VMName = $VM.Name
                    VMState = $VM.State
                    DiskPath = $Disk.Path
                    DiskType = $VHD.VhdType
                    FileSizeGB = [math]::Round($VHD.FileSize/1GB,2)
                    MaxSizeGB = [math]::Round($VHD.Size/1GB,2)
                }

            }
            catch {

                Write-Warning "Unable to inspect disk: $($Disk.Path)"

            }
        }
    } | Format-Table -AutoSize -Wrap

}
else {

    Write-Host "Hyper-V PowerShell module not available." `
        -ForegroundColor Red

}


Write-Host "`n========================================" -ForegroundColor Green
Write-Host " ANALYSIS COMPLETE" -ForegroundColor Green
Write-Host "========================================" -ForegroundColor Green
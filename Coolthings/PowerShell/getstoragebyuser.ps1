# ============================================================
# WINDOWS USER PROFILE DISK SPACE ANALYSIS
# READ-ONLY - NO FILES WILL BE DELETED
# ============================================================

$UsersPath = "C:\Users"
$TopFiles = 30
$TopFolders = 10

function Convert-ToGB {
    param($Bytes)

    return [math]::Round($Bytes / 1GB, 2)
}

Write-Host "`n========================================" -ForegroundColor Cyan
Write-Host " WINDOWS USER PROFILE DISK ANALYSIS" -ForegroundColor Cyan
Write-Host "========================================" -ForegroundColor Cyan


# ------------------------------------------------------------
# 1. USER PROFILE SIZES
# ------------------------------------------------------------

Write-Host "`n[1] USER PROFILE DISK USAGE (LARGEST FIRST)" -ForegroundColor Yellow

$UserProfiles = Get-ChildItem -LiteralPath $UsersPath -Directory -Force `
    -ErrorAction SilentlyContinue

$ProfileResults = foreach ($Profile in $UserProfiles) {

    $Files = Get-ChildItem -LiteralPath $Profile.FullName `
        -File -Recurse -Force -ErrorAction SilentlyContinue

    $Size = ($Files | Measure-Object -Property Length -Sum).Sum

    [PSCustomObject]@{
        UserName = $Profile.Name
        SizeGB   = Convert-ToGB $Size
        Path     = $Profile.FullName
    }
}

$ProfileResults |
Sort-Object SizeGB -Descending |
Format-Table -AutoSize


# ------------------------------------------------------------
# 2. LARGEST SUBFOLDERS FOR EACH USER
# ------------------------------------------------------------

Write-Host "`n[2] TOP $TopFolders LARGEST SUBFOLDERS PER USER" -ForegroundColor Yellow

foreach ($Profile in $UserProfiles) {

    Write-Host "`nUSER: $($Profile.Name)" -ForegroundColor Cyan

    $Folders = Get-ChildItem -LiteralPath $Profile.FullName `
        -Directory -Force -ErrorAction SilentlyContinue

    $FolderResults = foreach ($Folder in $Folders) {

        $Size = (
            Get-ChildItem -LiteralPath $Folder.FullName `
                -File -Recurse -Force -ErrorAction SilentlyContinue |
            Measure-Object -Property Length -Sum
        ).Sum

        [PSCustomObject]@{
            Folder = $Folder.Name
            SizeGB = Convert-ToGB $Size
            Path   = $Folder.FullName
        }
    }

    $FolderResults |
    Sort-Object SizeGB -Descending |
    Select-Object -First $TopFolders |
    Format-Table -AutoSize
}


# ------------------------------------------------------------
# 3. TOP 30 LARGEST FILES ACROSS ALL USERS
# ------------------------------------------------------------

Write-Host "`n[3] TOP $TopFiles LARGEST FILES IN C:\Users" -ForegroundColor Yellow

Get-ChildItem -LiteralPath $UsersPath -File -Recurse -Force `
    -ErrorAction SilentlyContinue |
Sort-Object Length -Descending |
Select-Object -First $TopFiles `
    @{Name="SizeGB";Expression={Convert-ToGB $_.Length}},
    FullName |
Format-Table -AutoSize -Wrap


# ------------------------------------------------------------
# 4. TEMPORARY FILE USAGE BY USER
# ------------------------------------------------------------

Write-Host "`n[4] USER TEMP FOLDER USAGE" -ForegroundColor Yellow

$TempResults = foreach ($Profile in $UserProfiles) {

    $TempPath = Join-Path $Profile.FullName "AppData\Local\Temp"

    if (Test-Path -LiteralPath $TempPath) {

        $Size = (
            Get-ChildItem -LiteralPath $TempPath `
                -File -Recurse -Force -ErrorAction SilentlyContinue |
            Measure-Object -Property Length -Sum
        ).Sum

        [PSCustomObject]@{
            UserName = $Profile.Name
            TempSizeGB = Convert-ToGB $Size
            TempPath = $TempPath
        }
    }
}

$TempResults |
Sort-Object TempSizeGB -Descending |
Format-Table -AutoSize


# ------------------------------------------------------------
# 5. TOTAL USER PROFILE STORAGE
# ------------------------------------------------------------

Write-Host "`n[5] TOTAL USER PROFILE STORAGE" -ForegroundColor Yellow

$TotalGB = ($ProfileResults |
    Measure-Object -Property SizeGB -Sum).Sum

Write-Host "Total C:\Users Usage: $([math]::Round($TotalGB,2)) GB" `
    -ForegroundColor Green

Write-Host "`n========================================" -ForegroundColor Green
Write-Host " ANALYSIS COMPLETE" -ForegroundColor Green
Write-Host "========================================" -ForegroundColor Green
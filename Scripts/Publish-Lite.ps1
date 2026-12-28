param(
    [string]$Configuration = "Release",
    [string]$Version = "2.1.0",
    [string]$RepoOwner = "EnriqueRayo-Dev",
    [string]$RepoName = "HunterPie-Lite",
    [string]$ReleaseNotes = "",
    [switch]$SkipSelfContained,
    [switch]$SkipSlim,
    [switch]$SkipInstaller
)

$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$ProjectPath = Join-Path $RepoRoot "HunterPie.Lite\HunterPie.Lite.csproj"
$DistDir = Join-Path $RepoRoot "dist"

if (Test-Path $DistDir) {
    Remove-Item -Path $DistDir -Recurse -Force
}
New-Item -ItemType Directory -Path $DistDir | Out-Null

function Publish-Variant {
    param(
        [string]$VariantName,
        [bool]$SelfContained
    )

    $outDir = Join-Path $DistDir "HunterPie.Lite-v$Version-win-x64-$VariantName"
    Write-Host "`n=== Publishing $VariantName (SelfContained=$SelfContained) ===" -ForegroundColor Cyan

    $scFlag = if ($SelfContained) { "true" } else { "false" }
    dotnet publish $ProjectPath `
        -c $Configuration `
        -r win-x64 `
        --self-contained $scFlag `
        -p:Version=$Version `
        -p:DebugType=none `
        -p:DebugSymbols=false `
        -o $outDir

    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed for variant $VariantName"
    }

    Copy-Item (Join-Path $RepoRoot "README-LITE.md") (Join-Path $outDir "README.md") -Force
    Copy-Item (Join-Path $RepoRoot "LICENSE") (Join-Path $outDir "LICENSE") -Force

    # Create clean ZIP package ready to share on other Windows 10/11 x64 PCs (with retry for transient AV scan locks)
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zipPath = "$outDir.zip"
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }

    $archived = $false
    for ($attempt = 1; $attempt -le 5; $attempt++) {
        try {
            if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
            [System.IO.Compression.ZipFile]::CreateFromDirectory($outDir, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
            $archived = $true
            break
        }
        catch {
            Write-Host "Waiting for file lock before retry ($attempt/5): $($_.Exception.Message)" -ForegroundColor Yellow
            Start-Sleep -Milliseconds 700
        }
    }
    if (-not $archived) {
        throw "Failed to create archive $zipPath after 5 attempts."
    }

    $zipSizeMb = [Math]::Round((Get-Item $zipPath).Length / 1MB, 2)
    Write-Host "Created: $zipPath ($zipSizeMb MB)" -ForegroundColor Green
}

if (-not $SkipSlim) {
    Publish-Variant -VariantName "slim" -SelfContained $false
}

if (-not $SkipSelfContained) {
    Publish-Variant -VariantName "self-contained" -SelfContained $true
}

if (-not $SkipInstaller -and -not $SkipSelfContained) {
    $isccCandidates = @(
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
        "C:\Program Files\Inno Setup 6\ISCC.exe"
    )
    $iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    $issPath = Join-Path $RepoRoot "Installer\HunterPie.Lite.iss"
    $selfContainedDir = Join-Path $DistDir "HunterPie.Lite-v$Version-win-x64-self-contained"

    if ($iscc -and (Test-Path $issPath) -and (Test-Path $selfContainedDir)) {
        Write-Host "`n=== Building Windows Installer (.exe) via Inno Setup ===" -ForegroundColor Cyan
        & $iscc "/DMyAppVersion=$Version" "/DSourceDir=$selfContainedDir" "/DOutputDir=$DistDir" $issPath
        if ($LASTEXITCODE -ne 0) {
            throw "Inno Setup compiler (ISCC) failed with exit code $LASTEXITCODE"
        }

        $setupExe = Join-Path $DistDir "HunterPie.Lite-Setup-v$Version.exe"
        if (Test-Path $setupExe) {
            $setupMb = [Math]::Round((Get-Item $setupExe).Length / 1MB, 2)
            Write-Host "Created installer: $setupExe ($setupMb MB)" -ForegroundColor Green
        }
    }
    else {
        Write-Host "`n[Skip] Inno Setup 6 not found — skipping Setup .exe (install via: winget install JRSoftware.InnoSetup --scope user)" -ForegroundColor Yellow
    }
}

$tag = "v$Version"
$releaseBaseUrl = "https://github.com/$RepoOwner/$RepoName/releases/download/$tag"
$releasePageUrl = "https://github.com/$RepoOwner/$RepoName/releases/tag/$tag"

function New-PackageEntry {
    param([string]$FileName)
    $fullPath = Join-Path $DistDir $FileName
    if (-not (Test-Path $fullPath)) {
        return $null
    }
    $hash = (Get-FileHash -Path $fullPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $size = (Get-Item $fullPath).Length
    return [ordered]@{
        fileName  = $FileName
        url       = "$releaseBaseUrl/$FileName"
        sha256    = $hash
        sizeBytes = $size
    }
}

$selfContainedFile = "HunterPie.Lite-v$Version-win-x64-self-contained.zip"
$slimFile = "HunterPie.Lite-v$Version-win-x64-slim.zip"
$installerFile = "HunterPie.Lite-Setup-v$Version.exe"

$selfContainedEntry = New-PackageEntry -FileName $selfContainedFile
$slimEntry = New-PackageEntry -FileName $slimFile
$installerEntry = New-PackageEntry -FileName $installerFile

$manifest = [ordered]@{
    schemaVersion  = 1
    version        = $Version
    tag            = $tag
    publishedAtUtc = [DateTime]::UtcNow.ToString("o")
    releaseUrl     = $releasePageUrl
    notes          = $ReleaseNotes
    packages       = [ordered]@{
        selfContained = $selfContainedEntry
        slim          = $slimEntry
        installer     = $installerEntry
    }
}

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$manifestPath = Join-Path $DistDir "manifest.json"
[System.IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 5), $utf8NoBom)
Write-Host "Created: $manifestPath" -ForegroundColor Green

$checksumLines = @()
foreach ($entry in @($selfContainedEntry, $slimEntry, $installerEntry)) {
    if ($null -ne $entry) {
        $checksumLines += "$($entry.sha256)  $($entry.fileName)"
    }
}
$checksumsPath = Join-Path $DistDir "SHA256SUMS.txt"
[System.IO.File]::WriteAllText($checksumsPath, ($checksumLines -join "`n") + "`n", $utf8NoBom)
Write-Host "Created: $checksumsPath" -ForegroundColor Green

Write-Host "`nAll packages generated under $DistDir" -ForegroundColor Green

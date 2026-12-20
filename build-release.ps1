param(
    [string]$Version = "1.0.0",
    [string[]]$Architectures = @("arm64", "x64"),
    [switch]$SkipInstaller
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$DistDir = Join-Path $RepoRoot "dist"
$ProjectPath = Join-Path $RepoRoot "GeminiDesk.csproj"
$IssPath = Join-Path $RepoRoot "installer\GeminiDesk.iss"

function Find-Iscc {
    $cmd = Get-Command iscc -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    $candidates = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    )
    foreach ($path in $candidates) {
        if (Test-Path $path) { return $path }
    }
    return $null
}

New-Item -ItemType Directory -Force -Path $DistDir | Out-Null

$iscc = $null
if (-not $SkipInstaller) {
    $iscc = Find-Iscc
    if (-not $iscc) {
        throw "Inno Setup 6 (ISCC.exe) was not found. Install it or run with -SkipInstaller."
    }
    Write-Host "Using Inno Setup compiler: $iscc" -ForegroundColor Cyan
}

$artifacts = @()

foreach ($arch in $Architectures) {
    $rid = "win-$arch"
    $publishDir = Join-Path $DistDir "publish\$rid"
    if (Test-Path $publishDir) {
        Remove-Item -Recurse -Force $publishDir
    }

    Write-Host "`n==> Publishing GeminiDesk v$Version ($rid, self-contained)..." -ForegroundColor Green
    dotnet publish $ProjectPath `
        -c Release `
        -r $rid `
        --self-contained true `
        -p:Version=$Version `
        -p:AssemblyVersion="$Version.0" `
        -p:FileVersion="$Version.0" `
        -p:DebugType=none `
        -p:DebugSymbols=false `
        -o $publishDir

    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed for $rid."
    }

    # Bundle Extras (computer-use + gemini-in-chrome + portable skills + setup script)
    $extrasSrc = Join-Path $RepoRoot "Extras"
    $extrasDst = Join-Path $publishDir "Extras"
    if (Test-Path $extrasSrc) {
        Write-Host "==> Bundling Extras (computer-use & gemini-in-chrome) into $rid..." -ForegroundColor Cyan
        Copy-Item -Path $extrasSrc -Destination $extrasDst -Recurse -Force
        # Remove any local dev runtime artifacts
        Remove-Item -Path (Join-Path $extrasDst "gemini-in-chrome\mcp-server\.token") -Force -ErrorAction SilentlyContinue
        Get-ChildItem -Path $extrasDst -Directory -Recurse -Filter "__pycache__" -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue

        # Pre-install lightweight MCP node_modules so Gemini-in-Chrome works offline
        $mcpDir = Join-Path $extrasDst "gemini-in-chrome\mcp-server"
        $npm = Get-Command npm.cmd -ErrorAction SilentlyContinue
        if ($npm -and (Test-Path (Join-Path $mcpDir "package.json"))) {
            Write-Host "==> Installing Gemini-in-Chrome MCP production dependencies..." -ForegroundColor Cyan
            Push-Location $mcpDir
            try {
                & $npm.Source ci --omit=dev --no-audit --no-fund
                if ($LASTEXITCODE -ne 0) {
                    throw "npm ci failed for gemini-in-chrome mcp-server."
                }
            } finally {
                Pop-Location
            }
        }
    }

    $zipPath = Join-Path $DistDir "GeminiDesk-$Version-$rid-portable.zip"
    if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
    Write-Host "==> Creating portable archive: $(Split-Path -Leaf $zipPath)" -ForegroundColor Cyan
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zipped = $false
    for ($attempt = 1; $attempt -le 4; $attempt++) {
        try {
            if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
            [System.IO.Compression.ZipFile]::CreateFromDirectory($publishDir, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
            $zipped = $true
            break
        } catch {
            if ($attempt -eq 4) { throw }
            Write-Host "    File briefly locked (attempt $attempt/4), retrying in 2s..." -ForegroundColor Yellow
            Start-Sleep -Seconds 2
        }
    }
    $artifacts += $zipPath

    if (-not $SkipInstaller) {
        Write-Host "==> Building Inno Setup installer for $rid..." -ForegroundColor Cyan
        & $iscc `
            "/DMyAppVersion=$Version" `
            "/DMyAppArch=$arch" `
            "/DMyPublishDir=$publishDir" `
            "/DMyOutputDir=$DistDir" `
            $IssPath

        if ($LASTEXITCODE -ne 0) {
            throw "ISCC failed for $rid."
        }

        $exePath = Join-Path $DistDir "GeminiDesk-Setup-$Version-$rid.exe"
        if (Test-Path $exePath) {
            $artifacts += $exePath
        }
    }
}

$checksumFile = Join-Path $DistDir "SHA256SUMS.txt"
$lines = foreach ($file in $artifacts) {
    $hash = (Get-FileHash -Path $file -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $(Split-Path -Leaf $file)"
}
Set-Content -Path $checksumFile -Value $lines -Encoding ascii

Write-Host "`nBuild complete! Release artifacts in $DistDir`:" -ForegroundColor Green
Get-ChildItem -Path $DistDir -File | Format-Table Name, @{Name="SizeMB";Expression={[math]::Round($_.Length / 1MB, 2)}} -AutoSize

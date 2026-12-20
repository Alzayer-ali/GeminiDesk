param(
    [string]$InstallDir = "",
    [switch]$InstallComputerUse,
    [switch]$InstallGeminiInChrome,
    [string]$LogFile = ""
)

$ErrorActionPreference = "Continue"

if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    $InstallDir = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
}

$ExtrasDir = Join-Path $InstallDir "Extras"
$UserGeminiConfigDir = Join-Path $env:USERPROFILE ".gemini\config"
$UserSkillsDir = Join-Path $UserGeminiConfigDir "skills"
$McpConfigPath = Join-Path $UserGeminiConfigDir "mcp_config.json"

if ([string]::IsNullOrWhiteSpace($LogFile)) {
    $LogDir = Join-Path $env:LOCALAPPDATA "GeminiDesk\logs"
    New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
    $LogFile = Join-Path $LogDir "extras-setup.log"
}

function Write-Log {
    param([string]$Message)
    $line = "[{0}] {1}" -f (Get-Date -Format "yyyy-MM-dd HH:mm:ss"), $Message
    try { Add-Content -Path $LogFile -Value $line -Encoding UTF8 } catch {}
    Write-Host $line
}

function Write-Utf8NoBom {
    param([string]$Path, [string]$Content)
    $dir = Split-Path -Parent $Path
    if (-not [string]::IsNullOrWhiteSpace($dir)) {
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
    }
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($Path, $Content, $utf8NoBom)
}

function Refresh-ProcessPath {
    $machinePath = [Environment]::GetEnvironmentVariable("Path", "Machine")
    $userPath = [Environment]::GetEnvironmentVariable("Path", "User")
    $env:Path = "$machinePath;$userPath"
}

function Merge-McpServer {
    param(
        [string]$ServerName,
        [hashtable]$ServerConfig
    )

    New-Item -ItemType Directory -Force -Path $UserGeminiConfigDir | Out-Null

    $root = $null
    if (Test-Path $McpConfigPath) {
        try {
            $raw = Get-Content -Path $McpConfigPath -Raw -Encoding UTF8
            if (-not [string]::IsNullOrWhiteSpace($raw)) {
                $root = $raw | ConvertFrom-Json
            }
        } catch {
            Write-Log "Warning: Existing mcp_config.json could not be parsed; backing up before recreating."
            Copy-Item -Path $McpConfigPath -Destination "$McpConfigPath.bak" -Force -ErrorAction SilentlyContinue
            $root = $null
        }
    }

    if ($null -eq $root) {
        $root = [PSCustomObject]@{ mcpServers = [PSCustomObject]@{} }
    }
    if ($null -eq $root.mcpServers) {
        $root | Add-Member -MemberType NoteProperty -Name "mcpServers" -Value ([PSCustomObject]@{}) -Force
    }

    $entryObj = [PSCustomObject]$ServerConfig
    $root.mcpServers | Add-Member -MemberType NoteProperty -Name $ServerName -Value $entryObj -Force

    $json = $root | ConvertTo-Json -Depth 12
    Write-Utf8NoBom -Path $McpConfigPath -Content $json
    Write-Log "Registered MCP server '$ServerName' in $McpConfigPath"
}

function Find-NodeExe {
    Refresh-ProcessPath
    $cmd = Get-Command node.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    $candidates = @(
        "$env:ProgramFiles\nodejs\node.exe",
        "${env:ProgramFiles(x86)}\nodejs\node.exe",
        "$env:LOCALAPPDATA\Programs\nodejs\node.exe"
    )
    foreach ($c in $candidates) {
        if (Test-Path $c) { return $c }
    }
    return $null
}

function Ensure-NodeInstalled {
    $node = Find-NodeExe
    if ($node) {
        Write-Log "Found Node.js: $node"
        return $node
    }

    Write-Log "Node.js not found. Attempting automatic installation via winget..."
    $winget = Get-Command winget.exe -ErrorAction SilentlyContinue
    if ($winget) {
        & $winget.Source install -e --id OpenJS.NodeJS.LTS --accept-source-agreements --accept-package-agreements --silent | Out-Null
        $node = Find-NodeExe
        if ($node) {
            Write-Log "Installed Node.js successfully: $node"
            return $node
        }
    }

    Write-Log "Warning: Node.js could not be installed automatically."
    return $null
}

function Find-PythonExe {
    Refresh-ProcessPath
    $candidates = @()

    $pyRoot = Join-Path $env:LOCALAPPDATA "Programs\Python"
    if (Test-Path $pyRoot) {
        $dirs = Get-ChildItem -Path $pyRoot -Directory -ErrorAction SilentlyContinue | Sort-Object Name -Descending
        foreach ($d in $dirs) {
            $exe = Join-Path $d.FullName "python.exe"
            if (Test-Path $exe) { $candidates += $exe }
        }
    }

    $cmd = Get-Command python.exe -ErrorAction SilentlyContinue
    if ($cmd -and ($cmd.Source -notlike "*WindowsApps*")) {
        $candidates += $cmd.Source
    }

    foreach ($c in ($candidates | Select-Object -Unique)) {
        try {
            $verOut = & $c -c "import sys; print(f'{sys.version_info.major}.{sys.version_info.minor}')" 2>$null
            if ($verOut -match '^3\.(\d+)$' -and [int]$Matches[1] -ge 10) {
                return $c
            }
        } catch {}
    }

    return $null
}

function Ensure-PythonInstalled {
    $py = Find-PythonExe
    if ($py) {
        Write-Log "Found Python 3.10+: $py"
        return $py
    }

    Write-Log "Python 3.10+ not found. Attempting automatic installation via winget..."
    $winget = Get-Command winget.exe -ErrorAction SilentlyContinue
    if ($winget) {
        & $winget.Source install -e --id Python.Python.3.13 --accept-source-agreements --accept-package-agreements --silent | Out-Null
        $py = Find-PythonExe
        if ($py) {
            Write-Log "Installed Python successfully: $py"
            return $py
        }
    }

    Write-Log "Warning: Python could not be installed automatically."
    return $null
}

function Setup-GeminiInChrome {
    Write-Log "=== Setting up /Gemini-in-chrome ==="
    $gcDir = Join-Path $ExtrasDir "gemini-in-chrome"
    $mcpDir = Join-Path $gcDir "mcp-server"
    $extDir = Join-Path $gcDir "extension"
    $indexJs = Join-Path $mcpDir "index.js"

    if (-not (Test-Path $indexJs)) {
        Write-Log "Error: $indexJs not found."
        return
    }

    # 1. Generate or preserve per-machine pairing token
    $tokenPath = Join-Path $mcpDir ".token"
    $token = ""
    if (Test-Path $tokenPath) {
        $token = (Get-Content -Path $tokenPath -Raw -Encoding UTF8).Trim()
    }
    if ([string]::IsNullOrWhiteSpace($token) -or $token -eq "REPLACE_ON_SETUP") {
        $bytes = New-Object byte[] 32
        [System.Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
        $token = ($bytes | ForEach-Object { $_.ToString("x2") }) -join ""
        Write-Utf8NoBom -Path $tokenPath -Content $token
        Write-Log "Generated fresh local pairing token."
    }

    $configJsPath = Join-Path $extDir "config.js"
    $configJs = @"
// Auto-generated local pairing config (unique to this machine)
export const AG_CONFIG = {
  WS_URL: 'ws://127.0.0.1:18792',
  TOKEN: '$token',
  VERSION: '1.0.0'
};
"@
    Write-Utf8NoBom -Path $configJsPath -Content $configJs

    # 2. Ensure Node.js and node_modules
    $nodeExe = Ensure-NodeInstalled
    $nodeModulesDir = Join-Path $mcpDir "node_modules"
    if (-not (Test-Path $nodeModulesDir) -and $nodeExe) {
        $npmCmd = Join-Path (Split-Path -Parent $nodeExe) "npm.cmd"
        if (Test-Path $npmCmd) {
            Write-Log "Installing MCP server npm dependencies..."
            Push-Location $mcpDir
            try {
                & $npmCmd ci --omit=dev --no-audit --no-fund 2>&1 | Out-Null
            } finally {
                Pop-Location
            }
        }
    }

    # 3. Install SKILL.md
    $skillSrc = Join-Path $ExtrasDir "skills\Gemini-in-chrome\SKILL.md"
    $skillDstDir = Join-Path $UserSkillsDir "Gemini-in-chrome"
    if (Test-Path $skillSrc) {
        New-Item -ItemType Directory -Force -Path $skillDstDir | Out-Null
        Copy-Item -Path $skillSrc -Destination (Join-Path $skillDstDir "SKILL.md") -Force
        Write-Log "Installed Gemini-in-chrome skill to $skillDstDir"
    }

    # 4. Register antigravity-browser MCP server
    $nodeCommand = if ($nodeExe) { $nodeExe.Replace("\", "/") } else { "node" }
    Merge-McpServer -ServerName "antigravity-browser" -ServerConfig @{
        command = $nodeCommand
        args    = @($indexJs.Replace("\", "/"))
    }
}

function Setup-ComputerUse {
    Write-Log "=== Setting up /computer-use ==="
    $cuDir = Join-Path $ExtrasDir "computer-use"
    $reqPath = Join-Path $cuDir "requirements.txt"

    if (-not (Test-Path (Join-Path $cuDir "engine\__main__.py"))) {
        Write-Log "Error: computer-use engine not found at $cuDir."
        return
    }

    $pythonExe = Ensure-PythonInstalled
    $venvDir = Join-Path $env:LOCALAPPDATA "GeminiDesk\computer-use-venv"
    $venvPython = Join-Path $venvDir "Scripts\python.exe"

    if ($pythonExe) {
        if (-not (Test-Path $venvPython)) {
            Write-Log "Creating isolated Python venv at $venvDir..."
            & $pythonExe -m venv $venvDir 2>&1 | Out-Null
        }

        if (Test-Path $venvPython) {
            Write-Log "Checking PyQt6, Pillow, and pywin32 in $venvDir..."
            & $venvPython -c "import PyQt6, PIL, win32gui, win32ui, win32clipboard" 2>$null
            if ($LASTEXITCODE -ne 0) {
                Write-Log "Installing PyQt6, Pillow, and pywin32..."
                & $venvPython -m pip install --upgrade --quiet -r $reqPath 2>&1 | Out-Null
            } else {
                Write-Log "PyQt6, Pillow, and pywin32 are already installed."
            }
        }
    }

    $targetPython = if (Test-Path $venvPython) { $venvPython } elseif ($pythonExe) { $pythonExe } else { "python.exe" }

    # Install portable SKILL.md with exact resolved paths
    $skillSrc = Join-Path $ExtrasDir "skills\computer-use\SKILL.md"
    $skillDstDir = Join-Path $UserSkillsDir "computer-use"
    if (Test-Path $skillSrc) {
        $content = Get-Content -Path $skillSrc -Raw -Encoding UTF8
        $content = $content.Replace("{{COMPUTER_USE_DIR}}", $cuDir)
        $content = $content.Replace("{{COMPUTER_USE_PYTHON}}", $targetPython)
        Write-Utf8NoBom -Path (Join-Path $skillDstDir "SKILL.md") -Content $content
        Write-Log "Installed computer-use skill to $skillDstDir (Python=$targetPython)"
    }

    # If cua-driver is installed on this machine, register it cleanly too
    $cuaDriverExe = Join-Path $env:LOCALAPPDATA "Programs\Cua\cua-driver\bin\cua-driver.exe"
    if (Test-Path $cuaDriverExe) {
        Merge-McpServer -ServerName "cua-driver" -ServerConfig @{
            command = $cuaDriverExe.Replace("\", "/")
            args    = @("mcp")
        }
    }
}

Write-Log "GeminiDesk Extras Setup started (InstallDir=$InstallDir, ComputerUse=$InstallComputerUse, GeminiInChrome=$InstallGeminiInChrome)"

if ($InstallGeminiInChrome) {
    try { Setup-GeminiInChrome } catch { Write-Log "Gemini-in-chrome setup error: $($_.Exception.Message)" }
}

if ($InstallComputerUse) {
    try { Setup-ComputerUse } catch { Write-Log "Computer-use setup error: $($_.Exception.Message)" }
}

Write-Log "GeminiDesk Extras Setup finished."
exit 0

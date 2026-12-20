param(
    [string]$BaseDir = ""
)

$ErrorActionPreference = "SilentlyContinue"

if ([string]::IsNullOrWhiteSpace($BaseDir)) {
    $BaseDir = Split-Path -Parent $MyInvocation.MyCommand.Path
}

$ExtDir = Join-Path $BaseDir "extension"
$GuideHtml = Join-Path $BaseDir "setup-guide.html"

$encodedPath = [System.Uri]::EscapeDataString($ExtDir)
$guideUri = "file:///" + ($GuideHtml.Replace("\", "/")) + "?path=$encodedPath"

# Find Google Chrome if installed
$chromeCandidates = @(
    "$env:ProgramFiles\Google\Chrome\Application\chrome.exe",
    "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe",
    "$env:LOCALAPPDATA\Google\Chrome\Application\chrome.exe"
)
$chromeExe = $chromeCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1

if ($chromeExe) {
    Start-Process -FilePath $chromeExe -ArgumentList @("chrome://extensions", $guideUri)
} elseif (Test-Path $GuideHtml) {
    Start-Process -FilePath $guideUri
}

if (Test-Path $ExtDir) {
    Start-Sleep -Milliseconds 400
    Start-Process -FilePath "explorer.exe" -ArgumentList @("/select,`"$ExtDir`"")
}

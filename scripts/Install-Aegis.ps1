[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Container })]
    [string]$PublishRoot
)

$ErrorActionPreference = "Stop"
$sourceRoot = (Resolve-Path -LiteralPath $PublishRoot).Path
$uiSource = Join-Path $sourceRoot "Aegis.UI"
$agentSource = Join-Path $sourceRoot "Aegis.ActivityAgent"

$requiredFiles = @(
    (Join-Path $uiSource "Aegis.UI.exe"),
    (Join-Path $agentSource "Aegis.ActivityAgent.exe")
)
foreach ($file in $requiredFiles) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
        throw "Publish output is incomplete. Missing: $file"
    }
}

$installRoot = Join-Path $env:LOCALAPPDATA "Programs\Aegis"
$uiDirectory = Join-Path $installRoot "UI"
$agentDirectory = Join-Path $installRoot "ActivityAgent"
$uiExecutable = Join-Path $uiDirectory "Aegis.UI.exe"
$agentExecutable = Join-Path $agentDirectory "Aegis.ActivityAgent.exe"

Get-Process -Name "Aegis.ActivityAgent" -ErrorAction SilentlyContinue |
    Stop-Process -Force -ErrorAction SilentlyContinue

New-Item -ItemType Directory -Path $uiDirectory -Force | Out-Null
New-Item -ItemType Directory -Path $agentDirectory -Force | Out-Null

Copy-Item -Path (Join-Path $uiSource "*") -Destination $uiDirectory -Recurse -Force
Copy-Item -Path (Join-Path $agentSource "*") -Destination $agentDirectory -Recurse -Force

# The Activity Agent runs unelevated in this user's interactive session.
$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
New-Item -Path $runKey -Force | Out-Null
New-ItemProperty -Path $runKey -Name "AegisActivityAgent" -PropertyType String -Value ('"' + $agentExecutable + '"') -Force | Out-Null

$startMenuFolder = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\Aegis"
New-Item -ItemType Directory -Path $startMenuFolder -Force | Out-Null
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut((Join-Path $startMenuFolder "Aegis.lnk"))
$shortcut.TargetPath = $uiExecutable
$shortcut.WorkingDirectory = $uiDirectory
$shortcut.Description = "Aegis selected-application content protection"
$shortcut.Save()

Start-Process -FilePath $agentExecutable

Write-Host "Aegis installed for the current Windows user." -ForegroundColor Green
Write-Host "Application: $uiExecutable"
Write-Host "Background monitor: $agentExecutable"
Write-Host "Settings: $(Join-Path $env:LOCALAPPDATA 'Aegis\settings.json')"
Write-Host "The Activity Agent runs at this user's next sign-in."

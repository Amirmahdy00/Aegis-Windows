[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet("Status", "Start", "Stop", "Restart")]
    [string]$Action
)

$ErrorActionPreference = "Stop"
$serviceName = "AegisProtection"

$service = Get-Service -Name $serviceName -ErrorAction Stop

switch ($Action) {
    "Status" {
        $service | Select-Object Name, DisplayName, Status, StartType
    }
    "Start" {
        if ($service.Status -ne "Running") {
            Start-Service -Name $serviceName
            (Get-Service -Name $serviceName).WaitForStatus("Running", [TimeSpan]::FromSeconds(30))
        }
        Get-Service -Name $serviceName
    }
    "Stop" {
        if ($service.Status -ne "Stopped") {
            Stop-Service -Name $serviceName
            (Get-Service -Name $serviceName).WaitForStatus("Stopped", [TimeSpan]::FromSeconds(30))
        }
        Get-Service -Name $serviceName
    }
    "Restart" {
        Restart-Service -Name $serviceName -Force
        (Get-Service -Name $serviceName).WaitForStatus("Running", [TimeSpan]::FromSeconds(30))
        Get-Service -Name $serviceName
    }
}

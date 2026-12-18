[CmdletBinding()]
param(
    [ValidateRange(1, 30)]
    [int]$ConnectTimeoutSeconds = 5
)

$ErrorActionPreference = "Stop"
$serviceName = "AegisProtection"
$pipeName = "Aegis.Control"

function Invoke-AegisPipeCommand {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Command
    )

    $pipe = [System.IO.Pipes.NamedPipeClientStream]::new(
        ".",
        $pipeName,
        [System.IO.Pipes.PipeDirection]::InOut,
        [System.IO.Pipes.PipeOptions]::Asynchronous
    )

    try {
        $pipe.Connect($ConnectTimeoutSeconds * 1000)
        $encoding = [System.Text.UTF8Encoding]::new($false)
        $writer = [System.IO.StreamWriter]::new($pipe, $encoding, 1024, $true)
        $writer.AutoFlush = $true
        $reader = [System.IO.StreamReader]::new($pipe, $encoding, $true, 1024, $true)

        try {
            $writer.WriteLine($Command)
            $line = $reader.ReadLine()
            if ([string]::IsNullOrWhiteSpace($line)) {
                throw "Aegis returned an empty IPC response."
            }

            return ($line | ConvertFrom-Json)
        }
        finally {
            $reader.Dispose()
            $writer.Dispose()
        }
    }
    finally {
        $pipe.Dispose()
    }
}

$service = Get-Service -Name $serviceName -ErrorAction Stop
if ($service.Status -ne [System.ServiceProcess.ServiceControllerStatus]::Running) {
    throw "Aegis service is not running. Current status: $($service.Status)"
}
Write-Host "PASS: Windows service is running."

$status = Invoke-AegisPipeCommand -Command "STATUS"
if (-not $status.ok -or $status.state -ne "Running") {
    throw "Aegis STATUS request failed or returned an unexpected state."
}
Write-Host "PASS: read-only STATUS IPC request succeeded."

if ($status.domainPolicyState -ne "EvaluationOnly" -or $status.domainEnforcementEnabled -ne $false) {
    throw "Aegis did not report the expected evaluation-only domain policy state."
}
Write-Host "PASS: domain policy is loaded in evaluation-only mode; network enforcement is explicitly disabled."

$unauthorized = Invoke-AegisPipeCommand -Command "SET_APPS []"
if ($unauthorized.ok -or
    $unauthorized.error -ne "Application selection can only be changed by the installed Aegis UI") {
    throw "Aegis did not reject SET_APPS from this non-UI PowerShell process."
}
Write-Host "PASS: untrusted SET_APPS request was rejected."

# Exercise the same authenticated named-pipe client used by the desktop UI.
$uiExecutable = Join-Path $env:ProgramFiles 'Aegis\UI\Aegis.UI.exe'
if (-not (Test-Path -LiteralPath $uiExecutable -PathType Leaf)) {
    throw "Installed Aegis UI executable was not found: $uiExecutable"
}
$uiTestProcess = Start-Process -FilePath $uiExecutable -ArgumentList '--ipc-self-test' -Wait -PassThru
if ($uiTestProcess.ExitCode -ne 0) {
    throw "The installed Aegis UI failed its authenticated SET_APPS IPC self-test (exit code $($uiTestProcess.ExitCode))."
}
Write-Host "PASS: installed Aegis UI delivered SET_APPS successfully and exited cleanly."

# The installed UI writes a temporary domain policy and asks the service to evaluate
# block and allow cases. This validates policy IPC without enforcing network traffic.
$domainPolicyTestProcess = Start-Process -FilePath $uiExecutable -ArgumentList '--domain-policy-self-test' -Wait -PassThru
if ($domainPolicyTestProcess.ExitCode -ne 0) {
    $diagnosticPath = Join-Path $env:TEMP "Aegis.DomainPolicySelfTest.log"
    if (Test-Path -LiteralPath $diagnosticPath) {
        Write-Host "Domain policy self-test diagnostic:"
        Get-Content -LiteralPath $diagnosticPath | ForEach-Object { Write-Host $_ }
    }
    throw "The installed Aegis UI failed its domain policy IPC self-test (exit code $($domainPolicyTestProcess.ExitCode))."
}
Write-Host "PASS: installed Aegis UI saved and evaluated domain policy rules through the service."

# Hold one connection without sending a request. The service should abandon it
# after the configured five-second request timeout and accept a new connection.
$idlePipe = [System.IO.Pipes.NamedPipeClientStream]::new(
    ".",
    $pipeName,
    [System.IO.Pipes.PipeDirection]::InOut,
    [System.IO.Pipes.PipeOptions]::Asynchronous
)
try {
    $idlePipe.Connect($ConnectTimeoutSeconds * 1000)
    Start-Sleep -Seconds 7
}
finally {
    $idlePipe.Dispose()
}

$statusAfterIdle = Invoke-AegisPipeCommand -Command "STATUS"
if (-not $statusAfterIdle.ok -or $statusAfterIdle.state -ne "Running") {
    throw "Aegis did not recover after an idle IPC client."
}
Write-Host "PASS: service recovered after an idle IPC client."
Write-Host "All Aegis runtime IPC checks passed."

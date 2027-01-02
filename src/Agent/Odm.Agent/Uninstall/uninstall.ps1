<#
Open Device Manager - removes the agent from this computer.

Written by the agent at service start; also called by "Apps & features" / "Programs and Features" (appwiz.cpl).
  -Quiet      no questions or message boxes (requires administrator rights); exit code 0 = removed
  -KeepData   keep the registration, settings and logs in C:\ProgramData\OpenDeviceManager
  -NoPrompt   skip the question (used internally after the elevation)
#>
param([switch]$Quiet, [switch]$KeepData, [switch]$NoPrompt)

$ErrorActionPreference = 'Stop'
$title = 'Open Device Manager Agent'
$serviceName = 'OpenDeviceManagerAgent'
$installDir = $PSScriptRoot
$defaultInstallDir = Join-Path $env:ProgramFiles 'OpenDeviceManager'
$stateDir = Join-Path $env:ProgramData 'OpenDeviceManager'
$uninstallKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\OpenDeviceManagerAgent'

function Show-Box([string]$text, [string]$buttons, [string]$icon) {
    Add-Type -AssemblyName System.Windows.Forms
    return [System.Windows.Forms.MessageBox]::Show($text, $title, $buttons, $icon)
}

# A file can stay locked for a moment after the service has stopped (virus scanner, process shutting down).
function Remove-WithRetry([string]$path) {
    for ($i = 1; Test-Path -LiteralPath $path; $i++) {
        try { Remove-Item -LiteralPath $path -Recurse -Force; return }
        catch { if ($i -ge 15) { throw }; Start-Sleep -Seconds 1 }
    }
}

try {
    if (-not $Quiet -and -not $NoPrompt) {
        $question = "Remove the Open Device Manager agent from this computer?`n`nThe computer is then no longer managed. Installed software stays."
        if ((Show-Box $question 'YesNo' 'Question') -ne 'Yes') { exit 1602 }
    }

    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        if ($Quiet) { Write-Error 'Administrator rights are required.' -ErrorAction Continue; exit 5 }
        $arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$PSCommandPath`" -NoPrompt"
        if ($KeepData) { $arguments += ' -KeepData' }
        try { $elevated = Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -ArgumentList $arguments -Verb RunAs -Wait -PassThru }
        catch { exit 1602 } # the user declined the elevation
        exit $elevated.ExitCode
    }

    # Not inside the directory that is about to be removed
    Set-Location -LiteralPath $env:SystemRoot

    # A running self-update would start the service again and put the program back.
    Get-CimInstance -ClassName Win32_Process -Filter "Name = 'powershell.exe'" |
        Where-Object { $_.CommandLine -and $_.CommandLine.Contains((Join-Path $stateDir 'updates\update.ps1')) } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }

    if (Get-Service -Name $serviceName -ErrorAction SilentlyContinue) {
        $processId = (Get-CimInstance -ClassName Win32_Service -Filter "Name = '$serviceName'").ProcessId
        # Otherwise the service manager restarts the agent if it has to be ended below.
        & sc.exe failure $serviceName reset= 0 actions= '""' | Out-Null
        & sc.exe config $serviceName start= disabled | Out-Null
        try {
            Stop-Service -Name $serviceName -Force
            (Get-Service -Name $serviceName).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
        }
        catch {
            if ($processId) { Stop-Process -Id $processId -Force -ErrorAction SilentlyContinue }
        }
        & sc.exe delete $serviceName | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "The service $serviceName could not be removed (sc.exe exit code $LASTEXITCODE)." }
    }

    foreach ($source in @($serviceName, 'odm-agent')) {
        $key = "HKLM:\SYSTEM\CurrentControlSet\Services\EventLog\Application\$source"
        if (Test-Path -LiteralPath $key) { Remove-Item -LiteralPath $key -Recurse -Force }
    }

    if (-not $KeepData) { Remove-WithRetry $stateDir }

    # Everything except this script first, so that a failure leaves an entry that can be run again.
    $names = @('odm-agent.exe', 'odm-agent.exe.bak', 'appsettings.json', 'LICENSE', 'NOTICE', 'dotnet-LICENSE.txt', 'dotnet-THIRD-PARTY-NOTICES.txt')
    foreach ($name in $names) { Remove-WithRetry (Join-Path $installDir $name) }

    $root = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry64')
    $root.DeleteSubKeyTree($uninstallKey, $false)
    $root.Close()

    # Only the agent's own directory is removed with everything in it; any other one only if nothing else is in there.
    Remove-WithRetry $PSCommandPath
    if ($installDir -eq $defaultInstallDir -or -not (Get-ChildItem -LiteralPath $installDir -Force)) { Remove-WithRetry $installDir }

    Write-Output 'The agent has been removed.'
    exit 0
}
catch {
    if ($Quiet) { Write-Error "The agent could not be removed completely: $_" -ErrorAction Continue }
    else { Show-Box "The agent could not be removed completely:`n`n$_" 'OK' 'Error' | Out-Null }
    exit 1
}

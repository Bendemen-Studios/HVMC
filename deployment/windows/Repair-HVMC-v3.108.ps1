# Deploy once as a USER logon policy (AD/Intune/RMM). No elevation or setup.
# Repairs the standard existing per-user install; never creates a new PC registration.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:LOCALAPPDATA 'Bendemen\HVMC'
$app = Join-Path $root 'App'
$launcher = Join-Path $app 'HVMC.exe'
$agent = Join-Path $app 'HVMC.UpdateAgent.exe'
$expected = [version]'3.108'
$agentHash = '959e4931d494a910ef83bbf608742826d67301043089aa23427ce208e34ef181'
$releaseApi = 'https://accounts.hvmc.nl/v1/launcher/releases/launcher/current'
$download = 'https://github.com/Bendemen-Studios/HVMC/releases/download/v3.108/HVMC.UpdateAgent.exe'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

function Get-ReleaseVersion([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $null }
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($Path)
    if ($info.FileMajorPart -le 0) { return $null }
    return [version]::new($info.FileMajorPart, $info.FileMinorPart)
}

function Test-AgentRunning {
    foreach ($process in @(Get-Process -Name 'HVMC.UpdateAgent' -ErrorAction SilentlyContinue)) {
        try {
            if ($process.Path -ieq $agent) { return $true }
        } catch { }
    }
    return $false
}

function Register-Agent {
    if (-not (Test-Path -LiteralPath $runKey)) { New-Item -Path $runKey -Force | Out-Null }
    $command = '"' + $agent + '" --target "' + $launcher + '"'
    New-ItemProperty -LiteralPath $runKey -Name 'HVMC Update Agent' -PropertyType String -Value $command -Force | Out-Null
    if (-not (Test-AgentRunning)) {
        Start-Process -FilePath $agent -WorkingDirectory $app -ArgumentList ('--target "' + $launcher + '"')
    }
}

# Do not operate in SYSTEM context, on unregistered/new installs, or on arbitrary paths.
if ([Security.Principal.WindowsIdentity]::GetCurrent().IsSystem) {
    throw 'Run this policy in the existing HVMC user context, not as SYSTEM.'
}
if (-not (Test-Path -LiteralPath $launcher -PathType Leaf)) {
    Write-Output 'HVMC standard installation not present; no changes made.'
    return
}

try {
    $local = Get-ReleaseVersion $launcher
    if ($null -eq $local) { throw 'Existing launcher has no readable version.' }
    $installedAgent = Get-ReleaseVersion $agent
    if ($local -gt $expected -or ($null -ne $installedAgent -and $installedAgent -gt $expected)) {
        Write-Output 'Newer launcher or agent detected; v3.108 repair skipped.'
        return
    }

    # Never override a later approval or an administrator-selected rollback.
    $selected = Invoke-RestMethod -Uri $releaseApi -TimeoutSec 30
    if ($selected.version -ne '3.108' -or $selected.sourceRef -ne 'v3.108' -or $selected.allowDowngrade -eq $true) {
        Write-Output 'v3.108 is not the approved upgrade; no changes made.'
        return
    }

    if (Test-AgentRunning) {
        # Do not stop a live update, launcher or Minecraft session.
        if ($null -eq $installedAgent) { throw 'Running agent version could not be verified.' }
        Register-Agent
        Write-Output 'Existing agent running; logon startup registered. Normal central update continues.'
        return
    }

    $valid = (Test-Path -LiteralPath $agent -PathType Leaf) -and
             ((Get-FileHash -LiteralPath $agent -Algorithm SHA256).Hash -ieq $agentHash)
    if (-not $valid) {
        $temp = Join-Path $app ('HVMC-repair-' + [guid]::NewGuid().ToString('N') + '.exe')
        try {
            Invoke-WebRequest -UseBasicParsing -Uri $download -OutFile $temp -TimeoutSec 600
            if ((Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash -ine $agentHash) {
                throw 'Update agent SHA-256 verification failed.'
            }
            if ((Get-ReleaseVersion $temp) -ne $expected) { throw 'Unexpected update agent version.' }
            # If the existing startup entry started the agent during download, defer repair.
            if (Test-AgentRunning) { Write-Output 'Agent started during download; retry at next logon.'; return }
            if (Test-Path -LiteralPath $agent) {
                [IO.File]::Replace($temp, $agent, $null)
            } else {
                [IO.File]::Move($temp, $agent)
            }
        } finally {
            if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force }
        }
    }

    Register-Agent
    Write-Output 'Verified v3.108 agent registered and started. Launcher updates through the account pool.'
} catch {
    Write-Error ('HVMC repair failed: ' + $_.Exception.Message)
    exit 1
}

# Bannerlord Co-op (in-game host): raise priority of the headless server Bannerlord.exe
#
# Dedicated server used to show up as a separate process (often remembered as "dotnet.exe").
# In-game Host Co-op Sandbox starts a SECOND Bannerlord.exe (headless / managed server).
# That second process does the campaign map math. If it starves for CPU, the map freezes for everyone.
#
# Run this ON THE HOST PC while both Bannerlord windows/processes are running.
# Right-click PowerShell -> Run as administrator (needed for High priority).
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File tools\boost_coop_host_priority.ps1
#   powershell -ExecutionPolicy Bypass -File tools\boost_coop_host_priority.ps1 -Watch

param(
    [ValidateSet('AboveNormal','High')]
    [string]$Priority = 'High',
    [switch]$Watch,
    [int]$WatchSeconds = 2
)

$ErrorActionPreference = 'Stop'
$prio = [System.Diagnostics.ProcessPriorityClass]::$Priority

function Get-BannerlordCandidates {
    Get-CimInstance Win32_Process -Filter "Name = 'Bannerlord.exe'" | ForEach-Object {
        $proc = $null
        try { $proc = Get-Process -Id $_.ProcessId -ErrorAction Stop } catch { return }
        $hasMainWindow = $false
        try { $hasMainWindow = ($proc.MainWindowHandle -ne [IntPtr]::Zero) -and (-not [string]::IsNullOrWhiteSpace($proc.MainWindowTitle)) } catch {}
        [pscustomobject]@{
            Pid            = $_.ProcessId
            Mb             = [int]($proc.WorkingSet64 / 1MB)
            CpuSec         = [math]::Round($proc.CPU, 1)
            HasWindow      = $hasMainWindow
            Title          = $proc.MainWindowTitle
            Cmd            = $_.CommandLine
            PriorityClass  = $proc.PriorityClass
            Process        = $proc
        }
    }
}

function Show-Candidates($list) {
    Write-Host ''
    Write-Host 'Bannerlord.exe processes:'
    $list | Format-Table Pid, Mb, CpuSec, HasWindow, PriorityClass, @{n='Title';e={ if ($_.Title) { $_.Title.Substring(0,[Math]::Min(40,$_.Title.Length)) } else { '(no window)' } }} -AutoSize | Out-String | Write-Host
}

function Pick-HostProcess($list) {
    if (-not $list -or $list.Count -eq 0) { return $null }
    if ($list.Count -eq 1) { return $list[0] }
    # Prefer the process with no main window (headless managed server).
    $headless = @($list | Where-Object { -not $_.HasWindow })
    if ($headless.Count -eq 1) { return $headless[0] }
    if ($headless.Count -gt 1) {
        # Among headless, pick the one using more CPU (campaign ticker).
        return ($headless | Sort-Object CpuSec -Descending | Select-Object -First 1)
    }
    # Fallback: newer / heavier process without a clear window title.
    return ($list | Sort-Object HasWindow, CpuSec -Descending | Select-Object -First 1)
}

function Boost-Once {
    $list = @(Get-BannerlordCandidates)
    if ($list.Count -eq 0) {
        Write-Host 'No Bannerlord.exe found. Host Co-op first, wait until the second process starts, then run again.'
        return $false
    }
    Show-Candidates $list
    $hostProc = Pick-HostProcess $list
    if (-not $hostProc) { return $false }

    Write-Host ("Selected host/server process: PID {0}  window={1}  current={2}" -f $hostProc.Pid, $hostProc.HasWindow, $hostProc.PriorityClass)
    try {
        $hostProc.Process.PriorityClass = $prio
        Write-Host ("OK: PID {0} -> {1}" -f $hostProc.Pid, $prio) -ForegroundColor Green
        # Optional: also bump the visible client a bit so the host PC stays smooth.
        foreach ($c in $list) {
            if ($c.Pid -eq $hostProc.Pid) { continue }
            try {
                if ($c.Process.PriorityClass -lt [System.Diagnostics.ProcessPriorityClass]::AboveNormal) {
                    $c.Process.PriorityClass = [System.Diagnostics.ProcessPriorityClass]::AboveNormal
                    Write-Host ("Also raised visible client PID {0} -> AboveNormal" -f $c.Pid)
                }
            } catch {}
        }
        return $true
    } catch {
        Write-Host ("FAILED: {0}" -f $_.Exception.Message) -ForegroundColor Red
        Write-Host 'Run PowerShell as Administrator and try again.'
        return $false
    }
}

Write-Host "Co-op in-game host priority booster ($Priority)"
if ($Watch) {
    Write-Host "Watch mode: every $WatchSeconds s. Ctrl+C to stop."
    while ($true) {
        [void](Boost-Once)
        Start-Sleep -Seconds $WatchSeconds
    }
} else {
    [void](Boost-Once)
}

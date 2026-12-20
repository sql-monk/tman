# Installs TMan to Program Files and makes Ctrl+Shift+Esc (and every other way of opening taskmgr.exe) open it.
#
#   pwsh tools\install.ps1                  build, install, hook Ctrl+Shift+Esc (asks for UAC once)
#   pwsh tools\install.ps1 -NoElevatedTask  same, but TMan opens without admin rights
#   pwsh tools\install.ps1 -Uninstall       restore the stock Task Manager and remove TMan completely
#
# How the hook works: HKLM\...\Image File Execution Options\taskmgr.exe, value "Debugger".
# Windows then starts  "<TMan.exe>" "C:\Windows\system32\taskmgr.exe" /2  instead of Task Manager.
# A Debugger value that was already there (e.g. Process Explorer's) is saved and put back on uninstall.
#
# Admin rights without a UAC prompt: the scheduler task "\TMan elevated" runs the installed TMan.exe with the
# user's highest privileges. A non-elevated TMan.exe that finds this task pointing at itself runs it and exits.
param(
    [switch]$Uninstall,
    [switch]$NoElevatedTask,
    [string]$Dest = (Join-Path $env:ProgramFiles 'TMan'),
    # internal: the elevated half
    [string]$Stage,
    [string]$UserSid,
    [switch]$Elevated
)
$ErrorActionPreference = 'Stop'

$ifeo = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\taskmgr.exe'
$backupName = 'TMan.PreviousDebugger'
$shortcut = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\TMan.lnk'
$exe = Join-Path $Dest 'TMan.exe'
$taskName = 'TMan elevated'   # must match ElevatedLauncher.TaskName

function Register-ElevatedTask {
    $esc = [Security.SecurityElement]
    $xml = @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Author>TMan</Author>
    <Description>Opens TMan with administrator rights without a UAC prompt (Ctrl+Shift+Esc). Remove: tools\install.ps1 -Uninstall</Description>
  </RegistrationInfo>
  <Principals>
    <Principal id="Author">
      <UserId>$($esc::Escape($UserSid))</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>false</AllowHardTerminate>
    <StartWhenAvailable>false</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>4</Priority>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>"$($esc::Escape($exe))"</Command>
      <Arguments>`$(Arg0)</Arguments>
      <WorkingDirectory>$($esc::Escape($Dest))</WorkingDirectory>
    </Exec>
  </Actions>
</Task>
"@
    Register-ScheduledTask -TaskName $taskName -TaskPath '\' -Xml $xml -Force | Out-Null
    Write-Host "Завдання планувальника «$taskName»: TMan відкривається з правами адміністратора без запиту UAC"
}

function Unregister-ElevatedTask {
    if (Get-ScheduledTask -TaskName $taskName -TaskPath '\' -ErrorAction SilentlyContinue) {
        Unregister-ScheduledTask -TaskName $taskName -TaskPath '\' -Confirm:$false
        Write-Host "Видалено завдання «$taskName»"
    }
}

function Stop-InstalledTMan {
    Get-Process TMan -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith($Dest, [StringComparison]::OrdinalIgnoreCase) } |
        ForEach-Object { Write-Host "Закриваю встановлений TMan (PID $($_.Id))"; $_.Kill(); $_.WaitForExit(5000) | Out-Null }
}

if ($Elevated) {
    try {
        if ($Uninstall) {
            if (Test-Path $ifeo) {
                $prev = (Get-ItemProperty $ifeo -ErrorAction SilentlyContinue).$backupName
                if ($prev) {
                    Set-ItemProperty $ifeo -Name Debugger -Value $prev
                    Remove-ItemProperty $ifeo -Name $backupName
                    Write-Host "Відновлено попередній Debugger: $prev"
                } else {
                    Remove-ItemProperty $ifeo -Name Debugger -ErrorAction SilentlyContinue
                    Write-Host 'Ctrl+Shift+Esc знову відкриває стандартний диспетчер завдань'
                }
            }
            Remove-Item $shortcut -ErrorAction SilentlyContinue
            Unregister-ElevatedTask
            Stop-InstalledTMan
            if (Test-Path $Dest) { Remove-Item $Dest -Recurse -Force; Write-Host "Видалено $Dest" }
        } else {
            Stop-InstalledTMan
            New-Item -ItemType Directory -Force $Dest | Out-Null
            robocopy $Stage $Dest /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
            if ($LASTEXITCODE -ge 8) { throw "robocopy завершився з кодом $LASTEXITCODE" }
            Write-Host "Скопійовано в $Dest"

            if (-not (Test-Path $ifeo)) { New-Item $ifeo -Force | Out-Null }
            $cur = (Get-ItemProperty $ifeo -ErrorAction SilentlyContinue).Debugger
            $want = "`"$exe`""
            if ($cur -and $cur -ne $want -and -not (Get-ItemProperty $ifeo).$backupName) {
                Set-ItemProperty $ifeo -Name $backupName -Value $cur
                Write-Host "Попередній Debugger збережено: $cur"
            }
            Set-ItemProperty $ifeo -Name Debugger -Value $want
            Write-Host 'Ctrl+Shift+Esc тепер відкриває TMan'

            $ws = New-Object -ComObject WScript.Shell
            $lnk = $ws.CreateShortcut($shortcut)
            $lnk.TargetPath = $exe
            $lnk.WorkingDirectory = $Dest
            $lnk.Description = 'TMan — диспетчер завдань'
            $lnk.Save()
            Write-Host "Ярлик у меню «Пуск»: $shortcut"

            if ($NoElevatedTask) { Unregister-ElevatedTask } else { Register-ElevatedTask }
        }
        exit 0
    } catch {
        Write-Host "ПОМИЛКА: $_" -ForegroundColor Red
        Read-Host 'Enter — закрити'
        exit 1
    }
}

# ── non-elevated half: build as the current user, then ask for UAC once ──
$self = $PSCommandPath
$argsList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$self`"", '-Elevated', '-Dest', "`"$Dest`"")
# The task must run as the logged-on user, even if UAC elevates under another admin account.
$argsList += @('-UserSid', [Security.Principal.WindowsIdentity]::GetCurrent().User.Value)
if ($NoElevatedTask) { $argsList += '-NoElevatedTask' }

if ($Uninstall) {
    $argsList += '-Uninstall'
} else {
    $repo = Split-Path -Parent $PSScriptRoot
    $Stage = Join-Path ([IO.Path]::GetTempPath()) "tman-publish-$PID"
    Write-Host 'Збираю Release…'
    # Separate OutputPath: a TMan running from bin\Release must not block the build.
    $binTmp = "$Stage-bin\"
    dotnet publish (Join-Path $repo 'TMan\TMan.csproj') -c Release -o $Stage -nologo -v q "-p:OutputPath=$binTmp"
    $code = $LASTEXITCODE
    Remove-Item $binTmp -Recurse -Force -ErrorAction SilentlyContinue
    if ($code -ne 0) { throw 'Збірка не вдалася' }
    $argsList += @('-Stage', "`"$Stage`"")
}

Write-Host 'Потрібні права адміністратора — підтвердь запит UAC…'
$p = Start-Process pwsh -Verb RunAs -ArgumentList $argsList -Wait -PassThru
if ($Stage) { Remove-Item $Stage -Recurse -Force -ErrorAction SilentlyContinue }
if ($p.ExitCode -ne 0) { throw "Встановлення не вдалося (код $($p.ExitCode))" }

$dbg = (Get-ItemProperty $ifeo -ErrorAction SilentlyContinue).Debugger
Write-Host ''
Write-Host "IFEO taskmgr.exe Debugger = $(if ($dbg) { $dbg } else { '<немає>' })"
if (-not $Uninstall) { Write-Host "Готово. Натисни Ctrl+Shift+Esc." -ForegroundColor Green }

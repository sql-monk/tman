#Requires -Version 7
# Installs ttop (console process viewer in the style of htop/btop) for the current user. No admin rights needed.
#
#   pwsh tools\install-ttop.ps1               build, copy to %LOCALAPPDATA%\Programs\ttop, add that folder to the user PATH
#   pwsh tools\install-ttop.ps1 -Alias htop   the same, plus "Set-Alias htop ttop" in the pwsh profile
#   pwsh tools\install-ttop.ps1 -Uninstall    remove the files, the PATH entry and the profile alias
param(
    [switch]$Uninstall,
    [string]$Alias,
    [string]$Dest = (Join-Path $env:LOCALAPPDATA 'Programs\ttop')
)
$ErrorActionPreference = 'Stop'
$marker = '# ttop: tools\install-ttop.ps1'
$profileFile = $PROFILE.CurrentUserAllHosts   # profile.ps1: every pwsh host (terminal, VS Code)

function Get-UserPath { [Environment]::GetEnvironmentVariable('Path', 'User') ?? '' }

function Test-InPath([string]$dir) {
    (Get-UserPath).Split(';', [StringSplitOptions]::RemoveEmptyEntries) |
        Where-Object { $_.TrimEnd('\') -ieq $dir.TrimEnd('\') }
}

function Remove-ProfileAlias {
    if (-not (Test-Path $profileFile)) { return }
    $lines = Get-Content $profileFile
    $kept = $lines | Where-Object { -not $_.EndsWith($marker) }
    if ($kept.Count -ne $lines.Count) {
        Set-Content $profileFile $kept -Encoding utf8
        Write-Host "Прибрано псевдонім із $profileFile"
    }
}

function Stop-InstalledTtop {
    Get-Process ttop -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith($Dest, [StringComparison]::OrdinalIgnoreCase) } |
        ForEach-Object { Write-Host "Закриваю ttop (PID $($_.Id))"; $_.Kill(); $_.WaitForExit(5000) | Out-Null }
}

if ($Uninstall) {
    Stop-InstalledTtop
    if (Test-Path $Dest) { Remove-Item $Dest -Recurse -Force; Write-Host "Видалено $Dest" }
    if (Test-InPath $Dest) {
        $rest = (Get-UserPath).Split(';', [StringSplitOptions]::RemoveEmptyEntries) | Where-Object { $_.TrimEnd('\') -ine $Dest.TrimEnd('\') }
        [Environment]::SetEnvironmentVariable('Path', ($rest -join ';'), 'User')
        Write-Host "Прибрано $Dest із PATH користувача"
    }
    Remove-ProfileAlias
    return
}

$repo = Split-Path -Parent $PSScriptRoot
$stage = Join-Path ([IO.Path]::GetTempPath()) "ttop-publish-$PID"
Write-Host 'Збираю ttop (Release, один exe)…'
# Separate OutputPath: a ttop running from bin\Release must not block the build.
dotnet publish (Join-Path $repo 'TTop\TTop.csproj') -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -p:DebugType=none -o $stage -nologo -v q "-p:OutputPath=$stage-bin\"
$code = $LASTEXITCODE
Remove-Item "$stage-bin" -Recurse -Force -ErrorAction SilentlyContinue
if ($code -ne 0) { throw 'Збірка не вдалася' }

Stop-InstalledTtop
New-Item -ItemType Directory -Force $Dest | Out-Null
Copy-Item (Join-Path $stage '*') $Dest -Recurse -Force
Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "Скопійовано в $Dest"

if (-not (Test-InPath $Dest)) {
    $cur = (Get-UserPath).TrimEnd(';')
    [Environment]::SetEnvironmentVariable('Path', ($cur ? "$cur;$Dest" : $Dest), 'User')
    Write-Host "Додано $Dest до PATH користувача (нові вікна терміналу побачать ttop)"
}
if (-not ($env:Path.Split(';') -contains $Dest)) { $env:Path += ";$Dest" }

if ($Alias) {
    Remove-ProfileAlias
    # Never New-Item -Force on an existing file: that would empty the user's profile.
    if (-not (Test-Path $profileFile)) {
        New-Item -ItemType Directory -Force (Split-Path $profileFile) | Out-Null
        New-Item -ItemType File -Path $profileFile | Out-Null
    }
    Add-Content $profileFile "Set-Alias $Alias ttop  $marker" -Encoding utf8
    Write-Host "Псевдонім «$Alias» → ttop додано до $profileFile"
}

Write-Host ''
Write-Host 'Готово. Запуск: ttop   (довідка всередині — F1, параметри — ttop --help)' -ForegroundColor Green

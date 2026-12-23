#Requires -Version 7
# Builds the release files into dist\:
#
#   TMan-<version>-setup.exe      installer with everything inside (.NET runtime too); for a computer that has nothing
#   TMan-<version>-win-x64.zip    TMan without an installer; needs .NET Desktop Runtime 11
#   ttop.exe                      console viewer, one file; needs .NET Runtime 11
#
# The version comes from TMan.csproj.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $repo 'dist'
$tmp = Join-Path ([IO.Path]::GetTempPath()) "tman-release-$PID"
$csc = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$version = ([xml](Get-Content (Join-Path $repo 'TMan\TMan.csproj'))).Project.PropertyGroup.Version

function Publish([string]$Project, [string]$Out, [string[]]$Options) {
    # Separate OutputPath: a program running from bin\Release must not block the build.
    dotnet publish (Join-Path $repo $Project) -c Release -r win-x64 -o $Out -nologo -v q -p:DebugType=none "-p:OutputPath=$Out-bin\" @Options
    if ($LASTEXITCODE -ne 0) { throw "Збірка $Project не вдалася" }
}

New-Item -ItemType Directory -Force $dist, "$tmp\payload" | Out-Null
try {
    Write-Host "TMan $version → $dist"
    Publish 'TMan\TMan.csproj' "$tmp\portable" @('--self-contained', 'false')
    Publish 'TTop\TTop.csproj' "$tmp\ttop" @('--self-contained', 'false', '-p:PublishSingleFile=true')
    Publish 'TMan\TMan.csproj' "$tmp\payload\app" @('--self-contained', 'true', '-p:SatelliteResourceLanguages=en')
    Remove-Item "$tmp\payload\app-bin" -Recurse -Force
    Copy-Item "$PSScriptRoot\install.ps1" "$tmp\payload"

    $setup = Join-Path $dist "TMan-$version-setup.exe"
    $zip = Join-Path $dist "TMan-$version-win-x64.zip"
    Remove-Item $setup, $zip -ErrorAction SilentlyContinue
    [IO.Compression.ZipFile]::CreateFromDirectory("$tmp\portable", $zip, 'SmallestSize', $false)
    Copy-Item "$tmp\ttop\ttop.exe" $dist -Force

    [IO.Compression.ZipFile]::CreateFromDirectory("$tmp\payload", "$tmp\payload.zip", 'SmallestSize', $false)
    Set-Content "$tmp\Version.cs" "[assembly: System.Reflection.AssemblyVersion(`"$version`")] [assembly: System.Reflection.AssemblyInformationalVersion(`"$version`")]"
    & $csc /nologo /codepage:65001 /optimize /target:winexe /platform:x64 "/out:$setup" "/win32icon:$repo\TMan\Assets\tman.ico" `
        "/win32manifest:$PSScriptRoot\setup\setup.manifest" "/resource:$tmp\payload.zip,payload.zip" `
        /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll `
        "$PSScriptRoot\setup\Setup.cs" "$tmp\Version.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Збірка setup.exe не вдалася' }
    Get-Item $setup, $zip, "$dist\ttop.exe" | ForEach-Object { '{0,-32} {1,7:N1} МБ' -f $_.Name, ($_.Length / 1MB) }
} finally {
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
}

# Builds AC2ModL into dist\ with the next build number, and refreshes the desktop shortcut so its name and tooltip carry the
# version and build ("AC2ModL v1.1.0 Build 2.lnk"), like the other tools' shortcuts on the desktop.
#
#   .\publish.ps1            raise the build count by one, publish, refresh the shortcut
#   .\publish.ps1 -NoBump    publish again under the current build count
#
# The version (1.1.0) is the <Version> in AC2ModL\AC2ModL.csproj; raise it there for a release.
param([switch]$NoBump)
$ErrorActionPreference = 'Stop'

$root    = $PSScriptRoot
$project = Join-Path $root 'AC2ModL\AC2ModL.csproj'
$counter = Join-Path $root 'AC2ModL\build.number'
$dist    = Join-Path $root 'dist'

$build = [int](Get-Content $counter -Raw).Trim()
if (-not $NoBump) { $build++; Set-Content -Path $counter -Value $build -Encoding ascii }
$version = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1

New-Item -ItemType Directory -Force $dist | Out-Null
$exe = Join-Path $dist 'AC2ModL.exe'
# A running launcher cannot be overwritten, but it can be renamed: move it aside, and the new exe takes its place.
if (Test-Path $exe) {
    Get-ChildItem $dist -Filter 'AC2ModL.exe.old*' -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
    Move-Item $exe (Join-Path $dist ('AC2ModL.exe.old' + [guid]::NewGuid().ToString('N').Substring(0, 6))) -Force
}

dotnet publish $project -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o $dist --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

# The desktop shortcut: one per build name, the earlier AC2ModL ones replaced.
$desktop = [Environment]::GetFolderPath('Desktop')
$name    = "AC2ModL v$version Build $build"
$shell   = New-Object -ComObject WScript.Shell
foreach ($old in Get-ChildItem $desktop -Filter 'AC2ModL*.lnk' -ErrorAction SilentlyContinue) {
    if ($shell.CreateShortcut($old.FullName).TargetPath -ieq $exe) { Remove-Item $old.FullName -Force }
}
$link = $shell.CreateShortcut((Join-Path $desktop "$name.lnk"))
$link.TargetPath       = $exe
$link.WorkingDirectory = $dist
$link.IconLocation     = "$exe,0"
$link.Description      = "AC2ModL v$version (build $build) - Asheron's Call 2: Legions server launcher"
$link.Save()

Write-Host "Published AC2ModL v$version build $build to $dist"
Write-Host "Desktop shortcut: $name.lnk"

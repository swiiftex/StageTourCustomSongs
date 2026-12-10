# Builds the mod, runs the tests, and builds the setup program with the mod inside it, into dist\.
# The mod builds against the files MelonLoader generates in a Stage Tour install, so run the game once with
# MelonLoader first. Pass -GameDir if Stage Tour is not in Steam's default library.
param([string]$GameDir)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$modArgs = @('build', 'src/StageTourCustomSongs.csproj', '-c', 'Release')
if ($GameDir) { $modArgs += "-p:GameDir=$GameDir" }
& dotnet @modArgs
if ($LASTEXITCODE -ne 0) { throw 'The mod did not build.' }

& dotnet test tests/StageTourCustomSongs.Tests
if ($LASTEXITCODE -ne 0) { throw 'The tests failed.' }

& dotnet build installer/Installer.csproj -c Release
if ($LASTEXITCODE -ne 0) { throw 'The setup program did not build.' }

New-Item -ItemType Directory -Force dist | Out-Null
Copy-Item installer/bin/Release/net48/StageTourCustomSongsSetup.exe dist/ -Force
Compress-Archive -Path src/bin/Release/net6.0/StageTourCustomSongs.dll -DestinationPath dist/StageTourCustomSongs.zip -Force
Get-ChildItem dist | Format-Table Name, Length

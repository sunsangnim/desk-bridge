# Builds publish\DeskBridge.exe, which runs without installing .NET.
$ErrorActionPreference = 'Stop'
dotnet publish "$PSScriptRoot\src\DeskBridge" -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none `
    -o "$PSScriptRoot\publish" --nologo -v q
exit $LASTEXITCODE

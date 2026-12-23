#!/bin/sh
# Builds this version and a pretend next one, then checks that the first updates itself to the second.
cd "$(dirname "$0")" || exit 1
work=$(mktemp -d) || exit 1
trap 'rm -rf "$work"' EXIT
publish() {
  dotnet publish src/DeskBridge -c Release -r win-x64 --self-contained -p:PublishSingleFile=true \
    -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none $2 \
    --artifacts-path "$(cygpath -w "$work/$1-build")" -o "$(cygpath -w "$work/$1")" --nologo -v q
}
publish old "" & a=$!
publish new "-p:Version=99.0.0" & b=$!
wait $a && wait $b || exit 1
DESKBRIDGE_OLD=$(cygpath -w "$work/old/DeskBridge.exe") DESKBRIDGE_NEW=$(cygpath -w "$work/new/DeskBridge.exe") \
  dotnet test --no-build --nologo -v q --logger "console;verbosity=normal" --filter "FullyQualifiedName~UpdateEndToEnd"

#!/bin/sh
# Builds once, then runs the slow network tests in parallel with the rest.
cd "$(dirname "$0")" || exit 1
dotnet build -v q --nologo || exit 1
run() { dotnet test --no-build --nologo -v q --filter "$1"; }
run "FullyQualifiedName~Silent_peer" & a=$!
run "FullyQualifiedName~Input_overtakes" & b=$!
run "FullyQualifiedName!~Silent_peer&FullyQualifiedName!~Input_overtakes" & c=$!
status=0
for p in $a $b $c; do wait $p || status=1; done
exit $status

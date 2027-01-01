#!/bin/bash
set -euo pipefail
out=build/timer
mkdir -p "$out"
if [[ -z "${MM_CORE:-}" ]]; then
    curl -fsSL --retry 3 https://codeload.github.com/alliedmodders/metamod-source/tar.gz/1bcf33635957e2262aeab0fa5042f05cae725a8d~1 -o "$out/mm.tar.gz"
    echo "c6174f227a769d08df246efadb0d7114fc7b134b0e561fead032c4819b9841f8  $out/mm.tar.gz" | sha256sum -c -
    tar -xf "$out/mm.tar.gz" -C "$out" --strip-components=1
    MM_CORE=$out/core
fi
if [[ -z "${KZ_PUBLIC:-}" ]]; then
    curl -fsSL --retry 3 https://raw.githubusercontent.com/KZGlobalTeam/cs2kz-metamod/v0.0.205/src/public/ics2kz.h -o "$out/ics2kz.h"
    KZ_PUBLIC=$out
fi
echo "19c5cf043d1b28b841beefa878be8db88cc9dd056a2ec0295a18ba9baa54b74b  $KZ_PUBLIC/ics2kz.h" | sha256sum -c -
g++ -std=c++17 -O2 -fPIC -shared -fvisibility=hidden -DMETA_NO_HL2SDK -DMETA_IS_SOURCE2=1 \
    -I"$MM_CORE" -I"$MM_CORE/sourcehook" -I"$KZ_PUBLIC" native/results.cpp -Wl,-z,defs -o "$out/matchtimer.so"

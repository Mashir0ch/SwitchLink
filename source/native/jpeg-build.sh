#!/bin/sh
set -eu
cd "$(dirname "$0")"
# MinGW-w64, NASM, CMake and make. No source patches.
work=${1:-$(mktemp -d)}
version=3.2.2
cc=${CC:-x86_64-w64-mingw32-gcc}
src="$work/libjpeg-turbo-$version"
if [ ! -f "$work/t.tgz" ]; then
    curl -fsSL "https://github.com/libjpeg-turbo/libjpeg-turbo/releases/download/$version/libjpeg-turbo-$version.tar.gz" -o "$work/t.tgz"
fi
echo "6d47c2b56790451c118a7a5d6a905c7a0f0ca51ba7adeaf5321f576d95ed385a  $work/t.tgz" | sha256sum -c
tar xzf "$work/t.tgz" -C "$work"
cmake -S "$src" -B "$work/win" -G "Unix Makefiles" -DCMAKE_INSTALL_PREFIX="$work/out" \
    -DCMAKE_SYSTEM_NAME=Windows -DCMAKE_SYSTEM_PROCESSOR=x86_64 -DCMAKE_C_COMPILER="$cc" \
    -DCMAKE_POSITION_INDEPENDENT_CODE=ON -DWITH_JAVA=OFF -DWITH_SIMD=ON -DREQUIRE_SIMD=ON \
    -DENABLE_SHARED=OFF -DWITH_TOOLS=OFF -DCMAKE_BUILD_TYPE=Release
cmake --build "$work/win" --target turbojpeg-static -j4
"$cc" -std=c11 -O3 -Wall -shared -static -s -Wl,--no-insert-timestamp -o SwitchJpeg.dll \
    jpeg.c -I"$src/src" -I"$work/win" "$work/win/libturbojpeg.a" -lgdi32 -luser32

#!/bin/sh
set -eu
cd "$(dirname "$0")"
${CXX:-x86_64-w64-mingw32-g++} -std=c++17 -O3 -Wall -shared -static -s -Wl,--no-insert-timestamp -o SwitchVideo.dll video.cpp -ld3d11 -ldxgi -ldxguid -lmfplat -lmfuuid -lwmcodecdspuuid -lole32 -luuid -lstrmiids

#!/bin/sh
cd "$(dirname "$0")"
clang++ -dynamiclib -arch x86_64 -arch arm64 -std=c++17 -fobjc-arc -O2 -mmacosx-version-min=11.0 \
    -framework AppKit -framework Metal -framework QuartzCore -o ../libcshdr.dylib hdr.mm
codesign -f -s - ../libcshdr.dylib

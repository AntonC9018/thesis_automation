#!/bin/bash
set -euo pipefail

sudo apt update
sudo apt install -y \
    libc6 \
    libc6-dev \
    libleptonica-dev \
    libtesseract-dev \
    tesseract-ocr \
    tesseract-ocr-ron \
    tesseract-ocr-rus \
    tesseract-ocr-osd

OUT="./bin/Debug/net10.0"

mkdir -p "$OUT/x64"
mkdir -p "$OUT/runtimes/linux-x64/native"

ln -sf /usr/lib/x86_64-linux-gnu/libleptonica.so "$OUT/x64/libleptonica-1.82.0.so"
ln -sf /usr/lib/x86_64-linux-gnu/libtesseract.so "$OUT/x64/libtesseract50.so"

ln -sf /lib/x86_64-linux-gnu/libdl.so.2 "$OUT/libdl.so"
ln -sf /lib/x86_64-linux-gnu/libdl.so.2 "$OUT/runtimes/linux-x64/native/libdl.so"

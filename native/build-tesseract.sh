#!/usr/bin/env bash
# Builds a self-contained 64-bit Windows tesseract DLL (no VC++ runtime needed)
# with MinGW-w64 on Linux. Usage: native/build-tesseract.sh <work-dir>
set -euo pipefail
W=$(realpath "${1:-.}"); cd "$W"
LEPT=1.85.0; TESS=5.5.1
[ -f lept.tgz ] || curl -fsSL -o lept.tgz "https://codeload.github.com/DanBloomberg/leptonica/tar.gz/refs/tags/$LEPT"
[ -f tess.tgz ] || curl -fsSL -o tess.tgz "https://codeload.github.com/tesseract-ocr/tesseract/tar.gz/refs/tags/$TESS"
rm -rf src && mkdir src && tar xzf lept.tgz -C src && tar xzf tess.tgz -C src
cat > tc.cmake <<'T'
set(CMAKE_SYSTEM_NAME Windows)
set(CMAKE_SYSTEM_PROCESSOR x86_64)
set(CMAKE_C_COMPILER x86_64-w64-mingw32-gcc-posix)
set(CMAKE_CXX_COMPILER x86_64-w64-mingw32-g++-posix)
set(CMAKE_RC_COMPILER x86_64-w64-mingw32-windres)
set(CMAKE_FIND_ROOT_PATH /usr/x86_64-w64-mingw32)
set(CMAKE_FIND_ROOT_PATH_MODE_PROGRAM NEVER)
set(CMAKE_FIND_ROOT_PATH_MODE_LIBRARY ONLY)
set(CMAKE_FIND_ROOT_PATH_MODE_INCLUDE ONLY)
T
# GCC does not keep 32-byte stack alignment on Win64, so AVX moves must be unaligned.
F="-O2 -DNDEBUG -Wa,-muse-unaligned-vector-move -D_WIN32_WINNT=0x0A00"
cmake -S src/leptonica-$LEPT -B b-lept -G Ninja -DCMAKE_TOOLCHAIN_FILE=$W/tc.cmake -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_C_FLAGS="$F" -DBUILD_SHARED_LIBS=OFF -DSW_BUILD=OFF -DBUILD_PROG=OFF -DCMAKE_INSTALL_PREFIX=$W/out \
  -DENABLE_ZLIB=OFF -DENABLE_PNG=OFF -DENABLE_GIF=OFF -DENABLE_JPEG=OFF -DENABLE_TIFF=OFF -DENABLE_WEBP=OFF -DENABLE_OPENJPEG=OFF
ninja -C b-lept install
cmake -S src/tesseract-$TESS -B b-tess -G Ninja -DCMAKE_TOOLCHAIN_FILE=$W/tc.cmake -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_C_FLAGS="$F" -DCMAKE_CXX_FLAGS="$F" -DBUILD_SHARED_LIBS=OFF -DSW_BUILD=OFF -DBUILD_TRAINING_TOOLS=OFF -DBUILD_TESTS=OFF \
  -DLEPT_TIFF_RESULT=1 -DLEPT_TIFF_RESULT__TRYRUN_OUTPUT="" -DDISABLE_ARCHIVE=ON -DDISABLE_CURL=ON -DDISABLE_TIFF=ON -DGRAPHICS_DISABLED=ON -DENABLE_NATIVE=OFF -DOPENMP_BUILD=OFF \
  -DLeptonica_DIR=$W/out/lib/cmake/leptonica -DCMAKE_FIND_ROOT_PATH="/usr/x86_64-w64-mingw32;$W/out" -DCMAKE_INSTALL_PREFIX=$W/out
ninja -C b-tess libtesseract
A=$(find b-tess -name 'libtesseract*.a' | head -1); L=$(find out -name 'liblept*.a' | head -1)
cat > exports.def <<'D'
LIBRARY documind_ocr
EXPORTS
  TessVersion
  TessBaseAPICreate
  TessBaseAPIDelete
  TessBaseAPIInit3
  TessBaseAPISetPageSegMode
  TessBaseAPISetVariable
  TessBaseAPISetImage
  TessBaseAPISetSourceResolution
  TessBaseAPIGetUTF8Text
  TessBaseAPIMeanTextConf
  TessBaseAPIClear
  TessBaseAPIEnd
  TessDeleteText
D
x86_64-w64-mingw32-g++-posix -shared -static -static-libgcc -static-libstdc++ -O2 -s -o documind_ocr.dll exports.def \
  -Wl,--whole-archive "$A" -Wl,--no-whole-archive "$L" -lws2_32 -lgdi32
ls -la documind_ocr.dll; x86_64-w64-mingw32-objdump -p documind_ocr.dll | grep 'DLL Name'

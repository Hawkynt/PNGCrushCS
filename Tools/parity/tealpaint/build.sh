#!/usr/bin/env bash
# Builds tealpaint-oracle: this folder's driver linked with TealPoint's unmodified paintlib sources.
# The sources are all rights reserved and are not in this repository; unpack paintdev.zip
# (http://www.tealpoint.com/download/dev/paintdev.zip) into the folder given as the first argument.
# paintlib assumes 32-bit longs, so it is built as a static i386 program in a Debian container.
# Usage: build.sh <paintdev folder> [output folder]
set -euo pipefail
src=$(realpath "$1"); out=$(realpath "${2:-.}"); here=$(dirname "$(realpath "$0")")
docker run --rm --platform linux/386 -u 0 -v "$src:/src:ro" -v "$here:/tool:ro" -v "$out:/out" i386/debian:bookworm-slim sh -c "
  apt-get -qq update >/dev/null && apt-get -qq install -y g++ >/dev/null &&
  g++ -std=gnu++98 -w -fpermissive -O1 -static -Dmacintosh=1 -include /tool/shim.h -I /src \
      -o /out/tealpaint-oracle -x c++ /tool/tealpaint_oracle.c &&
  chown $(id -u):$(id -g) /out/tealpaint-oracle"
echo "$out/tealpaint-oracle"

#!/usr/bin/env bash
# Release build of both optional FSR 4 Vulkan libraries on the host's libc and C++ runtime.
# Ubuntu 22.04's distro Vulkan/SPIR-V headers predate FP8 cooperative matrices. Fetch pinned, header-only Vulkan
# definitions and build just the matching SPIR-V validator. Neither dependency is shipped in the release.
# Usage: build-fsr4-linux.sh <output directory> [AMD SDK 2.4.0 upscaler DLL] [AMD SDK 2.4.0 frame-generation DLL]
set -euo pipefail
here=$(cd -- "$(dirname -- "$0")" && pwd)
out=${1:?output directory required}
mkdir -p "$out"
out=$(cd -- "$out" && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

for tool in git cmake ninja python3 g++; do
    command -v "$tool" >/dev/null || { echo "missing: $tool" >&2; exit 1; }
done
# The revision triplet used for the validated FSR 4.0.2 build (Vulkan-Headers v1.4.370).
checkout() {
    local url=$1 commit=$2 dir=$3
    mkdir -p "$dir"
    git -C "$dir" init -q
    git -C "$dir" fetch --quiet --depth 1 "$url" "$commit"
    git -C "$dir" checkout --quiet --detach FETCH_HEAD
    [ "$(git -C "$dir" rev-parse HEAD)" = "$commit" ]
}
checkout https://github.com/KhronosGroup/Vulkan-Headers.git ca4ece43971296ea761ab4d80425b2bdc142db71 "$work/Vulkan-Headers"
checkout https://github.com/KhronosGroup/SPIRV-Tools.git 8d1dab26c05c1074957935926f234ebc7f70c0f2 "$work/SPIRV-Tools"
checkout https://github.com/KhronosGroup/SPIRV-Headers.git ce4f29cd5a7b810166292fcf2bb0f7fb9918c60e "$work/SPIRV-Tools/external/spirv-headers"

jobs=$(nproc)
if [ "$jobs" -gt 8 ]; then jobs=8; fi
export CMAKE_BUILD_PARALLEL_LEVEL=${CMAKE_BUILD_PARALLEL_LEVEL:-$jobs}
cmake -S "$work/SPIRV-Tools" -B "$work/spirv-build" -G Ninja -DCMAKE_BUILD_TYPE=Release -DSPIRV_SKIP_TESTS=ON -DSPIRV_WERROR=OFF
cmake --build "$work/spirv-build" --target spirv-val

export PATH="$work/spirv-build/tools:$PATH"
export SPIRV_GRAMMAR="$work/SPIRV-Tools/external/spirv-headers/include/spirv/unified1/spirv.core.grammar.json"
export CPLUS_INCLUDE_PATH="$work/Vulkan-Headers/include${CPLUS_INCLUDE_PATH:+:$CPLUS_INCLUDE_PATH}"
export CMAKE_PREFIX_PATH="$work/Vulkan-Headers${CMAKE_PREFIX_PATH:+:$CMAKE_PREFIX_PATH}"

"$here/build-fsr4up-linux.sh" "$out" "${2:-}"
"$here/build-fsr4fg-linux.sh" "$out" "${3:-}"
for provider in fsr4up-vk fsr4fg-vk; do
    mkdir -p "$out/licenses/$provider"
    mv "$out/LICENSE-$provider.txt" "$out/licenses/$provider/LICENSE"
    mv "$out/THIRD_PARTY_NOTICES-$provider.md" "$out/licenses/$provider/THIRD_PARTY_NOTICES.md"
done

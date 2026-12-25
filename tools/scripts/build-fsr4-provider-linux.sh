#!/usr/bin/env bash
# Builds one of the optional MIT-licensed FSR 4 Vulkan providers from pinned source and AMD's SDK 2.4.0 DLL.
# The SDK's shader/model data is extracted by the provider's own build, which also checks the DLL hash.
# Usage: build-fsr4-provider-linux.sh upscaler|framegeneration [output directory] [AMD SDK 2.4.0 DLL]
set -euo pipefail
case "${1:-}" in
    upscaler)
        provider=fsr4up-vk
        commit=bef010431d775de1d07e1145d387798ecf84c47b
        effect=FSR4UP
        target=fsr4up
        stem=amd_fidelityfx_upscaler_vk
        library=libamd_fidelityfx_upscaler_vk.so
        hash=4a7e895af6e0b615d40a84d59eb8c2b1054ad91cdd0c739567940270d51bdab7
        ;;
    framegeneration)
        provider=fsr4fg-vk
        commit=d61d9bb748bf7c9bcbe4cd8ddee15f11a9ba8ddc
        effect=FSR4FG
        target=fsr4fg
        stem=amd_fidelityfx_framegeneration_vk
        library=amd_fidelityfx_framegeneration_vk.so
        hash=d002dabff8c5e71eaa715fc99438cd4dc81230262a7897b16bc402efec3498b4
        ;;
    *) echo "usage: $0 upscaler|framegeneration [output directory] [AMD SDK 2.4.0 DLL]" >&2; exit 2 ;;
esac
here=$(cd -- "$(dirname -- "$0")" && pwd)
out=${2:-"$here/../../dlss-runtime"}
dll=${3:-}
for tool in git cmake python3 sha256sum; do
    command -v "$tool" >/dev/null || { echo "missing: $tool" >&2; exit 1; }
done
if [ "$effect" = FSR4FG ]; then
    command -v spirv-val >/dev/null || { echo "missing: spirv-val" >&2; exit 1; }
fi

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir -p "$out"
out=$(cd -- "$out" && pwd)
if [ -z "$dll" ]; then
    command -v curl >/dev/null || { echo "missing: curl" >&2; exit 1; }
    dll="$work/$stem.dll"
    curl -fsSL "https://raw.githubusercontent.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/v2.4.0/Kits/FidelityFX/signedbin/$stem.dll" -o "$dll"
fi
dll=$(realpath "$dll")
printf '%s  %s\n' "$hash" "$dll" | sha256sum -c -

src="$work/source"
mkdir -p "$src"
git -C "$src" init -q
git -C "$src" fetch --quiet --depth 1 "https://github.com/auz466/$provider.git" "$commit"
git -C "$src" checkout --quiet --detach FETCH_HEAD
[ "$(git -C "$src" rev-parse HEAD)" = "$commit" ]

cmake -S "$src" -B "$work/build" -DCMAKE_BUILD_TYPE=Release \
    "-D${effect}_AMD_DLL=$dll" "-D${effect}_BUILD_HARNESS=OFF" "-D${effect}_BUILD_HARNESS_EXE=OFF"
cmake --build "$work/build" --target "$target" --parallel "${CMAKE_BUILD_PARALLEL_LEVEL:-$(nproc)}"

cp "$work/build/$stem.so" "$out/$library"
cp "$src/LICENSE" "$out/LICENSE-$provider.txt"
cp "$src/THIRD_PARTY_NOTICES.md" "$out/THIRD_PARTY_NOTICES-$provider.md"
echo "built $out/$library ($provider $commit)"

#!/usr/bin/env bash
# Builds the FSR Upscaling 4.1.2 Vulkan provider from pinned source and AMD's SDK 2.4.0 DLL.
# Usage: build-fsr4up-linux.sh [output directory] [AMD SDK 2.4.0 DLL]
# Requires modern Vulkan headers, a C++20 compiler and SPIRV-Headers (or SPIRV_GRAMMAR).
set -euo pipefail
here=$(cd -- "$(dirname -- "$0")" && pwd)
exec "$here/build-fsr4-provider-linux.sh" upscaler "$@"

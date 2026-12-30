#!/usr/bin/env bash
set -euo pipefail

PROJECT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

GAME_DIR="${GORILLA_TAG_DIR:-}"
if [ -z "$GAME_DIR" ]; then
  for candidate in \
    "$HOME/.local/share/Steam/steamapps/common/Gorilla Tag" \
    "$HOME/.steam/steam/steamapps/common/Gorilla Tag"; do
    if [ -d "$candidate/Gorilla Tag_Data/Managed" ]; then
      GAME_DIR="$candidate"
      break
    fi
  done
fi

if [ -z "$GAME_DIR" ] || [ ! -d "$GAME_DIR/Gorilla Tag_Data/Managed" ]; then
  echo "ERROR: Gorilla Tag install not found. Set GORILLA_TAG_DIR=/path/to/Gorilla Tag" >&2
  exit 1
fi

M="$GAME_DIR/Gorilla Tag_Data/Managed"
B="$GAME_DIR/BepInEx/core"
P="$GAME_DIR/BepInEx/plugins"
GL="$P/Gorilla Library/GorillaLibrary.dll"
CI="$P/ComputerInterface/ComputerInterface.BepInEx.dll"
if [ ! -f "$CI" ]; then
  CI="$PROJECT_DIR/lib/ComputerInterface.BepInEx.dll"
fi
BANANA="$P/BananaOS.dll"
if [ ! -f "$BANANA" ]; then
  BANANA="$PROJECT_DIR/lib/BananaOS.dll"
fi

if [ ! -f "$GL" ]; then
  echo "ERROR: GorillaLibrary.dll not found at: $GL" >&2
  exit 1
fi
if [ ! -f "$CI" ]; then
  echo "ERROR: ComputerInterface.BepInEx.dll not found at $P/ComputerInterface or $PROJECT_DIR/lib" >&2
  exit 1
fi
if [ ! -f "$BANANA" ]; then
  echo "ERROR: BananaOS.dll not found at $P/BananaOS.dll or $PROJECT_DIR/lib" >&2
  exit 1
fi

DOTNET="${DOTNET_BIN:-$(command -v dotnet || echo "$HOME/.dotnet/dotnet")}"
SDK_LINE="$("$DOTNET" --list-sdks | tail -n 1)"
SDK_VER="$(echo "$SDK_LINE" | awk '{print $1}')"
SDK_ROOT="$(echo "$SDK_LINE" | sed -E 's/.*\[(.*)\]/\1/')"
CSC="$SDK_ROOT/$SDK_VER/Roslyn/bincore/csc.dll"

mkdir -p "$PROJECT_DIR/bin/Release"

RES_ARGS=()
for mesh in "$PROJECT_DIR"/Resources/*.gfmesh; do
  [ -f "$mesh" ] || continue
  RES_ARGS+=("-resource:$mesh,GTagFemaleModel.Resources.$(basename "$mesh")")
done

"$DOTNET" "$CSC" \
  -target:library \
  -optimize+ \
  -nostdlib+ \
  -noconfig \
  -langversion:latest \
  -out:"$PROJECT_DIR/bin/Release/GTagFemaleModel.dll" \
  -r:"$M/mscorlib.dll" \
  -r:"$M/netstandard.dll" \
  -r:"$M/System.dll" \
  -r:"$M/System.Core.dll" \
  -r:"$B/BepInEx.dll" \
  -r:"$B/0Harmony.dll" \
  -r:"$GL" \
  -r:"$CI" \
  -r:"$BANANA" \
  -r:"$M/Assembly-CSharp.dll" \
  -r:"$M/PhotonUnityNetworking.dll" \
  -r:"$M/PhotonRealtime.dll" \
  -r:"$M/Photon3Unity3D.dll" \
  -r:"$M/UnityEngine.dll" \
  -r:"$M/UnityEngine.CoreModule.dll" \
  -r:"$M/UnityEngine.PhysicsModule.dll" \
  "${RES_ARGS[@]}" \
  "$PROJECT_DIR"/*.cs

# CI builds should produce the assembly without requiring a local game install.
if [ "${BUILD_ONLY:-false}" = "true" ]; then
  echo "Built assembly: $PROJECT_DIR/bin/Release/GTagFemaleModel.dll"
  exit 0
fi

# Atomic inode swap so rebuilding while Gorilla Tag is open never corrupts Wine/Mono's mmap!
cp "$PROJECT_DIR/bin/Release/GTagFemaleModel.dll" "$P/.GTagFemaleModel.dll.tmp"
mv -f "$P/.GTagFemaleModel.dll.tmp" "$P/GTagFemaleModel.dll"
echo "Built and installed (${#RES_ARGS[@]} embedded edited Gorilla FBX meshes): $P/GTagFemaleModel.dll"

#!/bin/bash
# Builds every mod with the .NET SDK's C# compiler (used by the maintainer on Linux).
# On Windows use `dotnet build` with the .csproj files instead.
GAME="${GAME:-/mnt/user-data/uploads/Casualties Unknown}"
M="$GAME/CasualtiesUnknown_Data/Managed"; C="$GAME/BepInEx/core"; L="$GAME/BepInEx/plugins/CUCoreLib/CUCoreLib.dll"
CSC=$(ls /usr/lib/dotnet/sdk/*/Roslyn/bincore/csc.dll | head -1)
cd "$(dirname "$0")"; mkdir -p build
REFS=()
for d in mscorlib netstandard System System.Core Assembly-CSharp UnityEngine UnityEngine.CoreModule UnityEngine.Physics2DModule UnityEngine.InputLegacyModule UnityEngine.UI UnityEngine.ImageConversionModule UnityEngine.IMGUIModule UnityEngine.AudioModule Unity.TextMeshPro UnityEngine.UIModule UnityEngine.TextRenderingModule; do REFS+=("-r:$M/$d.dll"); done
REFS+=("-r:$C/BepInEx.dll" "-r:$C/0Harmony.dll" "-r:$L")
fail=0
for p in ${@:-$(ls src)}; do
  out=$(dotnet "$CSC" -nologo -nostdlib -noconfig -target:library -optimize -langversion:7.3 -nowarn:CS1701,CS0162,CS0649 \
    -out:"build/CU.$p.dll" "${REFS[@]}" shared/Shared.cs src/$p/*.cs 2>&1)
  if [ -n "$out" ]; then echo "== $p"; echo "$out" | head -20; fi
  [ -f "build/CU.$p.dll" ] && echo "built CU.$p.dll" || fail=1
done
exit $fail

#!/usr/bin/env bash
# Refresh the build copies of the TavernCheats UI from the repo.
# The copies are identical to the repo files except the single TMPro
# namespace line (Quest IL2CPP stubs) and the Debug.LogException line
# (Quest stub signature). No UI/design/behavior change.
set -e
SRC=/home/user/TavernCheats
DST=/home/user/TavernCheatsQuest/ui
mkdir -p "$DST"
for f in VrMenu VrPointer VrTheme VrWidgets; do
  sed -e 's/^using TMPro;$/using Il2CppTMPro;/' \
      -e 's|catch (Exception e) { Debug.LogException(e); }|catch (Exception e) { Debug.Log("TaleVr: " + e); }|' \
      "$SRC/$f.cs" > "$DST/$f.cs"
  echo "synced $f.cs"
done
echo "Now rebuild: cd /home/user/TabletUILibQuest && dotnet build -c Release; cd /home/user/TavernCheatsQuest && dotnet build -c Release"

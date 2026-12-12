#!/bin/sh
# Packs a published macOS build into MatPaper.app, a zip (for the update of installed versions) and a disk image
# (for the first installation: drag MatPaper into "Programme").
#
#   scripts/package-macos.sh <publish folder> <rid: osx-arm64|osx-x64> <version> <build number> <output folder>
#
# Out: MatPaper-macOS-<arch>.zip and MatPaper-macOS-<arch>.dmg.
#
# Runs on macOS (iconutil, codesign, ditto, hdiutil). The app has a window and a menu bar icon; whether it shows in the Dock is not in
# Info.plist: "Anwendung ins Tray minimieren" decides at run time (TrayBehavior – on: in the Dock only while the window is open).
# Without an Apple Developer ID the app is signed ad hoc (needed on Apple Silicon); Gatekeeper then asks once
# (right click > Öffnen, or System Settings > Privacy & Security). A library in a protected folder (Pictures, Desktop, Documents,
# external and network volumes) asks for access once; "Festplattenvollzugriff" lets MatPaper reach everything.
set -eu

publish="$1"
rid="$2"
version="$3"
build="$4"
out="$5"

root="$(cd "$(dirname "$0")/.." && pwd)"
arch="${rid#osx-}"
major=$(sed -n 's:.*<MatPaperMajor>\(.*\)</MatPaperMajor>.*:\1:p' "$root/Directory.Build.props")
minor=$(sed -n 's:.*<MatPaperMinor>\(.*\)</MatPaperMinor>.*:\1:p' "$root/Directory.Build.props")
work="$(mktemp -d)"
app="$work/MatPaper.app"

mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$out"
cp -R "$publish/." "$app/Contents/MacOS/"
chmod +x "$app/Contents/MacOS/MatPaper"

# App icon from the rendered branding (tools/render-icons.js): the macOS variant keeps Apple's margin around the tile.
iconset="$work/MatPaper.iconset"
mkdir -p "$iconset"
for size in 16 32 128 256 512; do
  cp "$root/branding/png/matpaper-mac-${size}.png" "$iconset/icon_${size}x${size}.png"
  double=$((size * 2))
  cp "$root/branding/png/matpaper-mac-${double}.png" "$iconset/icon_${size}x${size}@2x.png"
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/MatPaper.icns"

cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key>
  <string>info.schmoldt.matpaper.desktop</string>
  <key>CFBundleName</key>
  <string>MatPaper</string>
  <key>CFBundleDisplayName</key>
  <string>MatPaper</string>
  <key>LSHasLocalizedDisplayName</key>
  <true/>
  <key>CFBundleExecutable</key>
  <string>MatPaper</string>
  <key>CFBundleIconFile</key>
  <string>MatPaper</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleShortVersionString</key>
  <string>${major}.${minor}.${build}</string>
  <key>CFBundleVersion</key>
  <string>${build}</string>
  <key>CFBundleGetInfoString</key>
  <string>MatPaper Desktop ${version}</string>
  <key>NSHumanReadableCopyright</key>
  <string>© Matthias Schmoldt</string>
  <key>LSMinimumSystemVersion</key>
  <string>13.0</string>
  <key>LSApplicationCategoryType</key>
  <string>public.app-category.productivity</string>
  <key>NSHighResolutionCapable</key>
  <true/>
  <key>CFBundleDevelopmentRegion</key>
  <string>de</string>
  <key>NSDesktopFolderUsageDescription</key>
  <string>MatPaper liest und ordnet die Dokumente der Bibliotheken und überwachten Ordner auf deinem Schreibtisch.</string>
  <key>NSDocumentsFolderUsageDescription</key>
  <string>MatPaper liest und ordnet die Dokumente der Bibliotheken und überwachten Ordner in deinem Ordner Dokumente.</string>
  <key>NSDownloadsFolderUsageDescription</key>
  <string>MatPaper nimmt auf Wunsch Dokumente aus deinen Downloads auf.</string>
  <key>NSRemovableVolumesUsageDescription</key>
  <string>MatPaper öffnet Bibliotheken auf externen Laufwerken und nimmt Dokumente von ihnen auf.</string>
  <key>NSNetworkVolumesUsageDescription</key>
  <string>MatPaper öffnet Bibliotheken auf Netzwerkfreigaben und der NAS (SMB).</string>
</dict>
</plist>
PLIST

# The bundle stays MatPaper.app (updates and the launcher find it there, Matthix.Apps docs/NAMING.md §5); Finder, Dock and Launchpad show
# the name of the product through the localized display name.
for lang in de en Base; do
  mkdir -p "$app/Contents/Resources/$lang.lproj"
  printf '"CFBundleDisplayName" = "MatPaper";\n"CFBundleName" = "MatPaper";\n' > "$app/Contents/Resources/$lang.lproj/InfoPlist.strings"
done

# Ad-hoc signature: Apple Silicon runs only signed code. A Developer ID signature + notarization can replace it later.
codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"

# Update package (MacAppBundle unpacks it with ditto) and disk image for the first installation.
ditto -c -k --keepParent "$app" "$out/MatPaper-macOS-${arch}.zip"

dmg_root="$work/dmg"
mkdir -p "$dmg_root"
cp -R "$app" "$dmg_root/"
ln -s /Applications "$dmg_root/Programme"
# hdiutil fails now and then with "Resource busy" on the CI runners (Spotlight, a disk image of the run before): try again a few times
for attempt in 1 2 3 4 5; do
  if hdiutil create -volname "MatPaper" -srcfolder "$dmg_root" -ov -format UDZO "$out/MatPaper-macOS-${arch}.dmg" >/dev/null; then
    break
  fi
  if [ "$attempt" = 5 ]; then
    echo "hdiutil create failed five times" >&2
    exit 1
  fi
  echo "hdiutil create failed (attempt $attempt), trying again" >&2
  sleep $((attempt * 5))
done

rm -rf "$work"
ls -l "$out"

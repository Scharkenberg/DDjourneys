#!/bin/bash
# Compiles the Live Activity (macOS with Xcode only; _ios.yml calls it): the Swift bridge as a framework and the widget
# extension that draws it. Usage:
#   build.sh compile <out>         both into <out>
#   build.sh embed <out> <app>     both into the built app, before it is signed
set -euo pipefail

SRC="$(cd "$(dirname "$0")" && pwd)"
OUT="$2"
FRAMEWORK="$OUT/DDLive.framework"
APPEX="$OUT/DDLiveWidget.appex"
MIN=17.0

swift_ios() { xcrun -sdk iphoneos swiftc -target "arm64-apple-ios$MIN" -swift-version 5 -O -parse-as-library "$@"; }

plist() { /usr/libexec/PlistBuddy -c "$2" "$1"; }

case "$1" in
compile)
	rm -rf "$FRAMEWORK" "$APPEX"
	mkdir -p "$FRAMEWORK" "$APPEX"

	swift_ios -module-name DDLive -emit-library \
		-Xlinker -install_name -Xlinker @rpath/DDLive.framework/DDLive \
		"$SRC/JourneyAttributes.swift" "$SRC/Bridge.swift" -o "$FRAMEWORK/DDLive"

	cp "$SRC/Extension.plist" "$FRAMEWORK/Info.plist"
	plist "$FRAMEWORK/Info.plist" "Set :CFBundleExecutable DDLive"
	plist "$FRAMEWORK/Info.plist" "Set :CFBundleName DDLive"
	plist "$FRAMEWORK/Info.plist" "Set :CFBundleIdentifier dev.Scharkenberg.DDjourneys.bridge"
	plist "$FRAMEWORK/Info.plist" "Set :CFBundlePackageType FMWK"
	plist "$FRAMEWORK/Info.plist" "Delete :NSExtension"

	# An extension starts in the system's own entry point, not in main.
	swift_ios -module-name DDLiveWidget -emit-executable -application-extension \
		-Xlinker -e -Xlinker _NSExtensionMain \
		"$SRC/JourneyAttributes.swift" "$SRC/JourneyWidget.swift" -o "$APPEX/DDLiveWidget"

	cp "$SRC/Extension.plist" "$APPEX/Info.plist"
	;;

embed)
	APP="$3"
	VERSION="$(plist "$APP/Info.plist" "Print :CFBundleVersion")"
	SHORT="$(plist "$APP/Info.plist" "Print :CFBundleShortVersionString")"
	mkdir -p "$APP/Frameworks" "$APP/PlugIns"

	for BUNDLE in "$FRAMEWORK" "$APPEX"; do
		plist "$BUNDLE/Info.plist" "Add :CFBundleVersion string $VERSION"
		plist "$BUNDLE/Info.plist" "Add :CFBundleShortVersionString string $SHORT"

		for KEY in DTPlatformName DTPlatformVersion DTSDKName DTSDKBuild DTPlatformBuild DTXcode DTXcodeBuild DTCompiler BuildMachineOSBuild; do
			VALUE="$(plist "$APP/Info.plist" "Print :$KEY" 2>/dev/null)" || continue
			plist "$BUNDLE/Info.plist" "Add :$KEY string $VALUE"
		done
	done

	cp -R "$FRAMEWORK" "$APP/Frameworks/"
	cp -R "$APPEX" "$APP/PlugIns/"
	codesign --force --sign - "$APP/Frameworks/DDLive.framework"
	codesign --force --sign - "$APP/PlugIns/DDLiveWidget.appex"
	;;

*)
	echo "compile or embed" >&2
	exit 2
	;;
esac

#!/bin/bash
# Compiles the Swift part (macOS with Xcode only; _ios.yml calls it): the bridge to the Live Activity as a framework, and the
# extension that draws it and the Home and Lock Screen widgets. Usage:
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
	plist "$FRAMEWORK/Info.plist" "Delete :NSWidgetWantsLocation"

	SOURCES=("$SRC/JourneyAttributes.swift" "$SRC/JourneyWidget.swift" "$SRC"/Widgets/*.swift)
	echo '["AppIntent", "EntityQuery", "AppEntity", "TransientEntity", "AppEnum", "AppShortcutProviding", "AppShortcutsProvider", "AnyResolverProviding", "AppIntentsPackage", "DynamicOptionsProvider", "_IntentValueRepresentable", "_AssistantIntentsProvider", "_GenerativeFunctionExtractable", "IntentValueQuery", "Resolver", "AppExtension", "ExtensionPointDefining"]' > "$OUT/protocols.json"

	VALUES="$OUT/DDLiveWidget.swiftconstvalues"
	echo "{\"\": {\"const-values\": \"$VALUES\"}}" > "$OUT/outputs.json"

	# An extension starts in the system's own entry point, not in main.
	extension() {
		swift_ios -module-name DDLiveWidget -emit-executable -application-extension \
			-Xlinker -e -Xlinker _NSExtensionMain \
			-wmo -Xfrontend -const-gather-protocols-file -Xfrontend "$OUT/protocols.json" \
			"$@" "${SOURCES[@]}" -o "$APPEX/DDLiveWidget"
	}

	# The driver has to know of the values: handed to the compiler alone (-Xfrontend) the path gave no file, and no error.
	extension -emit-const-values-path "$VALUES"

	if [ ! -s "$VALUES" ]; then
		echo "no constant values with a path, once more with an output file map"
		extension -emit-const-values -output-file-map "$OUT/outputs.json"
	fi

	if [ ! -s "$VALUES" ]; then
		extension -emit-const-values-path "$VALUES" -driver-print-jobs
		ls -la "$OUT"
		echo "error: the compiler wrote no constant values" >&2
		exit 1
	fi

	cp "$SRC/Extension.plist" "$APPEX/Info.plist"

	for WORDS in "$SRC"/Widgets/Strings/*.strings; do
		plutil -lint "$WORDS"
		mkdir -p "$APPEX/$(basename "$WORDS" .strings).lproj"
		cp "$WORDS" "$APPEX/$(basename "$WORDS" .strings).lproj/Localizable.strings"
	done

	# What Xcode does for App Intents: without this description iOS does not know the widgets' settings, and they stay empty.
	printf '%s\n' "${SOURCES[@]}" > "$OUT/sources.txt"
	echo "$VALUES" > "$OUT/constvalues.txt"

	xcrun appintentsmetadataprocessor \
		--toolchain-dir "$(xcode-select -p)/Toolchains/XcodeDefault.xctoolchain" \
		--sdk-root "$(xcrun -sdk iphoneos --show-sdk-path)" \
		--xcode-version "$(xcodebuild -version | awk '/Build version/ { print $3 }')" \
		--platform-family iOS --deployment-target "$MIN" --target-triple "arm64-apple-ios$MIN" \
		--module-name DDLiveWidget --bundle-identifier dev.Scharkenberg.DDjourneys.live \
		--binary-file "$APPEX/DDLiveWidget" --output "$APPEX" \
		--source-file-list "$OUT/sources.txt" --swift-const-vals-list "$OUT/constvalues.txt" \
		--compile-time-extraction

	# It ends well without having found anything, too.
	for INTENT in DeparturesSettings RouteSettings NearbySettings NearbyStopsSettings RefreshIntent; do
		grep -q "$INTENT" "$APPEX/Metadata.appintents/extract.actionsdata" || { echo "error: no App Intents metadata for $INTENT" >&2; exit 1; }
	done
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

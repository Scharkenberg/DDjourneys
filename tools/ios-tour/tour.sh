#!/bin/bash
# Takes one simulator through the app (macOS with Xcode only; ios-simulators.yml calls it once per device). The app walks by
# itself (Tour.cs) and asks for a picture or another look through a file. Usage:
#   tour.sh <app> <out> <name> <device type, as Xcode calls it> <longest side of the pictures in the log> <pass>...
# Pictures, the app's log and crash reports go to <out>/<name>; small pictures also to the log of the run ("@@img" lines), for
# whoever cannot download artifacts.
set -uo pipefail

APP="$1" NAME="$3" SIDE="$5"
OUT="$2/$3"
TYPE="$(xcrun simctl list devicetypes | grep -F "$4 (" | head -1 | grep -oE 'com\.apple\.[^)]+')"
shift 5
ID=dev.Scharkenberg.DDjourneys
LIMIT=1200
ASKED=
mkdir -p "$OUT"

# Nothing may hold the runner: every command has a time limit (macOS has no timeout).
within() { perl -e 'alarm shift; exec @ARGV' "$@"; }

DEVICE="$(within 60 xcrun simctl create "$NAME" "$TYPE")" || { echo "::warning::$NAME: no such simulator"; exit 0; }

within 420 xcrun simctl bootstatus "$DEVICE" -b > /dev/null || echo "::warning::$NAME: slow to boot"
within 300 xcrun simctl install "$DEVICE" "$APP"
within 90 xcrun simctl privacy "$DEVICE" grant location "$ID" || within 90 xcrun simctl privacy "$DEVICE" grant location "$ID"
within 90 xcrun simctl location "$DEVICE" set 51.0504,13.7373

# Defaults given at the start win over stored ones: German, the log on.
STARTED="$(SIMCTL_CHILD_TOUR="$*" within 240 xcrun simctl launch "$DEVICE" "$ID" -AppleLanguages "(de)" -AppleLocale de_DE -developerOptions True -logToFile True)"
echo "$NAME: $STARTED"
APP_PID="${STARTED##*: }"
DATA="$(within 90 xcrun simctl get_app_container "$DEVICE" "$ID" data)"
ASK="$DATA/Library/Caches/tour-ask"
END=$((SECONDS + LIMIT))

while true; do
	if [ $SECONDS -gt $END ]; then echo "::warning::$NAME: stopped after $LIMIT s"; break; fi
	if [ -z "$ASKED" ] && [ $SECONDS -gt $((END - LIMIT + 300)) ]; then echo "::error::$NAME: the walk has not begun"; break; fi

	if [ ! -f "$ASK" ]; then
		kill -0 "$APP_PID" 2> /dev/null || { echo "::error::$NAME: the app has ended"; break; }
		sleep 0.1
		continue
	fi

	ASKED=1
	read -r WHAT FIRST SECOND < "$ASK" || true

	case "$WHAT" in
	shot)
		# A device with two screens wants to be told which: 1 is the one that is on, the closed one of the Duo.
		within 30 xcrun simctl io "$DEVICE" screenshot --type=png "$OUT/$FIRST.png" > /dev/null 2>&1 \
			|| within 30 xcrun simctl io "$DEVICE" screenshot --type=png --display=1 "$OUT/$FIRST.png" > /dev/null

		# The screen is always taken upright.
		if [ "$SECOND" = 1 ] && [ "$(sips -g pixelWidth "$OUT/$FIRST.png" | awk '/pixelWidth/ { print $2 }')" -lt "$(sips -g pixelHeight "$OUT/$FIRST.png" | awk '/pixelHeight/ { print $2 }')" ]; then
			sips -r 270 "$OUT/$FIRST.png" > /dev/null
		fi
		;;
	ui) within 30 xcrun simctl ui "$DEVICE" "$FIRST" "$SECOND" ;;
	esac

	rm -f "$ASK"
	[ "$WHAT" = end ] && break
done

cp "$DATA/Library/diagnostics.log" "$DATA/Library/crash.txt" "$OUT/" 2> /dev/null
find "$HOME/Library/Logs/DiagnosticReports" -name 'DDjourneys*' -newer "$APP" -exec mv {} "$OUT/" \; 2> /dev/null
within 60 xcrun simctl shutdown "$DEVICE"
within 60 xcrun simctl delete "$DEVICE"

echo "::group::$NAME"
grep -h -E "\[Tour\]|failed|\[UI\]|\[Start\]|\[Perf\]|\[Panes\]" "$OUT/diagnostics.log" | cut -c1-400
head -c 6000 "$OUT/crash.txt" 2> /dev/null

for PICTURE in "$OUT"/*.png; do
	[ -f "$PICTURE" ] || continue
	JPEG="${PICTURE%.png}.jpg"
	sips -s format jpeg -s formatOptions 40 -Z "$SIDE" "$PICTURE" --out "$JPEG" > /dev/null
	echo "@@img $NAME/$(basename "$JPEG")"
	base64 -i "$JPEG" | fold -w 8000
	echo
	echo "@@end"
	rm "$JPEG"
done

echo "::endgroup::"
exit 0

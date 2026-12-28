#!/usr/bin/env bash
# The number of this build, for the three platform workflows: APP_VERSION (0.9.1, from the app project) and BUILD_NUMBER, the
# commits since the one that set this version, that one included. It grows with every commit and starts again at 1 with
# the next version, so it needs no counter to keep and stays small. Needs the history of main (fetch-depth: 0).
# (Never plain VERSION: MSBuild reads the environment, and that would be every project's $(Version).)
set -euo pipefail

APP_VERSION=$(sed -n 's:.*<ApplicationDisplayVersion>\(.*\)</.*:\1:p' "$APP_PROJECT")
[[ $APP_VERSION =~ ^[0-9]+\.[0-9]{1,2}\.[0-9]{1,2}$ ]] || { echo "::error::'$APP_VERSION' is no version like 0.9.1"; exit 1; }

# -S: the commits that wrote this very version into the file or took it out; the first one counts, so a version that
# was changed and changed back goes on where it was.
START=$(git log --format=%H -S"<ApplicationDisplayVersion>$APP_VERSION<" -- "$APP_PROJECT" | tail -1)
[[ -n $START ]] || { echo "::error::No commit sets version $APP_VERSION"; exit 1; }
BUILD_NUMBER=$(( $(git rev-list --count "$START..HEAD") + 1 ))

# Android's number has four digits for the build, Windows' stops at 65535.
(( BUILD_NUMBER <= 9999 )) || { echo "::error::Build $BUILD_NUMBER of $APP_VERSION: more than 9999, raise the version"; exit 1; }

echo "Version $APP_VERSION, build $BUILD_NUMBER (counted from ${START:0:7})"
printf 'APP_VERSION=%s\nBUILD_NUMBER=%s\n' "$APP_VERSION" "$BUILD_NUMBER" >> "$GITHUB_ENV"

---
paths:
  - ".github/**"
  - "**/*.csproj"
  - "global.json"
  - "tools/**"
---
# Workflows, versions, building in the cloud

## Workflows
- `_android.yml`, `_windows.yml`, `_ios.yml` are the reusable builds; one small file per platform, architecture and configuration calls them; `main.yml` runs all, `mostcommon.yml` the two everyday ones, `tests.yml` the tests. All are started by hand only.
- **Only the owner starts them.** Exception: the iOS workflow may be started by the assistant, sparingly, after a big batch, and not while he has said no builds. List its newest runs first: never start one while another is queued or running (a second start once cancelled his build).
- `xcode-27` runners are scarce; a job nobody takes fails after 15 minutes.
- `ios-simulators.yml` shows the app in the simulators, a picture of every page: the app walks by itself (`tools/ios-tour/Tour.cs`, only with `-p:Tour=true`). No Xcode UI test there: one hung the runner twice. Small pictures stand in the log (`@@img`), because the cloud container cannot download artifacts.
- Publish passes `-f <tfm>` together with the narrowed `-p:TargetFrameworks`.
- **Build numbers** (`build-number.sh`): commits on `main` since the current `ApplicationDisplayVersion` was set, same on every platform, never committed, at most 9999. So the history of `main` is never rewritten. Local builds keep the project's own numbers.
- Android signs with a keystore from the repository's secrets, else with a throw-away debug key. Windows signs with a certificate from there (how to make it: `_windows.yml`), else not at all. Its subject equals the manifest's `Publisher`: another publisher is another app to Windows, and the installed one's data is lost.
- Actions are pinned by commit, the version in a comment: change both. No package lock file: the builds restore one target framework each, which a lock file of the whole project does not match; the versions in the project are exact.

## Versions
- The .NET SDK is `DOTNET_VERSION` in four workflow files, MAUI is `MauiVersion` in the project (not the workload). `WORKLOAD_SET` is the same in the three builds and moves with the SDK, on iOS together with `XCODE`; the set in the form the SDK command wants (`11.0.101.1`).
- Newest version of every package, prereleases included unless older than the newest stable, through the smallest set of transitive pins (recompute it when a direct package moves). `Microsoft.Windows.AI.MachineLearning` is an exact range: read `_WindowsAppSDKMLExpectedAIMLPackageVersion` when WindowsAppSDK moves. Leaflet stays 1.9.4 (2.x is a beta).
- No template styles or images, no toolkit beyond CommunityToolkit.Maui.

## Core in the cloud container
`builds.dotnet.microsoft.com` is blocked, Microsoft's packages are not: `dotnet-sdk-11.0` with runtime, host, hostfxr and packs from `packages.microsoft.com/debian/13/prod`, unpacked with `dpkg -x`; set `DOTNET_ROOT`. The VVO, OpenStreetMap, OpenFreeMap, CARTO and TLMS hosts are blocked as well: live answers come from the owner's PC.

**The app's C# and XAML can be checked there too, for all three platforms** (no Java, Swift, manifests or packages): a throwaway project outside the repository per target framework, `MSBuildEnableWorkloadResolver=false`, the packages of the app's own project, and the platform from NuGet (`Microsoft.iOS.Ref.net11.0_27.2`, `Microsoft.Android.Ref.37.1`, EnableWindowsTargeting). Without the workload it needs an SdkSupportedTargetPlatformIdentifier item and MAUI's global usings by hand, a stub for the bound `DdNativeMap`, and on Windows empty MarkupCompilePass1 and 2 targets. Use it instead of a compile check on the owner's PC.

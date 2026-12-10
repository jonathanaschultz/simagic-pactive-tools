# Building PActiveSimHub

The plugin is one .NET Framework 4.8 class library, `PActiveSimHub.dll`. You don't need Visual Studio: the .NET SDK
builds it from the command line.

## What you need

| Requirement | Why | How to get it |
|---|---|---|
| Windows 10 or 11 | SimHub and the plugin are Windows-only | |
| **SimHub**, installed | The plugin compiles against SimHub's own DLLs (`SimHub.Plugins.dll`, `BA63Driver.dll`, `HidSharp.dll`, ...). They are read from your SimHub folder and are never copied into this repo or the build output. | [simhubdash.com](https://www.simhubdash.com/) |
| **.NET SDK 8.0 or later** | Compiler and build tool (`dotnet`) | `winget install Microsoft.DotNet.SDK.8`, or the installer from [dot.net](https://dotnet.microsoft.com/download) |
| Git | To clone the repo | `winget install Git.Git` |
| Internet access on first build | `dotnet` downloads the NuGet package `Microsoft.NETFramework.ReferenceAssemblies`, which provides the .NET Framework 4.8 reference assemblies, so no targeting pack has to be installed | |

The .NET Framework 4.8 **runtime** that SimHub itself runs on is already part of Windows 10 (1903+) and 11.

Check the SDK with:

```powershell
dotnet --list-sdks
```

## Build

From the repository root:

```powershell
dotnet build src\PActiveSimHub -c Release
```

The DLL lands in `src\PActiveSimHub\bin\Release\net48\PActiveSimHub.dll`.

Options:

- **SimHub somewhere else:** `dotnet build src\PActiveSimHub -c Release -p:SimHubDir="D:\Games\SimHub"`.
  The default is `C:\Program Files (x86)\SimHub`. If SimHub is not found the build stops with a message saying so.
- **Version stamp:** `-p:Version=1.2.3` (the default is `0.0.0-dev`). Release builds set it from the git tag.

## Test (no pedal needed)

`tests\test_plugin.ps1` loads the built DLL next to SimHub's DLLs and checks the per-pedal settings (defaults, the
Enabled checkbox, saving and loading) and the exact bytes of the effect frames. It must run in **Windows PowerShell 5.1**
(`powershell.exe`, which runs on .NET Framework), not PowerShell 7 (`pwsh`):

```powershell
powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File tests\test_plugin.ps1
```

Add `-SimHubDir "D:\Games\SimHub"` if SimHub is elsewhere. It prints `PASS`/`FAIL` per check and exits non-zero on
any failure.

## Install your build

1. Exit SimHub from its tray icon (right-click, Exit). Don't kill it in Task Manager: SimHub saves device settings when it
   exits, and a killed SimHub loses changes made since its last save.
2. Copy `PActiveSimHub.dll` into the SimHub folder. Program Files needs administrator rights, so use an elevated
   prompt or Explorer's permission dialog.
3. Start SimHub. The SimHub log (`Logs\SimHub.txt` in the SimHub folder) shows the plugin's lines prefixed `[P-Active]`.

## Contributing a change

1. Fork the repository and work on a branch.
2. Build and run the tests above. All checks must pass.
3. If your change affects what the pedal does, install your build in SimHub and try it. In the pull request, say what
   you tested: SimHub, SimPro Manager and pedal firmware versions, which pedals are P-Active, the game, and what you
   felt. Include the `[P-Active]` lines from SimHub's log if they are relevant.
4. Pull requests are not built automatically, so paste the test output (ending in `all passed`) into the pull request.

Things to keep stable:

- Don't rename the assembly (`PActiveSimHub`), the settings classes (`PActiveHapticSettings`, `PActivePedalSettings`)
  or the device's `DeviceTypeID`. SimHub stores each user's device settings under these names, so changing them resets
  or breaks existing setups.
- Never commit SimHub's DLLs or other files from a SimHub install; the build only references them in place.
- If you learn something new about the protocol, update [docs/protocol.md](docs/protocol.md) (or
  [docs/simpro.md](docs/simpro.md)) and tag the claim with its evidence, as those documents do.
- Changes under `.github/workflows/` get extra review.

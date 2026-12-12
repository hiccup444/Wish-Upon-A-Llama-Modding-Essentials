# Wish Upon A Llama - Modding Essentials

Modding Essentials adds a Mods button to the main menu and pause screen. You can check which BepInEx plugins loaded, change their settings and rebind hotkeys. If a mod fails to load, check Mods > Issues for missing dependencies and startup errors.

## Installation

Choose one download from [Releases](https://github.com/hiccup444/Wish-Upon-A-Llama-Modding-Essentials/releases).

- **Full package** includes BepInEx 5.4.23.6 for Windows x64. Use this if you're new to modding.
- **Plugin Only** includes the settings manager and startup patcher. Use this if you already have BepInEx 5.4.23.6.

Close the game and extract the ZIP beside `Wish Upon A Llama.exe`. Neither download replaces your BepInEx.cfg.

## Build from source

Install BepInEx 5.4.23.6 in the game folder first. Open PowerShell in the repository folder and run the following command, adjusting the path if your Steam library is somewhere else.

```powershell
.\Build.ps1 -Game "C:\Program Files (x86)\Steam\steamapps\common\Wish Upon A Llama"
```

The script uses the Windows .NET Framework C# compiler and references the assemblies in your game folder. Close the game and copy both DLLs into place.

| File | Destination |
| --- | --- |
| Essentials.dll | BepInEx\plugins\ModdingEssentials |
| Essentials.Startup.dll | BepInEx\patchers |

The patcher collects startup errors before the menu loads and preserves float and double precision when BepInEx saves settings.

## License

Modding Essentials is available under the [MIT license](LICENSE). The full package includes the licenses for BepInEx and its dependencies in `BepInEx\licenses`.

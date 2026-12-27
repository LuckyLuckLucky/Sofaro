<p align="center"><img src="docs/release/pictures/hero.jpg" alt="The page of a game, with its case, its story and how long it takes" width="100%"></p>

<h1 align="center">Sofaro</h1>

<p align="center"><b>Your games, old and new, from the sofa.</b><br>
Turn on a controller, open Sofaro, pick a game, play. Close it, and you are back exactly where you left off.</p>

<p align="center"><a href="https://github.com/LuckyLuckLucky/Sofaro/releases/latest"><b>Download for Windows 11</b></a><br>
One ZIP. Free and open source. No account, no advertising.</p>

## Get started

1. **Download** the ZIP and unpack it into a folder of your own.
2. **Start `Sofaro.exe`.** Windows warns you, because the program is not signed: "More info", then "Run anyway".
3. **Pick up your controller.** A few questions, and your games are there.

## Everything at a glance

| | |
|---|---|
| **One library** | Steam, Epic Games, GOG, the Xbox app and your own folders, found by themselves |
| **Old consoles** | More than 50 systems, from the Atari 2600 to the Switch. A game in the wrong folder still finds its console |
| **Ports** | Recompiled games have a place of their own, and Sofaro says when a newer version is out |
| **Games you can almost touch** | Every game in its own case or cartridge, every console as a 3D model, all made for Sofaro |
| **A page for every game** | Story, trailer, manual, your hours, how long it takes, and your achievements |
| **A menu over the game** | One shortcut on the controller for a screenshot, the volume, a backup of your save or to quit. The game waits where that is safe (online games with anti-cheat go on) |
| **Saves looked after** | After a game whose saves Sofaro knows: a checked backup, an older save two presses away, and a second copy in your cloud folder if you like |
| **Emulators without the fuss** | Sofaro says what is missing, loads it from its makers and sets up picture, controller and language. All of it can be taken back |
| **Achievements** | From Steam, from RetroAchievements, and from games without a launcher |
| **For everybody at home** | Profiles with their own favourites and hours, and an age limit for children |

<p align="center"><img src="docs/release/pictures/console.jpg" width="49%" alt="The Game Boy Advance on the stage, with one of its games on the screen"> <img src="docs/release/pictures/pc.jpg" width="49%" alt="The PC games in the main menu"></p>
<p align="center"><img src="docs/release/pictures/cartridge.jpg" width="49%" alt="A game of the Super Nintendo as a cartridge"> <img src="docs/release/pictures/shelf.jpg" width="49%" alt="A shelf with cartridges of the Nintendo 64"></p>

**And the small things:** search over all games · lists by genre, favourites and your own · play time by week, month and year · music, also your own · seven start animations · trailers while you browse · the look of an old television · smaller files for old games, compared byte by byte · unpacking .rar and .7z · resolution, HDR and sound for a single game · Netflix, YouTube and other web apps · three text sizes, high contrast, reduced motion.

## Why not just Steam?

**Because not all of your games are on Steam.** Big Picture is there, in Steam's own words, "so you can enjoy your Steam games from the comfort of your couch", and it does that very well. Sofaro is for everything else as well: the game from Epic, the one without a launcher, the port, and the cartridge from your childhood, side by side and with one way to start, pause, save and quit.

**You do not have to choose.** Sofaro starts your Steam games through Steam, so whatever Steam does for them stays.

| You want | Sofaro |
|---|---|
| Steam, Epic, GOG, Xbox and old consoles in one place | One library, one controller, one look |
| Old games without an evening of settings | It says what each console lacks and sets the emulator up |
| Not to lose a save | It backs up games outside of Steam's cloud too, wherever it knows the folder |
| To try things without fear | Whatever Sofaro changes in an emulator or a file, there is a way back |
| Your peace | No account, no shop, no advertising. It works without the internet |

**When something else fits you better:**

- **[Steam Big Picture](https://store.steampowered.com/bigpicture):** all your games are on Steam, or you want its shop, friends and streaming.
- **[Playnite](https://playnite.link/):** you want more stores, plugins and full control over the look.
- **[ES-DE](https://es-de.org/):** you play old games only, on Linux, macOS or Android too. It knows over 150 systems.

## Good to know

| | |
|---|---|
| Needs | Windows 11, 64 bit, a graphics card with Vulkan or OpenGL |
| Not tried yet | Windows 10, and any PC but the one it was made on. Games of Epic Games, GOG and Xbox are found by the notes of their launchers, but no real one was at hand. Switching mods on and off was never tried with a real mod. Tell us how it goes |
| Emulators | Set up and played with RetroArch, Dolphin, melonDS, mGBA, Azahar and Cemu. Others are known, but were not tried as thoroughly |
| Saves | Sofaro backs up what it knows. The page of a game says when its last backup was |
| Your own keys | More covers and online achievements come with free keys of your own, from IGDB, SteamGridDB, RetroAchievements or Steam. Windows keeps them |
| What leaves your PC | Only what you allow: which games to look up. The settings say who sees what |
| Languages | English for now |
| Later | An installer, Linux |

Sofaro never brings games, BIOS files, firmware or keys along, and never says where to get them. You use your own.

## Something does not work?

*Settings, About, Report* makes a text file. You read it first, and Sofaro sends nothing by itself. [Open an issue](https://github.com/LuckyLuckLucky/Sofaro/issues/new/choose) and attach it.

## Build it yourself

You need Windows, the [.NET 10 SDK](https://dotnet.microsoft.com/download) and [Godot 4.8 with .NET](https://godotengine.org/download/archive/4.8-stable/) with its export templates.

```
dotnet build Sofaro.sln
mkdir build
godot --headless --path src/Sofaro.Shell --import
godot --headless --path src/Sofaro.Shell --export-release "Windows Desktop" ../../build/Sofaro.exe
```

Sofaro then lies in the folder `build`. Godot has to be on the path, or write its whole path in place of `godot`.

## Licence

Sofaro is free software under the [GNU General Public License 3.0](LICENSE): you may use it, change it and share it, and whoever shares a changed Sofaro shares its source too.

## Thanks

Sofaro stands on the work of many others: Godot, .NET, rcheevos, the rules of Playnite, the pictures of the libretro collection, IGDB, SteamGridDB and RetroAchievements. All their licences ship with the program, and [CREDITS](CREDITS.md) names everyone.

The names and covers of games and consoles belong to their owners. Sofaro has nothing to do with them.

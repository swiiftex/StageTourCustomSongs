# Stage Tour Custom Songs

A [MelonLoader](https://github.com/LavaGang/MelonLoader) mod that adds your own custom songs to **Stage Tour**'s music library. These are the song folders used by Clone Hero and YARG: a `song.ini` plus a `notes.mid` or `notes.chart`.

**Offline play only.** Custom songs are hidden in online rooms. Nothing about them is sent online.

This is an unofficial fan project. It is not made by, or affiliated with, RedOctane Games. It contains no game files, and it doesn't unpack or change the game's own songs.

## Install

1. Download `StageTourCustomSongsSetup.exe` from the [latest release](../../releases/latest) and run it. Windows asks for administrator rights, because Steam's default library is under Program Files. Windows may also warn about an unknown publisher, because the setup program isn't signed.
2. The setup program finds Stage Tour in your Steam libraries. If it doesn't, choose the folder that contains `StageTour.exe`.
3. Add one or more song folders. Every song inside them is added, however deeply it's nested.
4. Click **Install**. If MelonLoader isn't installed yet, the setup program downloads MelonLoader 0.7.3 (about 20 MB) from its official GitHub release and checks the file against the published checksum before installing it.
5. Start Stage Tour from Steam.

The first start with MelonLoader takes a minute or two while it sets itself up. The first song search converts every song, which can take several minutes for a large library. A box in the bottom-right corner shows its progress. Later starts only convert songs that are new or changed.

Run the setup program again to change your song folders or to update the mod. **Uninstall** removes the mod and can also remove its settings and song cache. MelonLoader stays installed, since other mods may use it.

### Manual install

Install [MelonLoader 0.7.3](https://github.com/LavaGang/MelonLoader/releases/tag/v0.7.3) into Stage Tour and start the game once. Then put `StageTourCustomSongs.dll` (in `StageTourCustomSongs.zip` on the release page) into the game's `Mods` folder. On the next start the mod creates `UserData\StageTourCustomSongs.ini`. Add one `SongFolder=` line per folder to it.

## What it does

- **Guitar, bass and rhythm** parts become the game's lead and rhythm guitar.
- **Drums** are converted to pro drums: kick, Expert+ double kick, cymbals and toms, accents, ghost notes, flams, star power, solos, fills, rolls and trills.
  - A 4-lane chart without cymbal markings plays as all toms.
  - On a **5-lane** chart: red stays red, yellow becomes the yellow cymbal, blue the blue tom, orange the green cymbal, and green the green tom. When orange and green are hit together, the green tom moves to blue, or orange moves to yellow if blue is taken.
  - Each song is playable on both drums and pro drums. On plain drums, the game turns cymbals into toms itself.
- **Difficulty ratings** for each part are worked out with the game's own maths.
- **Lighting**: charts with venue lighting cues drive the venue's lights.
- **Audio**: `.ogg`, `.mp3`, `.wav`, `.flac`, `.opus` and `.m4a` stems. Opus is decoded with the copy of libopus that comes with the game, and `.m4a` with Windows' own decoder, so nothing extra is installed.
- **Album art** from `album.png` or `album.jpg`.
- **Sort menu**: two switches at the bottom of the music library's sort and filter menu.
  - **Official songs only** hides custom songs.
  - **Playable by all players** shows only songs that have a part for every player's chosen instrument.
- **Search bar** above the song list. Press **Ctrl+F** or **F3**, or click the bar, and type part of a song title or artist; the list narrows as you type. **Enter** keeps the results, **Escape** clears the search. While you type, the keyboard doesn't move the menus.
- **Skip sections**: in the song list, hold **orange** and press up or down to jump to the previous or next section (letter, artist, genre and so on, depending on the sort). A quick tap of orange still switches to the next instrument, when you let go.

Vocals aren't supported yet. Songs the mod can't use are listed with a reason in `MelonLoader\Latest.log`.

## Settings

`UserData\StageTourCustomSongs.ini` in the game folder:

| Setting | Meaning |
|---|---|
| `SongFolder=` | A folder to search for songs. Repeat the line for more folders. |
| `OfficialSongsOnly=` | `true` to hide custom songs. Also set from the sort menu. |
| `PlayableByEveryoneOnly=` | `true` to show only songs every player can play. Also set from the sort menu. |

The scan results are kept in `UserData\StageTourCustomSongs.cache`. Deleting that file makes the next start convert everything again.

## Building

You need the .NET SDK (8 or newer) and Stage Tour with MelonLoader 0.7.3, started once so that MelonLoader has generated `MelonLoader\Il2CppAssemblies`. The mod builds against those generated files, which aren't redistributable. That is why releases are built locally rather than by GitHub Actions.

```powershell
.\build-release.ps1
```

This builds the mod, runs the tests and builds the setup program with the mod inside it. The output goes to `dist\`. If Stage Tour isn't in Steam's default library, pass `-GameDir "D:\SteamLibrary\steamapps\common\STAGE TOUR"`.

The tests cover the chart conversion and don't need the game. A few optional tests run against a real song library: set `STAGETOUR_TEST_SONGS` to its folder to include them.

## Licence

MIT. See [LICENSE](LICENSE).

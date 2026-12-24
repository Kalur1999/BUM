# BUM

BetterUnturnedMaps. Co-op for the Unturned map editor, plus a bunch of editor tools.

![Two people editing the same map](docs/coop.png)

Terrain, objects, foliage, roads, spawns, volumes and lighting all sync while you work. It goes through Steam so there's no port forwarding. No player limit unless the host sets one.

[Download](../../releases/latest) | [Guide](docs/GUIDE.md) | [Report a bug](../../issues)

## Installing

**Get `BetterUnturnedMaps-x.x.x.zip` from [Releases](../../releases/latest).** Don't use the green Code > Download ZIP button. That's only the source code, there's no .dll in it and the game won't load it. Same goes for the "Source code" files under a release.

Drop the `BetterUnturnedMaps` folder from the zip into `Unturned/Modules`, then launch with `Start Unturned (no BattlEye).bat` from inside that folder. Steam has to be open.

BattlEye doesn't let modules load, which is why the normal Play button won't work. Use Play again when you want to go on servers.

If there's a toolbar at the bottom of the main menu, it worked.

## Co-op

Everyone needs the mod, same version.

Host opens a map in the editor and goes Co-op > Start hosting, then invites people or gives them the join code. Everyone else joins from the Co-op window in the main menu. The map gets sent over automatically.

Guests are view-only at first. The host has to press Edit next to their name.

**Big maps take a while to send.** Around 5 MB/s is the fastest we've seen and it depends on the host's upload. You can skip most of it: get the map folder from the host some other way (Drive, Discord, whatever), put it in your `Unturned/Maps` with the same name and then join. It checks your copy against the host's and only downloads what's different.

## Other stuff in it

- object, barricade and foliage browser with pictures (`T` with the foliage brush open)
- typing in exact position / rotation / scale
- copy paste, works between maps too (`Shift+C`, `Shift+V`, `R` to rotate)
- copying a piece of terrain with everything on it
- box selecting spawns and moving them to another table
- undo for whole groups
- search, camera bookmarks, auto backups
- faster foliage bake and chart render
- Russian translation

The Tools button has the rest:

- your own foliage collections (pick trees, rocks and grass, set how common each is, paint)
- replacing every copy of an object, tree or grass with another one
- playing the map from where your camera is, then going back to the editor
- move arrows, undo and copy paste for roads
- random terrain with erosion, PNG and RAW16 heightmaps, painting only between two heights
- a city generator that lays out road pieces and buildings
- editing `Config.json` and filling spawn tables from pictures
- 2x and 4x map pictures, camera effects, object lists for Excel
- how much of each Workshop mod the map really uses
- your own hotkeys

`F8` hides the whole thing and `Ctrl+Space` searches every command. The rest is in the [guide](docs/GUIDE.md).

![Browse window](docs/browse.png)

![Collections and the Tools window](docs/tools.png)

## Problems

**Toolbar isn't there:** you launched from Steam, use the .bat. Still nothing? Check that `Unturned/Modules/BetterUnturnedMaps/BetterUnturnedMaps.dll` exists. If it doesn't, you downloaded the source code instead of the [release](../../releases/latest).

**Game closes instantly:** Steam isn't running.

**Friend's objects are missing:** you don't have the Workshop items. Assets > Download all.

**Maps don't match:** there are resync buttons in the Co-op window under "Something looks wrong?"

Anything else, open an issue with `Unturned/Logs/Client.log`. It can have names and Steam IDs in it so look through it before uploading.

## License

Free to use, including for maps you sell. Don't publish your own edited version, send a pull request instead ([how to build](CONTRIBUTING.md)). Full text in [LICENSE](LICENSE).

Not affiliated with Smartly Dressed Games.

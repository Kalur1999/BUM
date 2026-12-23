# BUM

BetterUnturnedMaps. Co-op for the Unturned map editor, plus a bunch of editor tools.

![Two people editing the same map](docs/coop.png)

Terrain, objects, foliage, roads, spawns, volumes and lighting all sync while you work. It goes through Steam so there's no port forwarding. No player limit unless the host sets one.

[Download](../../releases) | [Guide](docs/GUIDE.md) | [Report a bug](../../issues)

## Installing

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

`F8` hides the whole thing. The rest is in the [guide](docs/GUIDE.md).

![Browse window](docs/browse.png)

![Lighting window](docs/light.png)

## Problems

**Toolbar isn't there:** you launched from Steam, use the .bat.

**Game closes instantly:** Steam isn't running.

**Friend's objects are missing:** you don't have the Workshop items. Assets > Download all.

**Maps don't match:** there are resync buttons in the Co-op window under "Something looks wrong?"

Anything else, open an issue with `Unturned/Logs/Client.log`. It can have names and Steam IDs in it so look through it before uploading.

## License

Free to use, including for maps you sell. Don't publish your own edited version, send a pull request instead ([how to build](CONTRIBUTING.md)). Full text in [LICENSE](LICENSE).

Not affiliated with Smartly Dressed Games.

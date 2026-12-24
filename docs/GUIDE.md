# Guide

Install steps are in the [README](../README.md). This page explains every window.

- [Opening the tools](#opening-the-tools)
- [Co-op](#co-op)
- [Browse](#browse)
- [Transform](#transform)
- [Clipboard](#clipboard)
- [Terrain](#terrain)
- [Spawns](#spawns)
- [Lighting](#lighting)
- [Search](#search)
- [Assets](#assets)
- [Bookmarks, backups and stats](#bookmarks-backups-and-stats)
- [Tools](#tools)
- [Undo](#undo)
- [Where files are saved](#where-files-are-saved)

## Opening the tools

There are two styles. Pick one under **Style** in **Help**.

- **Unturned** (default): the tools sit in the game's own editor tabs, in the row under Unturned's buttons. Click a tool to open it and its name to move it to the other side. One tool is open at a time. It uses the colours and theme from your game options. In the main menu, use **Workshop > Editor > Edit together (BUM)**.

  | Tab | Our tools |
  |---|---|
  | Terrain | Terrain stamp, Random land, Collections |
  | Environment | Lighting details, Road arrows, Map settings |
  | Spawns | Spawn tool, Spawn tables |
  | Level | Browse, Transform, Clipboard & Prefabs, Replace, Highlight, Search, City, Show and select |
  | BUM | Co-op, chat, playing from here, assets, stats, backups and the rest |

- **BUM**: separate green windows with a toolbar at the bottom, in the editor and the main menu. Drag a window by its title and resize it from the bottom right corner. You can keep several open and drag the toolbar anywhere; **Help** has a button that puts it back.

F8 hides everything. Ctrl+Space opens a search with every tool, editor tab and command in it. Hold the right mouse button to fly, like in the vanilla editor.

You can switch between English and Russian in **Help**.

## Co-op

### Hosting

Open the map, click **Co-op** and choose your settings:

| Setting | What it does |
|---|---|
| Steam friends can join | Friends connect through Steam, with no open ports |
| LAN / direct IP | Also lets people join by IP address (port 27600 unless you change it) |
| Password | Optional |
| New guests can | **View** (the default) or **Edit** |
| Most people, with you | 4, 8, 16 or no limit |

Then press **Start hosting**. Your map is saved and sent every time somebody joins.

While you host, each person has a **View / Edit** switch. **Go to** flies to them, and **Kick** is behind the **...** button. **Save for everyone** saves the map on every PC.

The host refuses edits from people who are set to View, even if they changed their game files.

### Joining

Pick a friend from the list, paste a join code, accept a Steam invite, or type an IP address.

Save your own work first. Joining closes the map you have open, and unsaved changes are lost.

If you already have the map, only the parts that differ are downloaded. Files that get replaced are moved to `BetterUnturnedMaps/Backups/join`, which keeps the last three. The map stays in your `Maps` folder and you can edit it later on your own.

### What syncs

Objects, barricades, volumes, nodes, terrain, foliage, trees, roads, spawns, spawn tables and lighting all update live.

Foliage collections do too.

Navigation and the level's config files don't. Do those on the host, then have everyone rejoin.

If two people change the same thing at the same moment, the last change wins. If your map looks wrong, use the buttons under **Something looks wrong?** to get that part from the host again.

## Browse

Pictures of every object, barricade, structure and foliage type, with sizes in metres. You can search by name or ID, filter by size, pick one Workshop item, and keep favourites.

Click an object and it's ready in the vanilla object tool, so you can place it with E. **Place here** puts it where the camera is looking. **Find on map** lists every copy of it.

Click a foliage type to put it on the vanilla foliage brush. T opens this list while you're using that brush.

## Transform

Type exact numbers for the position, rotation and scale of what you selected. With several things selected, the position moves the whole group, while rotation and scale apply to each one.

There are also buttons to drop to the ground, stand upright, reset the scale, and copy the values to something else.

**Place next to it** puts a copy right against the side you pick, with a gap if you want one. Pick an object in Browse to place that one instead of a copy.

## Clipboard

Copies objects, volumes, nodes and spawns in any mix. Shift+C copies, Shift+V pastes at the cursor and Shift+D duplicates.

While you're pasting, R rotates and a left click places. Hold Shift while you click to place several. **Paste in original place** uses the same coordinates.

The clipboard is saved to disk, so you can copy in one map, open another and paste there. Save things you use often as prefabs.

## Terrain

Copies a rectangle of terrain, with the trees, roads, objects and spawns on it.

1. Press **Pick region** and drag over the ground.
2. Choose what to copy and press **Copy region**.
3. Press **Place at cursor** and click where you want it. R rotates.

**Match edges** fits the piece to the ground around it. **Edge falloff** sets how wide the blend is.

After pasting you can still move, raise, rotate, mirror or remove the piece. Press **Done** before you edit inside it, because moving it again throws those edits away.

You can save pieces and use them in other maps. You can also import PNG and RAW16 heightmaps from programs like World Machine or Gaea. Use 16-bit PNGs, because 8-bit ones come out as steps.

## Spawns

Press **Start select mode**, then drag a box in the world.

| Input | What it does |
|---|---|
| Drag | Select (Shift adds, Ctrl removes) |
| Drag a selected spawn | Move the selection |
| G | Pick the selection up, click to place it |
| Del | Delete |
| Ctrl+A | Select all of this kind |
| F | Fly to the selection |
| Ctrl+Z | Undo |

In the table list, **Sel** selects every spawn of a table and **Set** moves the selected spawns into it. The arrows change the order of the tables. **Export** and **Import** copy tables to another map.

If you select a huge number of spawns, only the 400 nearest ones in view get a yellow box. The rest are still selected.

## Lighting

Edit fog, light, clouds and colours for dawn, midday, dusk and midnight, plus sea level, snow level, sun direction, day length, rain and snow. Everyone in the session sees the changes. The preview time only changes for you.

## Search

| Type | To find |
|---|---|
| `fence` | Anything with that in its name |
| `1234` | Asset ID 1234 |
| `#5012` | The object with instance ID 5012 |
| `type:kill` | Volumes of that type |
| `maplestrike` | Also which spawn tables drop it |

**Go** flies there and **Sel** selects it.

## Assets

If a friend places something from a Workshop item you don't have, it's invisible for you, but it stays in the map. **Download all** subscribes you to what's missing, and the objects appear without a restart. New terrain textures and foliage may need you to reopen the map.

## Bookmarks, backups and stats

**Bookmarks** saves camera positions for each map. Alt+Shift+1-9 stores one and Alt+1-9 goes back to it.

**Backups** zips the saved map every 10 minutes and keeps the last 20. Autosave is off until you turn it on. Before restoring a backup, the mod makes one of your current files.

**Stats** counts what's in the map and finds objects stacked in the same spot, which usually come from pasting twice.

## Tools

In the green style, the **Tools** button opens a list of these. In the Unturned style each one has its own button.

### Collections

A collection is a mix the foliage brush paints with, like 60% pine, 30% birch and 10% rocks. Make one, add trees, rocks or grass, set the sliders and press **Paint with this**.

Collections are saved in the map's `Bundles` folder. In co-op everyone gets them right away.

### Replace

Swaps every copy of an object, tree or grass for another one, on the whole map or around the camera. It can also remove trees from mods you don't have.

### Highlight

Boxes around every copy of the selected object, everything from one mod, or objects with a broken scale. **Previous** and **Next** fly between them. Tags let you name objects and find them again, and they stay on your PC. Only the 300 closest get a box.

### Roads

Open Environment > Roads and click a road point. You get move arrows and a ring that shows the real width.

| Input | What it does |
|---|---|
| Ctrl+click | Pick more points |
| Ctrl+Z / Ctrl+X | Undo and redo |
| Ctrl+B / Ctrl+N | Copy and paste a point |
| Delete | Remove the picked points |

### Land

Makes random hills, mountains, islands, plateaus or dunes, for the whole map or the region from the Terrain window. The same seed always gives the same land. It replaces the heights that are there; Ctrl+Z in the terrain tool brings them back.

You can also limit the material brush to a height range, or fill a height and slope range in one go. **Merge doubled ground materials** cleans up tiles that have the same material twice.

### Play

Closes the editor, starts the map in singleplayer where your camera is, and brings you back when you leave. The pause menu in the test game has flying, healing, ammo, skills and game commands. It uses its own save, so your normal singleplayer progress isn't touched. Leave a co-op session first.

### View and selection

Shows place names, region borders, object counts per region and the shapes zombies walk around. You can also choose what the mouse is allowed to select.

### Map settings

Everything in `Config.json` with a search box. Only settings you change are written. Most of them need the map to load again.

### Pictures and lists

Map pictures at 2x or 4x size, lists of objects, spawns and assets as `.csv`, and the selected objects as an `.obj` model for Blender. A 4x chart of a big map can take minutes, and the game stands still while it works.

### Mod usage

Shows how many assets of each Workshop mod the map uses. You can copy just the used objects, trees and materials into the map, so players may not need the whole mod. Items, vehicles and animals still need it. If a mod keeps everything in one master bundle, that whole file is copied.

Ask the author before you publish their work, and test the map with the mod turned off.

### City

Pick the five road pieces and some buildings and it lays out streets with buildings along them. If a piece faces the wrong way, turn it with the degree button. One Ctrl+Z removes the whole city.

### Spawn tables

Add items, vehicles and animals to spawn tables by clicking their pictures.

### Camera

Zoom, tilt, blur and colours for screenshots. Only you see them.

### Menu and Discord

Puts one of your prefabs in the main menu, and can show on Discord that you're making a map. Discord needs an application ID that you make yourself, and it's off until you turn it on.

### Hotkeys

Change any key, or give one to a window or editor tab.

## Undo

A group of objects is one step, and there's no limit on how far back you can go. Terrain, volumes and nodes keep 300 steps, where vanilla keeps 25. Spawns have their own Ctrl+Z in select mode.

## Where files are saved

Settings, prefabs, terrain pieces, spawn tables and backups are in `Unturned/BetterUnturnedMaps`. Maps you join are in `Unturned/Maps`.

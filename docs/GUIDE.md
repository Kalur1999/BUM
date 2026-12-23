# Guide

Install steps are in the [README](../README.md). This page explains every window.

- [Toolbar and windows](#toolbar-and-windows)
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
- [Undo](#undo)
- [Where files are saved](#where-files-are-saved)

## Toolbar and windows

Click a button on the toolbar to open or close its window. You can drag the toolbar anywhere; **Help** has a button that puts it back. F8 hides everything.

Drag a window by its title and resize it from the bottom right corner. The mod remembers where you left it. Hold the right mouse button to fly, like in the vanilla editor.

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

The navigation bake and the level's config files don't. Do those on the host, then have everyone rejoin.

If two people change the same thing at the same moment, the last change wins. If your map looks wrong, use the buttons under **Something looks wrong?** to get that part from the host again.

## Browse

Pictures of every object, barricade, structure and foliage type, with sizes in metres. You can search by name or ID, filter by size, pick one Workshop item, and keep favourites.

Click an object and it's ready in the vanilla object tool, so you can place it with E. **Place here** puts it where the camera is looking. **Find on map** lists every copy of it.

Click a foliage type to put it on the vanilla foliage brush. T opens this list while you're using that brush.

## Transform

Type exact numbers for the position, rotation and scale of what you selected. With several things selected, the position moves the whole group, while rotation and scale apply to each one.

There are also buttons to drop to the ground, stand upright, reset the scale, and copy the values to something else.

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

You can save pieces and use them in other maps. You can also import RAW16 heightmaps from programs like World Machine or Gaea.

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

## Undo

A group of objects is one step, and there's no limit on how far back you can go. Terrain, volumes and nodes keep 300 steps, where vanilla keeps 25. Spawns have their own Ctrl+Z in select mode.

## Where files are saved

Settings, prefabs, terrain pieces, spawn tables and backups are in `Unturned/BetterUnturnedMaps`. Maps you join are in `Unturned/Maps`.

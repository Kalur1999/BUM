# Contributing

For anything bigger than a small fix, open an issue first so we can agree on it.

## Build

You need Windows, the .NET SDK and Unturned.

```
dotnet build src/BetterUnturnedMaps/BetterUnturnedMaps.csproj -c Release -p:UnturnedDir="C:/path/to/Unturned"
```

The mod ends up in `dist/BetterUnturnedMaps`, with a zip next to it. Close the game and copy the folder into `Unturned/Modules`.

## Where things are

| Folder | What's in it |
|---|---|
| `Core` | Startup, settings, access to the vanilla editor, Harmony patches |
| `UI` | Theme, icons, translations |
| `Features` | One class per window, registered in `Core/Bum.cs`. The ones in the Tools list are in `Features/Tools` |
| `Collab/Net` | Steam and TCP connections |
| `Collab/Sync` | One class per part of the map that syncs |

## Rules for the code

- Anything a guest can change needs a resync key in `CollabSession.ResyncKeyOf`. The host uses it to undo edits from view-only guests.
- Raise `CollabSession.ProtocolVersion` if you change what goes over the network.
- Wrap text on screen in `L.T` or `L.F`. Russian lives in `UI/Russian.cs`, and missing lines fall back to English.
- Don't add Unturned's code or files to the repo.

## Test

Start the game with `-BumDev` and open a copy of a map, because the tests edit it. Open **Dev** on the toolbar and run all self-tests.

For co-op, run two games on one PC and join `127.0.0.1`:

```
Unturned.exe -BumDev -BumDevId=A -BumName=Alice
Unturned.exe -BumDev -BumDevId=B -BumName=Bob -BumJoinSuffix=_B
```

Each game also reads commands from `Unturned/BetterUnturnedMaps/dev/cmd_A.txt` (or `cmd_B.txt`) and writes to `out_A.txt`. `perf test 5` measures for five seconds how long each window takes per frame. The commands are in `Features/DevCommandsFeature.cs`, `SelfTests.cs` and `SelfTestsEditing.cs`.

# Upk-Bridge

Lets AI agents and people read XCOM: Enemy Within's Unreal packages (`.upk`, `.u`): look up classes and functions,
extract the UnrealScript codebase or compile stubs from **your own** game install, and check existing stubs against
the game. It also stops that extracted code from getting into git.

Built on [Unreal-Library](https://github.com/EliotVU/Unreal-Library) (UELib) by Eliot van Uytfanghe, the library
behind UE Explorer (MIT licence), taken from NuGet at a fixed version. Upk-Bridge adds LZO unpacking, which the
library leaves out, so no separate decompressor is needed.

## Keeping game code out of git

Extracted code belongs to the game's owners. Reading it locally to make a mod is one thing; uploading it is not ours
to do. This repository has none of it, and the tool is built to keep it that way:

1. **One place, outside git.** Everything is written under `Upk-Bridge-Extracts` in your user folder (or
   `UPK_BRIDGE_HOME`). If that is inside a git repository, also through a link, the tool refuses. There is no override.
2. **Ignored anyway.** That folder has a `.gitignore` for everything in it, in case `git init` is run there later.
3. **Marked.** Every extracted file and every printed object starts with a line containing `UPK-BRIDGE-EXTRACT`.
4. **Checked.** `guard install <repo>` adds pre-commit and pre-push hooks. They block marked files, Unreal packages
   under any name, and copies with the marker removed: 6 code lines in a row that match what was extracted, ignoring
   spacing and comments. The push check covers every commit not yet on a remote, including deleted files.

What it cannot do: hooks are per clone, so each person installs them, and `git commit --no-verify` skips the first one.
Copy detection needs code extracted on that PC, and does not catch fewer than 6 lines or rewritten code. Uploads
outside git (chat, paste sites, releases) are up to you.

If the guard stops a file that a person has checked is your own work, such as your own compiled mod, list its path in
`.upk-bridge-allow` in that repository (`*` and `?` work) and stage it, so the exception is visible in review.

## Setup

Needs the .NET 8 SDK or newer, git, and the game.

```
dotnet build src -c Release
dotnet src/bin/Release/net8.0/upk-bridge.dll selftest
```

`upk-bridge` below means `dotnet src/bin/Release/net8.0/upk-bridge.dll`. Tell it where packages are; the first folder
that has a package wins:

```
upk-bridge search "<game>/XEW/XComGame/CookedPCConsole"
```

If Long War is installed, `XComGame`, `XComStrategyGame` and `Engine` in that folder are modified. Its installer keeps
the originals in `XEW/Long War Files`, so put that folder first. `upk-bridge info XComGame` says whether a package is
unmodified, by hash.

## Use

| Command | What it does |
| --- | --- |
| `list XComStrategyGame --match Labs` | Find classes (`--type Function` and so on for other objects) |
| `read XComStrategyGame XGFacility_Labs.IsResearched` | Decompile one class or member (`--stub` for its declaration) |
| `extract XComGame XComStrategyGame Core Engine GameFramework GFxUI --set Vanilla-EW` | The whole codebase, a few seconds |
| `extract ... --stubs --set Vanilla-EW` | Declarations only: no function bodies, state code or default values |
| `compare <UDK>/Development/Src XComGame XComStrategyGame` | Check stubs you compile against: enum numbers, constants, signatures |
| `guard install <repo>` | Protect a repository |
| `guard tracked <repo>` | Look through what a repository already has |

Agents can use the command line, or the same functions over the Model Context Protocol. For Claude Code:

```
claude mcp add upk-bridge -- dotnet <full path>/src/bin/Release/net8.0/upk-bridge.dll serve
```

## Limits

- **The stubs are not a drop-in compile set.** The game's XComGame depends on classes that Firaxis added to its Engine
  and GameFramework, which stock UDK lacks, so the full set stops with missing superclasses. Use them as the reference
  for smaller hand-made stubs, and check those with `compare`.
- A few functions are too tangled for the library to rebuild their if/loop structure, and some asset default values
  can't be read. Both are listed in the `manifest.json` next to the extracted classes.
- Tested with Enemy Within's script packages. Packages compressed in chunks are refused.

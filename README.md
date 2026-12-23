# Upk-Bridge

Lets AI agents and people read XCOM: Enemy Within's Unreal packages (`.upk`, `.u`): look up classes and functions,
extract the UnrealScript codebase or compile stubs from **your own** game install, and check existing stubs against
the game. It also stops extracted code from being published.

Built on [Unreal-Library](https://github.com/EliotVU/Unreal-Library) (UELib) by Eliot van Uytfanghe, the library
behind UE Explorer (MIT licence), taken from NuGet at a fixed version. Upk-Bridge adds LZO unpacking, which the
library leaves out, so no separate decompressor is needed.

## What may be published

Extracted code belongs to the game's owners. Reading it to make a mod is one thing; handing it out is not ours to do.

| | Public repository | Private repository |
| --- | --- | --- |
| **Stubs**: classes, variables, enums, signatures, no code | Yes | Yes |
| **Extracted code**: function bodies, state code, default values | Only the least a patch needs | Yes, for research and development |
| **Game packages** (`.upk`, `.u`) | No | Not blocked, but there is no reason to |

This repository has no extracted code. The tool helps you keep to the rule elsewhere:

1. **Extracts stay outside git.** Everything is written under `Upk-Bridge-Extracts` in your user folder (or
   `UPK_BRIDGE_HOME`), and the tool refuses to write inside a repository. What goes into one is what you copy there.
2. **Code is marked.** Extracted code starts with a line containing `UPK-BRIDGE-EXTRACT`, stubs with `UPK-BRIDGE-STUB`.
3. **Commits and pushes are checked.** `guard install <repo>` adds pre-commit and pre-push hooks. They look for marked
   files, Unreal packages under any name, and copies without the marker: 6 lines in a row, not all of them
   declarations, that match extracted code, ignoring spacing and comments.
   - **Public:** blocked. A push is checked against everything that remote doesn't have yet, including deleted files and
     code that so far was only on a private remote.
   - **Private:** reported, not blocked. The guard asks the server whether it shows the repository to someone who is
     not signed in. If any remote is public, or the answer isn't clear (offline, no remote yet), the public rule applies.
4. **Patches are listed.** When a patch needs some game code, cut the file down to the least that works, have a person
   check it, and list its path in `.upk-bridge-allow` in that repository (`*` and `?` work). The same goes for your own
   compiled packages. Listed files pass, and are still reported.

**Before making a private repository public**, run `guard history <repo> --public`. Everything ever committed becomes
visible, not just the current files.

What it cannot do: hooks are per clone, so each person installs them, and `git commit --no-verify` skips the first one.
Copy detection needs code extracted on that PC, and does not catch fewer than 6 lines or rewritten code. Uploads
outside git (chat, paste sites, releases) are up to you.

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
| `compare <UDK>/Development/Src XComGame XComStrategyGame` | Check stubs you compile against: parent classes, enum numbers, constants, variable types, structs, signatures |
| `imports <mod.u> XComGame XComStrategyGame Engine Core [<other mods>.u] [--calls]` | Check a compiled mod: is everything it links to in the game, in that class? A stub that has a member in the wrong class compiles and fails here. `--calls` also looks for called function names that exist nowhere |
| `guard install <repo>` | Protect a repository |
| `guard tracked <repo>` | Look through what a repository already has (`history` for every old version, `--public` to judge a private one by the public rule) |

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

## Licence

[MIT](LICENSE). It covers this tool only, not the game or anything extracted from it: those belong to their owners.

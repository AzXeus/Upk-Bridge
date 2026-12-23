# Upk-Bridge agent instructions

- Never put decompiled game code, stubs or game packages in any repository, commit, pull request, issue, artifact or
  upload. Not in tests or examples either: make up sample code, as `src/SelfTest.cs` does.
- Describe what game code does in your own words. Name classes and functions freely; don't paste their bodies.
- Don't weaken or bypass the guard, use `--no-verify`, or add to `.upk-bridge-allow` without your user's yes for that file.
- After a change run `dotnet build src -c Release` and the `selftest` command, and add a check for new behaviour.
- Open game installs for reading only.

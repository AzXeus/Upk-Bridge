# Upk-Bridge agent instructions

- Never put extracted game code or game packages in a public repository, pull request, issue, artifact or upload. This
  repository is public and needs none, not in tests or examples either: make up sample code, as `src/SelfTest.cs` does.
- Elsewhere: stubs (declarations without code) may be shared. Extracted code may be used in private repositories; in
  public ones only the least a patch needs, checked by a person and listed in `.upk-bridge-allow`.
- In public, describe what game code does in your own words. Name classes and functions freely; don't paste their bodies.
- Don't weaken or bypass the guard, use `--no-verify`, or add to `.upk-bridge-allow` without your user's yes for that file.
- After a change run `dotnet build src -c Release` and the `selftest` command, and add a check for new behaviour.
- Open game installs for reading only.

# To do

## Next minor version (the owner, 2026-12-08: "for 010 bump", not started)

Most of this needs the server side too (RebootyMcRealmface's status file, and the SSH feed script).

- **Detailed player information, behind a config option**, with every sub-option toggleable on its own.
- **Network ping to each server**, shown on its card.
- **Each player's Steam or PlayFab id** (crossplay players have a PlayFab id), e.g. with the same copy icon as the name.
  These are personal data: decide with the owner who may see them, and keep them off by default and out of any Steam
  rules (the rules are public).

## Released in 1.3.2 (2026-12-09)

- Exit no longer crashes when the app started in the tray and its window was never opened (`--quit-check` covers it).

## Released in 1.3.1 (2026-12-09)

- `install.ps1` no longer turns on start with Windows: off by default, an update keeps the choice (`-Autostart` turns it on).

## Released in 1.3.0 (2026-12-09)

- The **Manage** window per realm: restart rules, Discord webhook, Reboot now and Shut down with "Are you sure?" (needs RebootyMcRealmface 0.2.0).
- The **Folder** realm for a server on your own network.
- A copy icon beside each player's name.

# Watchy McRealmface

![Heimdall blowing the Gjallarhorn over a fjord at night](docs/banner.jpg)

A small Windows widget that keeps an eye on self-hosted Valheim dedicated servers: which realms are up, how long they have run, how much memory they use, who is online, and when an automatic restart is coming. It has a Norse look: rune shields, braided borders and a longship.

Its companion server mod, **RebootyMcRealmface**, covers rented servers (G-Portal and the like) where there is no SSH. It writes a status file the widget reads over FTP, and it brings a configurable restarter: uptime, memory, daily times, or on request, with in-game warnings in 10 languages.

![Watchy McRealmface](docs/screenshot.png)

## What it does

- **One card per realm:**
  - **Live now:** uptime, memory and peak memory, read at that moment.
  - **Restart rule:** the limits, on a separate line in its own colour. The bars fill toward the rule; they are not the data.
  - **The machine's own memory,** live, for a self-hosted machine.
- **Several realms from several places:** your own machine over SSH, servers that run RebootyMcRealmface (rented ones over FTP, your own from a folder on your network), and any Valheim server's Steam query port.
- **Restart from the widget:** right-click a RebootyMcRealmface realm. You can restart in 10 minutes or in 1 minute (players are warned in game), restart now, or call off a planned restart. The server decides and warns its players itself.
- **Manage each realm** (the **Manage** button on its card; RebootyMcRealmface 0.2.0): change its restart rules, give it a Discord webhook, reboot it or shut it down. The server checks every value itself, and the window shows what the server answered. Reboot and Shut down ask "Are you sure?" first, with the realm's name and who is on it; a shutdown also wants the name typed. Watchy cannot start a stopped server.
- **Click a card** to see who is online and on which platform.
- **Windows notifications:**
  - a realm will restart soon: its hall is empty and the countdown has started
  - a realm is restarting
  - a realm is back up after a restart
  - a realm has stopped, or a restart failed
- **Backdrop pack:** seven painted Norse backdrops (aurora fjord, longship, mead hall, runestones, world tree, mountain forge, Valhalla), or plain night. Right-click, Backdrop.
- **Lives in the tray.** It starts with Windows only if you turn that on (right-click, **Start with Windows**; off by default). Click the tray icon or the desktop shortcut to show it. The dot on the tray icon is green when all is well, ember when a restart is due, red when a realm has fallen, and grey when there is no word from the server.
- **Light:** about 50 MB and well under 1% of one core on screen, less when hidden. It gets one short status line every 15 seconds and draws nothing in between.

## Screenshots

<table>
<tr>
<td width="50%"><img src="docs/shots/app-01-players-online.png" alt="Three realm cards: Ironvale open with two players listed, live uptime and memory bars, and the restart rule under them"><br><em>Who is in each hall, with live uptime and memory.</em></td>
<td width="50%"><img src="docs/shots/app-02-restart-countdown.png" alt="Frostmere and Emberfall marked restart due, empty, counting down to the restart"><br><em>Restart due: the hall is empty, and the countdown runs.</em></td>
</tr>
<tr>
<td width="50%"><img src="docs/shots/app-03-restarting.png" alt="Emberfall's card marked going to rest while its server stops for the restart"><br><em>Restarting: the realm is going to rest.</em></td>
<td width="50%"><img src="docs/shots/app-04-back-up.png" alt="All three realms standing watch again, Emberfall on a fresh run"><br><em>Back up on a fresh run.</em></td>
</tr>
</table>

Add, edit and remove realms in the Realms window (right-click, **Realms**):

<img src="docs/shots/app-05-realms-window.png" alt="The Realms window: a list with an SSH machine, an FTP realm and a Steam query realm, Add, Edit and Remove buttons, and the form for one realm" width="560">

Change one realm's rules, reboot it or shut it down (the **Manage** button on its card, RebootyMcRealmface 0.2.0):

<table>
<tr>
<td width="50%"><img src="docs/shots/app-09-manage-window.png" alt="The Manage window for one realm: its restart rules, its Discord webhook, and the Reboot and Shut down buttons"><br><em>One realm's rules, as its server reports them.</em></td>
<td width="50%"><img src="docs/shots/app-10-shutdown-question.png" alt="The shut down question, with the realm's name to type before the button works"><br><em>Are you sure? A shutdown wants the name typed.</em></td>
</tr>
</table>

<img src="docs/shots/app-11-card-manage.png" alt="A realm's card with its Manage button" width="420">

Windows notifications before, during and after a restart:

<img src="docs/shots/app-06-notice-will-restart.png" alt="Windows notification: Emberfall will restart soon, in about 4 minutes if the hall stays empty" width="340">
<img src="docs/shots/app-07-notice-restarting.png" alt="Windows notification: Emberfall is restarting, the world is being saved" width="340">
<img src="docs/shots/app-08-notice-back-up.png" alt="Windows notification: Emberfall is back up, the restart is complete" width="340">

The realm names are made up.

## How it works

The app opens one SSH connection to the machine that runs the servers. It sends the feed script (`server/watchy-feed.py`, built into the exe) to `python3` there, and gets one JSON line back per beat. Nothing is installed on the server and no port is opened. When the app closes, the connection and the script end with it.

The feed only reads. It reads:

- each server's `systemd --user` state, uptime and memory;
- the decisions written by an idle-restart watcher (`valheim-idle-restart.py`, not part of this repository);
- the who-is-online lines that the Wonderland server mod writes to each server's BepInEx log.

The feed loads the watcher's own server list and limits, so the two never disagree. To use it with your own servers you need an equivalent watcher, or you can adapt `snapshot()` in the feed.

`server/` also has an optional read-only web page with the same look (`watchy.html`, served by `watchy-feed.py`, plus a systemd user unit). It never shows player names, because it has no login.

## Install (Windows 10 or 11)

**Microsoft Azure signed.** Every released `WatchyMcRealmface.exe` carries a code signature from Microsoft Azure Trusted Signing (signer "ross gilson", timestamped). To check it, right-click the exe, Properties, Digital Signatures. An exe without it did not come from this project's releases.

The easy way: download the zip from the [latest release](https://github.com/RGlabs84/WatchyMcRealmface/releases/latest), unzip it, right-click `install.ps1`, Run with PowerShell. To build it yourself instead:

You need:

- the .NET 8 desktop runtime (or newer);
- Windows' OpenSSH client;
- an SSH key the server accepts. The app never asks for a password.

Build and install, from the repository folder:

```powershell
dotnet publish app\WatchyMcRealmface.csproj -c Release
```

```powershell
powershell -ExecutionPolicy Bypass -File install.ps1
```

`install.ps1` does three things:

1. copies the app to `%LOCALAPPDATA%\Programs\WatchyMcRealmface`;
2. makes a desktop shortcut;
3. starts the app in the tray.

It does not make the app start with Windows. Turn that on from the right-click menu if you want it; an update keeps your choice.

On the first run the **Realms** window opens (or right-click the widget or the tray icon and choose **Realms**). Press **Add** for each server:

- **FTP**: a rented server running RebootyMcRealmface (G-Portal and the like): the host's FTP address, user and password.
- **Folder**: a server on your own network running RebootyMcRealmface: its folder as this PC opens it, such as `Z:\MyServer` or `\\nas\share\MyServer`. Windows' own login to it is used.
- **Steam query**: any Steam-only Valheim server: its address and query port (the game port + 1). Crossplay servers answer no Steam query.
- **SSH**: your own Linux machine running the servers: `user@address`, with an SSH key this PC can use.

Press **Save** and the widget reconnects. **Edit** and **Remove** change the list later.

`uninstall.ps1` removes everything except your settings.

### Menu

Right-click the widget or the tray icon:

- Hide to the tray / Show
- Realms (add, edit, remove)
- Always on top
- Start with Windows (in the tray; off by default)
- Restart notifications
- Reconnect now
- Open the settings file
- Exit

### Settings

These are in `%APPDATA%\WatchyMcRealmface\settings.json`:

| Key | Meaning |
|---|---|
| `Host` | SSH target, for example `user@192.168.1.10` |
| `BeatSec` | seconds between status lines, 5 to 300 (default 15) |
| `Topmost` | keep the widget above other windows |
| `Notify` | Windows notifications for restarts |
| `Realms` | extra realms: a list of `{ "Kind": "ftp", "Name", "Address": "host:21", "User", "Password", "Path", "Tls" }`, `{ "Kind": "lan", "Name", "Address": "Z:\\MyServer", "Path" }` or `{ "Kind": "a2s", "Name", "Address": "host:queryport" }`. A typed `Password` is moved under Windows' own per-user protection (DPAPI) the next time the app starts. |
| `Left`, `Top` | where the widget sits (saved when you drag it) |

### Command line

```text
WatchyMcRealmface.exe                       the widget (one copy at a time; running it again shows the running copy)
WatchyMcRealmface.exe --tray                start hidden in the tray
WatchyMcRealmface.exe --demo                made-up data, no SSH (includes a demo restart every 90 s)
WatchyMcRealmface.exe --snapshot out.png    draw the demo to a picture and exit
WatchyMcRealmface.exe --selftest out.txt    check the restart notifications against scripted input (exit 0 = PASS)
```

## Security

- **SSH link:**
  - SSH is started by its full path;
  - the host from the settings file is checked, and is passed after `--` so it can never be read as an option;
  - agent, X11 and port forwarding are switched off;
  - an unknown or changed host key fails rather than being accepted.
- **Player names and log lines are untrusted.** Only lines that start as Wonderland's own lines count. Overlong lines are skipped, and names are cut to printable text. Everything is shown as plain text.
- **The optional web page:**
  - it has no login, so it serves no names;
  - it listens on localhost unless you set `BIND`;
  - it refuses unknown `Host` headers and caps how many clients it serves at once;
  - it sends a strict Content-Security-Policy.

## Layout

```text
app/       the Windows app (WPF, .NET 8)
server/    the feed script, the optional web page and its systemd unit
install.ps1, uninstall.ps1
```

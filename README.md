# Death Recap Poster (Path of Exile 2)

Posts your Path of Exile 2 deaths to a Discord channel.

- **On every death:** a message such as *"💀 MyRanger has been slain in **Decay** (area level 65)"*, with the character's level and the deaths so far this session. It's read from the game's log, so you don't do anything.
- **When you open the Death Recap:** if you click the in-game **Death Recap** button, one screenshot of the recap is taken a moment later and added to that death's message.

This product isn't affiliated with or endorsed by Grinding Gear Games in any way.

## Install (Windows app)

Get `DeathRecapPoster.exe` from this repository's **Releases** page, or build it yourself with `windows\build.cmd` (see [Building the exe](#building-the-exe)). It's a single file and needs nothing else: no Python, no .NET download (it uses the .NET Framework 4.8 that comes with Windows 10 and 11), and no admin rights.

1. Double-click `DeathRecapPoster.exe`.
2. Windows may show **"Windows protected your PC"** because the exe isn't signed. Click **More info → Run anyway**. Some antivirus programs are also wary of new unsigned exes; that's expected.
3. In the setup window:
   - paste your **Discord webhook** URL (in Discord: *Channel settings → Integrations → Webhooks → New Webhook → Copy Webhook URL*) and click **Send a test message**;
   - there are no characters to pick: all of yours are found in the game's log, old and new ones (see [below](#how-it-knows-which-characters-are-yours));
   - leave **Start with Windows** on if you want it running whenever you play.
4. Click **Install and start**.

It installs for your Windows user only, in `%LOCALAPPDATA%\Programs\Death Recap Poster`, adds a Start Menu entry, and runs in the tray with no console window. **Click the tray icon** to open its window:

- **Deaths:** what was posted. Right-click a death to post it again, or to tell the app that a character is or isn't yours if it got one wrong;
- **Settings:** the same options as the setup window;
- **Death Recap screenshot:** set up the button (see below) and take a test screenshot that isn't posted.

### How it knows which characters are yours

The game's log never says which character you're playing, so the app works it out from what the log does say:

- Every name that dies in the log is yours, including characters you create later, unless the log shows otherwise.
- *"X has joined the area"* and *"X has left the area"* are only written about other players, so those names are never posted.
- Quest rewards (*"X has received +10% to Cold Resistance"*) are only written about you, so those names are surely yours.
- You can't switch characters without a loading screen. So when one of your characters dies, any other name that died in the same area is someone else, such as a party member.

The first time it runs, it reads the log's history (up to the last 256 MB) to learn this, and after that it keeps learning as you play. The Settings tab shows what it found.

A party member it hasn't seen yet can still be taken for one of your characters: someone who was already in the area when you arrived, or who dies in another area, has no "joined" line yet. If the log later shows a posted name belongs to someone else, its posts from this session are deleted from Discord. You can also correct it yourself: right-click one of its deaths in the Deaths tab. Saying a character is yours also posts the death that was held back.

Settings are kept in `%APPDATA%\Death Recap Poster\config.json`, next to the app's own log (`poster.log`).

**Update:** run the newer `DeathRecapPoster.exe`. It offers to replace the installed copy and keeps your settings.

**Uninstall:** *Settings → Apps → Installed apps → Death Recap Poster → Uninstall*. It asks whether to keep your settings.

## Sharing it with friends

Send them `DeathRecapPoster.exe` (zipped, through Discord, Google Drive or a GitHub release). Each person runs it, and their characters are found in their own game log.

- To post into the same channel, give them the webhook URL **privately** (a DM, not the channel). Anyone with the URL can post to the channel, and you can delete and recreate the webhook in Discord if it leaks.
- Or each person can make their own webhook, for example one per player or a channel of their own.
- Never share your `config.json`: it contains the webhook URL.

## How it stays within GGG's tool rules

[GGG's third-party policy](https://www.pathofexile.com/developer/docs#policy) lets tools read the game log at any time. Since November 2026, though, it says the screen may only be read **once per manual key press**. So this tool:

- reads `Client.txt` to notice deaths (allowed without a key press);
- only watches the mouse **while you're on the death screen**: it stops when you change area, after the screenshot, or after `arm_timeout_s`. The Windows app also stops at your first click elsewhere in the game (such as Resurrect) and when the game restarts;
- only reacts to a **real left click inside the Death Recap button** you set up, and ignores clicks generated by software;
- only captures while the game is the window in front;
- takes **one capture per such click**, at most `max_screenshots_per_death` per death;
- never sends any input to the game and never touches game memory or game files.

GGG doesn't approve any tool. It can still ban accounts at its own discretion, and its rules can change, so use this at your own risk. A click on a game button counts as a manual input in Exile UI too (its Vaal Street receipt screenshot works the same way), but GGG's wording says "key press".

Lines that players type in chat can't fake a death: only the game's own system lines are read.

## Setting up the screenshot (after 1.0 is out)

The text post works with the current game. The screenshot needs Death Recap, which arrives with **PoE2 1.0 on December 11, 2026**.

1. Play in **windowed or borderless windowed** mode. Exclusive fullscreen can give black screenshots.
2. Die once and stay on the death screen.
3. In the app's **Death Recap screenshot** tab, click **Set up the Death Recap button...** and follow the note shown over the game. For each corner, put the mouse on it and press **Ctrl+Alt+M**. Only the mouse position is recorded; nothing is clicked or captured.
   1. top-left corner of the **Death Recap button**;
   2. bottom-right corner of the button;
   3. click the button to open the recap, then the top-left corner of the **recap panel**, or press **Ctrl+Alt+S** to capture the whole game window instead;
   4. bottom-right corner of the panel.
4. Click **Take a test screenshot** to see what would be captured.

Cropping to the panel is recommended. It keeps chat and other players' names out of the channel, and the image stays small. The positions are saved as fractions of the game window, so moving the window is fine. If you change resolution or UI scale, set it up again.

## Options (`config.json`)

The window covers the common ones. All of them:

| Key | Default | Meaning |
|---|---|---|
| `webhook_url` | `""` | Discord webhook URL. |
| `characters` | `[]` | Your character names; their deaths are posted. The app fills this in by itself (see [above](#how-it-knows-which-characters-are-yours)). The Python script posts only these names, so it needs them filled in. |
| `other_players` | `[]` | Names that belong to someone else. Never posted. Filled in by the app. |
| `auto_added_characters` | `[]` | Windows app only. The names in `characters` that are only a guess, because they were seen dying and nothing more. They move to `other_players` if the log later shows they're someone else. |
| `log_history_read` | `""` | Windows app only. The log whose history was already read. Clear it to read the history again. |
| `log_path` | auto | Path to the game's `logs\Client.txt`. |
| `username` | `""` | Optional display name for the webhook's posts. |
| `post_text_on_death` | `true` | Post the text message on every death. |
| `capture_on_recap_click` | `true` | Take the screenshot when you click Death Recap. |
| `button_rect`, `capture_rect` | `null` | Set by the screenshot setup. A `capture_rect` of `null` captures the whole game window. |
| `capture_delay_ms` | `600` | Wait after the click so the panel has time to open. |
| `max_screenshots_per_death` | `1` | Python script only: further clicks on the button after this are ignored. The app always takes at most one. |
| `arm_timeout_s` | `600` | Stop watching clicks if you stay on the death screen this long. |
| `max_image_width` | `1920` | Larger captures are scaled down. Discord rejects big files. |
| `save_dir` | `""` | If set, screenshots are also saved in this folder. |
| `window_class`, `window_title` | `POEWindowClass`, `""` | How the game window is found. |
| `poll_interval_ms` | `250` | How often the log is checked (Windows app only). |

## Building the exe

Run `windows\build.cmd`. It uses the C# compiler that comes with Windows (`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`), so nothing needs to be installed, and writes `dist\DeathRecapPoster.exe`.

`windows\build.cmd test` also builds and runs the tests. They run in a sandbox (the `DRP_TEST_ROOT` folder and a test registry key) and post only to a local mock Discord. `windows\build.cmd test --visual` adds tests that capture the screen and show windows briefly; don't run those while you're playing.

## Python version

`death_recap_poster.py` is the original script and works the same way, in a console window. It needs Python 3.10 or newer and only the standard library. It uses the same `config.json` keys, kept next to the script. To move its settings to the app, copy that `config.json` to `%APPDATA%\Death Recap Poster\` before the app's first start.

- `run.cmd` starts it; `--test-webhook` sends a test post; `--calibrate` sets up the screenshot from the console.
- `--replay 10` shows the last 10 deaths in your log as they would be posted. Nothing is sent.
- `--dry-run` runs normally, but prints the posts and saves screenshots to `captures\` instead of sending them.

Don't run the Python script and the app at the same time, or each death is posted twice.

## Things to check when 1.0 is out

- **Is the recap written to `Client.txt`?** After your first death, look at the lines just after `has been slain`. If the recap's numbers are there, they could be posted as text without any screenshot.
- **Are quest rewards and "has joined the area" still written the same way?** The app tells your characters from other players with them. After a few quest rewards, the Settings tab should list your character as yours.
- If the recap can also be opened after respawning, this tool won't catch it. It only watches clicks between your death and the next area load.

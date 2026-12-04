# Death Recap Poster (Path of Exile 2)

Posts your Path of Exile 2 deaths to a Discord channel. For Windows 10 and 11, nothing else to install.

## Install

1. Download `DeathRecapPoster.exe` from [Releases](https://github.com/Attrom/poe2-death-recap-discord-webhook/releases/latest).
2. Run it. If Windows says **"Windows protected your PC"**, click **More info → Run anyway** (the exe isn't signed).
3. Paste your Discord webhook URL (in Discord: *Channel settings → Integrations → Webhooks → New Webhook → Copy Webhook URL*), then click **Install and start**.

It runs in the tray and posts every death. Your characters are found in the game's log, so there's nothing to pick. Click the tray icon to see what was posted or to change settings.

Each death is posted as a tombstone card: the character's name, level and class, where they fell, their class's emblem, and which death of the session it is in Roman numerals.

From Path of Exile 2 1.0 (December 11): after a death, click the game's **Death Summary** button and its screenshot is posted under the card; if you resurrect without opening it, the card is posted on its own. Play in windowed or borderless windowed mode for the screenshot.

Keep your webhook URL private: anyone who has it can post to your channel.

## Uninstall

Windows **Settings → Apps → Death Recap Poster → Uninstall**.

---

Not affiliated with or endorsed by Grinding Gear Games. It reads the game's log file and, while you're dead, takes one screenshot after each of your clicks to see whether the Death Summary is open. It never sends input to the game or reads its memory; use it at your own risk. To build the exe yourself, run `windows\build.cmd`.

# OSRS Open Source Launcher

This fully open-source Old School RuneScape account launcher was made with some more basic security functionality behind it.

It encrypts all account information it stores, using AES-256, and clears it from memory whenever the vault is locked. Wrapped around that, it uses Windows' Data Protection API (DPAPI), so that if someone stole your encrypted sessions and your vault password, they would still need your Windows login too.

![How the launcher vault works](docs/vault-infographic.png)

## Features

- **Launch multiple accounts** — start multiple accounts through RuneLite, each with an optional RuneLite profile.
- **Encrypted vault** — Jagex sessions are locked behind a vault password (PBKDF2-SHA512 + AES-256-GCM), wrapped again by Windows DPAPI.
- **Import Mode** — a toggle that tells RuneLite to hand over its Jagex session. Once it does, the file is immediately deleted from disk.
- **Customisable lock times** — lock the vault after a chosen idle time, or with one click. Keys are wiped from memory.
- **Search** — search all your stored accounts.
- **Extremely lightweight** — Avalonia UI only, no other external packages at all.

## How it works

When the Jagex Launcher starts RuneLite, it passes the account's login session through three environment variables: `JX_SESSION_ID`, `JX_CHARACTER_ID` and `JX_DISPLAY_NAME`. This launcher starts RuneLite with those same variables, once per account.

To capture them, Import Mode adds RuneLite's `--insecure-write-credentials` client argument. RuneLite then writes `~/.runelite/credentials.properties` on startup, the launcher imports it into the vault and deletes the file straight away.

Your Jagex account password is never seen, asked for or stored.

## Getting started

### Requirements

- Windows 10 or 11
- [.NET 11 SDK](https://dotnet.microsoft.com/download)
- [RuneLite](https://runelite.net/) and the Jagex Launcher

### Build and run

```powershell
git clone https://github.com/4361696e/OSRS-OpenSource-Launcher.git
cd OSRS-OpenSource-Launcher
dotnet run --project source
```

Or open `OSRSLauncher.slnx` in Visual Studio and press **F5**.

To build a single `.exe`:

```powershell
dotnet publish source -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

### Adding accounts

1. Create a vault password on first run, and save it in a password manager.
2. Turn on **Import Mode** with the eye button in the header.
3. In the Jagex Launcher, log in to an account and press **Play** with RuneLite selected. The account appears in the launcher.
4. Repeat for each account, then turn **Import Mode** off.

## Security

- The vault lives at `%APPDATA%\OSRSLauncher\vault.dat`.
- A forgotten vault password can't be recovered: reset the vault and import your accounts again.
- Reinstalling Windows or moving to a new PC also means re-importing, because of the DPAPI layer.
- Session IDs grant access to an account. Never share them, or your vault file.

## Disclaimer

This is an unofficial, community project. It is not affiliated with, endorsed by or connected to Jagex Ltd. or RuneLite. Old School RuneScape is a trademark of Jagex Ltd. Use it at your own risk and follow Jagex's rules on multi-logging.

## Credits

- [Avalonia UI](https://avaloniaui.net/) — cross-platform .NET UI framework
- [Lucide](https://lucide.dev/) icons — ISC licence (see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md))

## Licence

Released under the [MIT Licence](LICENSE).

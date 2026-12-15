# CodaLauncher

The launcher of Howling Whispers, for Windows. It has one game now: **Project Burrow**.

[Download the installer](https://github.com/HowlingWhispers/HW-CodaLauncher/releases/latest/download/CodaLauncher-Setup.exe)

Up to version 0.9.0 it also had the Minecraft games (H.O.W.L.). Those are discontinued. Their code is in the history, at tag `v0.9.0`.

## How it works

- `BurrowGame.cs` gets the game from [Project-Burrow-Releases](https://github.com/HowlingWhispers/Project-Burrow-Releases/releases). `burrow.json` there says which version is newest.
  It is signed, and the game must fit the size and SHA-256 in it. Anything else is refused, and it never goes back to an older version.
  The game is in `%LOCALAPPDATA%\HowlingWhispers\ProjectBurrow`. Saves are not: the game keeps those in the user's own `Saved Games`.
- `Doorkeeper.cs` signs in with Discord and fetches the pass the game asks for. Only people with the Tester rank on our Discord server get one.
  Try it without Discord with `brumm_test.py serve` from the game's own (private) code, and `-- --door <Brumm> <Discord>` below.
- `SelfUpdater.cs` updates the launcher itself from this repository's releases. It checks the SHA-256, tries the new one first, and puts the old one back if it does not start.
  Those updates are not signed yet.
- `BurrowPlanets.cs` lists the player's own planets (only read, from `Saved Games\Burrow`) and starts the game straight onto one (`--world <file>`) or onto the
  test server (`--join <address> --name <Discord name>`). Only a game from the 16th release on (0.4.4) gets these words; an older one would misread them.
- `MainWindow.xaml.cs` is the window, `web/` the page in it.

## Try it

```powershell
dotnet run --project tests/burrow/BurrowTests.csproj              # updates, with a made-up download page
dotnet run --project tests/burrow/BurrowTests.csproj -- --live    # the real page
dotnet build CodaLauncher.csproj
```

## Put out a new version

Raise the version in `CodaLauncher.csproj` and `packaging/windows/CodaLauncher.iss`, and write `notes/<version>.md`. When that reaches `main`, GitHub builds, tests and publishes it.
`web/news.json` is only there for launchers older than 1.0.0, which still read it.

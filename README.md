# Vital Signs Strip, cross-platform

A small always-on-top strip that shows your Claude Code sessions and subagents, plus CPU and RAM, and token statistics (the Σ button).
Cost is what the tokens would cost at API list prices (the table in `Prices.cs`), not what a subscription charges.
Clicking a session goes to it: the exact tab in the desktop app, Terminal and iTerm on macOS; elsewhere the window
(Linux needs `xdotool` and X11). "Start at login" is in the tray menu.
The tray icon shows the overall state and can hide the strip. The window reopens where you left it.
Statistics are kept in `VitalSignsStrip/usage` in your application data folder.
A rewrite of https://github.com/md2perpe/VitalSignsStrip (MIT, see LICENSE) for macOS, Windows and Linux.
`Core/` is taken from the original; `Program.cs` is new.

    dotnet run                  # start the strip
    dotnet run -- --print       # list sessions in the terminal
    dotnet run -- --selftest

Needs the .NET 10 SDK or newer. A standalone build: `dotnet publish -c Release -r osx-arm64 --self-contained`
(or `win-x64`, `linux-x64`).

Not ported: the process list, cost charts and categories, extension switching, Chrome tab tracking, sounds, hotkeys.

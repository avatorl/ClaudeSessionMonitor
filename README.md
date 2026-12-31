# Vital Signs Strip, cross-platform

A small always-on-top strip that shows your Claude Code sessions and subagents, plus CPU and RAM, and token statistics (the Σ button).
The tray icon shows the overall state and can hide the strip. The window reopens where you left it.
Statistics are kept in `VitalSignsStrip/usage` in your application data folder.
A rewrite of https://github.com/md2perpe/VitalSignsStrip (MIT, see LICENSE) for macOS, Windows and Linux.
`Core/` is taken from the original; `Program.cs` is new.

    dotnet run                  # start the strip
    dotnet run -- --print       # list sessions in the terminal
    dotnet run -- --selftest

Needs the .NET 10 SDK or newer. A standalone build: `dotnet publish -c Release -r osx-arm64 --self-contained`
(or `win-x64`, `linux-x64`).

Not ported: going to a terminal session, the process list, cost in dollars, extension switching,
Chrome tab tracking, sounds, hotkeys, autostart.
Clicking a desktop app session opens it.

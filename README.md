# Vital Signs Strip, cross-platform

A small always-on-top strip that shows your Claude Code sessions and subagents, plus CPU and RAM.
A rewrite of https://github.com/md2perpe/VitalSignsStrip (MIT, see LICENSE) for macOS, Windows and Linux.
`Core/` is taken from the original; `Program.cs` is new.

    dotnet run                  # start the strip
    dotnet run -- --print       # list sessions in the terminal
    dotnet run -- --selftest

Needs the .NET 10 SDK or newer. A standalone build: `dotnet publish -c Release -r osx-arm64 --self-contained`
(or `win-x64`, `linux-x64`).

Not ported: going to a terminal session, the process list, token and cost statistics, extension switching,
Chrome tab tracking, sounds, hotkeys, tray icon, autostart, saved window position.
Clicking a desktop app session opens it.

# Claude Session Monitor

A small Windows 11 app that shows every Claude Code session running on your PC, in a terminal or in the Claude desktop app, and the helpers ("subagents") each one has started, updated every second.

At a glance you can see which sessions are working, which are waiting for you, and what each one is doing right now.

![The window with three sessions: one in a terminal, working with three agents; one in the desktop app, waiting for approval; one idle in another program](images/window.png)

Collapsed, it is a narrow strip at the top of the screen:

![The strip with a count for each colour and a button leading to the session that needs approval](images/strip.png)

## Install

1. Download the ZIP file from the [Releases page](../../releases/latest).
2. Open the ZIP and drag `ClaudeSessionMonitor.exe` to a folder where it can stay, for example `Documents\Apps`.
3. Double-click it. There is no installer, and you don't need administrator rights.

Windows may show "Windows protected your PC", because the file is not signed with a paid certificate. If you downloaded it from this page, click **More info**, then **Run anyway**.

You need Windows 11 (version 22H2 or newer) and Claude Code, running in Windows Terminal or in the **Code** tab of the Claude desktop app. Starting or reopening sessions from the app also needs [PowerShell 7](https://aka.ms/powershell).

**To update**, choose **Exit** from the round icon next to the clock and replace the file with the new one. **To remove it**, untick **Start with Windows** in the settings, exit the app and delete the file.

## How to use it

1. Start `ClaudeSessionMonitor.exe`. A window opens and a round icon appears next to the clock (it may be behind the `^` arrow).
2. **Click a session**, or press its number (`1` to `9`, and `0` for the tenth), to go straight to it. A terminal session's Windows Terminal tab comes to the front; a desktop app session opens in the Claude desktop app. The [icon before the name](#icons) shows which is which.
3. **Collapse the window to a narrow strip** at the top of the screen: press `Esc`, click the title bar or click `^`. Click the strip to expand it again, or drag it to another place or monitor. The window and the strip each reopen where you last left them.
4. When a session **needs your approval or an answer**, its dot blinks and an orange button appears in the window and in the strip. Click the button to go straight to that session.
5. When a session was **stopped by an error or a usage limit**, a red dot and a red button show why, for example "5-hour limit · Resets at 07:00". The button disappears once you have gone to the session, and comes back when the limit is over.
6. To **start a new session**, click **+ New session** at the bottom of the window and choose one of the seven folders you used last, or your default folder. Claude starts there in a new Windows Terminal window with PowerShell 7.
7. To **reopen a closed session**, click **↺ Reopen session** and choose one of the seven sessions closed last. It continues in a new Windows Terminal window. Closed sessions of the desktop app are not in this menu; reopen them in the desktop app.
8. The `X` only hides the window. Click the round icon to bring it back, or right-click it and choose **Exit** to stop the app.

### Colours

| Colour | Meaning |
|---|---|
| Orange, blinking | A session needs your approval or an answer |
| Red | A session or agent was stopped by an error, a usage limit or an expired login |
| Green | A session is working |
| Yellow | An agent is running |
| Grey | A session is idle, or an agent has finished, stopped or been inactive for 15 minutes |

The strip shows how many there are of each, and leaves out colours with none. If one session is working, it also shows its name and current step. If several are working, it says how many, for example "3 sessions are working"; point at that text to see their names. The number in the round icon next to the clock is how many sessions are working, whatever the colour of the icon; there is no number if none are. Point at the icon to see all the counts: open sessions, how many are working, need you or were stopped, and running agents.

### Icons

| Icon before the name | Where the session runs |
|---|---|
| Small window with a prompt | In a terminal |
| Screen | In the Claude desktop app (**Code** tab) |
| Brackets | In another program, for example an editor or a script. Clicking it can't take you there |

If you started a session in the desktop app or in VS Code's own chat without choosing a folder, the list says "No folder". Point at the session to see the folder that was made for it.

### Start with Windows

Click the gear and tick **Start with Windows** to open the app automatically when you sign in. It then opens as the strip. You can also switch this off in Task Manager under **Startup apps**. If you move the app to another folder, tick it again.

### CPU and memory usage

The window and the strip also show how busy the processor of the whole PC is and how full its memory is, for example `CPU 23%` and `RAM 50%`. The numbers turn orange from 75% and red from 90%.

If the memory is nearly full, closing sessions or programs you don't need frees some. Task Manager may show a somewhat different CPU number, because it also takes the processor's current speed into account. You can switch each of the two off in the settings; the app then doesn't measure it at all.

### Keyboard

| Key | What it does |
|---|---|
| `Ctrl+Alt+Home` | Expand or collapse, from any program |
| `Ctrl+Alt+End` | Go to the session that needs you, from any program. Press again for the next one |
| `1` to `9`, `0` | Go to that session (while the window is in use) |
| `A` | Go to the session that needs you (while the window is in use) |
| `N` | Start a new session (while the window is in use) |
| `R` | Reopen a closed session (while the window is in use) |
| `Esc` | Close the settings, or collapse to the strip |
| `Ctrl` and `+`, `-` or `0` | Larger, smaller or normal text |

The two shortcuts for any program can be changed to `Ctrl+Shift+F12` and `Ctrl+Shift+F11`, or switched off.

### Settings

Click the gear to choose dark or light colours, the text size, how transparent the glass is, the shortcuts, the default folder for new sessions, how many minutes ended agents stay in the list, and whether the app starts with Windows, shows the CPU and memory usage, stays on top, collapses after you switch to a session or lists all ended agents. The app's version number is in the top right corner of the settings; click it to open this project's page on GitHub in your browser.

The glass at 0% is solid. Higher values let the blurred desktop shine through. Windows mixes grey and a fine grain into this effect, so the window looks grey even on top of black. For a clean dark window, choose 0%.

### Sound button (only with the sound-and-toast plugin)

**This button only appears if the `sound-and-toast` plugin from the [forclaude-plugins](https://github.com/avatorl/forclaude-plugins) marketplace is installed and switched on in Claude Code.** Without it you see no button, and everything else works the same. The app itself makes no sounds and shows no Windows notifications; the plugin does.

To install the plugin, type these two commands in Claude Code:

```
/plugin marketplace add avatorl/forclaude-plugins
/plugin install sound-and-toast@avatorl
```

The button is in the strip and next to the title of the window. Each click goes to the next setting, for all sessions at once:

| Icon | Meaning |
|---|---|
| Loudspeaker | All sounds |
| Bell | Important alerts only |
| Crossed-out loudspeaker | No sounds (also the setting right after installing the plugin) |

It is the same setting as the plugin's `/sound` command.

## How it works

While Claude Code runs, it keeps notes on your PC: which sessions are open, and what each one does. Once a second this app looks at those notes and shows what it finds. It doesn't talk to Claude, doesn't use any of your Claude usage, and doesn't change your running sessions. When you click a session of the desktop app, it asks Windows to open that app's own link to the session (`claude://…`).

- **Sessions** appear within a second or two of starting Claude, and disappear when you close them. If a session you thought was closed is still listed, it is still open somewhere, perhaps in a terminal tab behind another window. Click it to find it.
- **Agents** are listed below the session that started them. They stay for 10 minutes after they end; you can choose 0 to 60 minutes in the settings, or show all of them.
- **The time on the right** shows how long a session has been in its current state, how long a running agent has been working, or how long ago an agent was last active.

## Privacy

The app only reads Claude Code's files and sends nothing over the network. (Clicking the version number in the settings opens this project's page in your browser, which then goes online as usual.) The only file it writes is its own `%APPDATA%\ClaudeSessionMonitor\settings.json`, which holds your settings and the positions of the window and the strip. You can delete it while the app is closed to go back to the normal settings. If you tick **Start with Windows**, the app also adds itself to your Windows startup list, and unticking removes it again. If you click the sound button of the `sound-and-toast` plugin, the app changes that plugin's setting, the Windows user variable `CLI_SOUND`. The first time the downloaded app starts, .NET also unpacks a few of its own helper files into `%TEMP%\.net`.

## If something doesn't work

| Problem | What to do |
|---|---|
| The window is gone | Click the round icon next to the clock, or start the app again |
| A keyboard shortcut does nothing | Another program may be using it. Choose the other pair in the settings |
| Clicking a session shows the terminal but not the right tab | The app recognises a tab the first time it sees the session's name as the tab's title. This fails if two tabs have the same title, or if you renamed the tab before that |
| Clicking a session only shows a message | The session runs neither in Windows Terminal nor in the Claude desktop app, but for example in an editor |
| Clicking a desktop session opens the app but not that session | Pick the session in the app yourself, and check for updates of both apps. The link that opens a session belongs to the desktop app and may change |
| The strip covers something | Drag it aside, or right-click the round icon and choose **Show window**, then close the window with `X` |

## Limitations

- A usage limit is only known once a session has run into it. There is no warning beforehand.
- Claude Code sessions in WSL, on other computers or in the cloud are not shown. Neither are ordinary chats in the Claude desktop app, because they don't use Claude Code.
- Claude Code's files are not an official, documented format. A future version may change them, and the app may then need an update.

## Building it yourself

You need Windows 11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). In the project folder, run:

```
dotnet build -c Release
```

This creates `bin\Release\net10.0-windows\ClaudeSessionMonitor.exe` for use on this PC. To make the single file for other PCs, which has .NET built in, run:

```
dotnet publish ClaudeSessionMonitor.csproj -c Release -r win-x64 --self-contained -o publish
```

## Licence

[MIT](LICENSE). This is an independent project, not made or endorsed by Anthropic.

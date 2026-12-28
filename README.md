# Claude Session Monitor

**See all your Claude Code sessions, scattered across multiple screens and terminal windows, in one place.**

Do you have Claude Code sessions scattered across multiple screens and terminal windows? It is easy to lose track of them. You think a session is still busy, but it finished its task a while ago or has been waiting for your approval behind another window all along.

Claude Session Monitor is a small, free and open-source app for Windows 11. It shows every Claude Code session running on your PC, and the helpers ("subagents") each one has started, in a single list that is updated every second. It includes sessions in Windows Terminal and in the Claude desktop app. When your PC gets slow, the same window also shows [which programs are using it](#see-what-is-using-your-pc).

![Claude Session Monitor collapsed to a narrow strip and expanded to a full window with four sessions and their subagents](images/collapsed-expanded.png)

*Collapsed to a strip or expanded to the full window. All pictures on this page show made-up sessions.*

**On this page:** [Install](#install) · [What every session is doing](#see-what-every-session-is-doing) · [Go to a session](#go-straight-to-the-right-session) · [The strip](#collapse-it-to-a-thin-strip) · [Processes](#see-what-is-using-your-pc) · [Token statistics](#see-how-many-tokens-you-use) · [The tray icon](#check-the-tray-icon) · [Errors and limits](#notice-errors-and-usage-limits) · [New and closed sessions](#start-new-sessions-and-reopen-closed-ones) · [Sounds](#turn-session-sounds-on-and-off) · [Settings](#make-it-fit-your-desktop) · [Keyboard](#keyboard) · [Privacy](#private-and-lightweight) · [Problems](#if-something-doesnt-work) · [Technical details](#technical-details)

## Install

1. Download the ZIP file from the [latest release](../../releases/latest).
2. Open the ZIP and drag `ClaudeSessionMonitor.exe` to a folder where it can stay, for example `Documents\Apps`.
3. Double-click it. There is no installer, and you don't need administrator rights. A window opens, and a round icon appears next to the clock.

Windows may show "Windows protected your PC", because the file is not signed with a paid certificate. If you downloaded it from this page, click **More info**, then **Run anyway**. You can also [build the app yourself](#building-it-yourself).

You need Windows 11 (version 22H2 or newer) and Claude Code, running in Windows Terminal or in the **Code** tab of the Claude desktop app. Starting or reopening sessions from the app also needs [PowerShell 7](https://aka.ms/powershell).

**To update**, right-click the round icon next to the clock, choose **Exit** and replace the file with the new one. Your settings are kept. **To remove the app**, untick **Start with Windows** in the settings, exit the app and delete the file.

## See what every session is doing

Each session has a coloured dot, its name, its project folder, the current step (for example, *Bash: Run the test suite*) and how long it has been in that state. Subagents are listed below the session that started them, so you can also see what is going on behind a long-running task.

| Colour | Meaning |
|---|---|
| 🟠 Orange, blinking | A session needs your approval or an answer |
| 🔴 Red | A session or subagent was stopped by an error, a usage limit or an expired login |
| 🟢 Green | A session is working |
| 🟡 Yellow | A subagent is running |
| ⚪ Grey | A session is idle, or a subagent has finished, stopped or been inactive for 15 minutes |

The icon in front of the name shows where the session runs:

| Icon | Where the session runs |
|---|---|
| <img src="images/icon-terminal.png" width="32" alt="Small window with a prompt"> | In a terminal |
| <img src="images/icon-desktop-app.png" width="32" alt="Screen"> | In the Claude desktop app (**Code** tab) |
| <img src="images/icon-other-program.png" width="32" alt="Curly brackets"> | In another program, such as an editor or a script. Clicking it can't take you there |

Good to know about the list:

- **Sessions** appear within a second or two of starting Claude, and disappear when you close them. If a session you thought was closed is still listed, it is still open somewhere, perhaps in a terminal tab behind another window. Click it to find it.
- **Subagents** stay in the list for 10 minutes after they end. You can choose 0 to 60 minutes in the settings, or show all of them.
- **The time on the right** shows how long a session has been in its current state, how long a running subagent has been working, or how long ago a subagent was last active.
- **"No folder"** means that you started the session in the desktop app or in VS Code's own chat without choosing a folder. Point at the session to see the folder that was made for it.

## Go straight to the right session

Click a session, or press its number (`1` to `9`, and `0` for the tenth), and its Windows Terminal tab comes to the front. A session of the Claude desktop app opens in the desktop app. A background session (for example one started with `/fork`) runs without a window of its own: the tab that displays it comes to the front, or, if none does, a new terminal window opens and displays it. Closing that window leaves the session running.

When a session needs you, an orange button appears at the top of the window. One click takes you to that session.

You don't even have to open the monitor first: from any program, `Ctrl+Alt+End` takes you to the session that needs you. Press it again for the next one.

## Collapse it to a thin strip

A full window is not something you want on your screen all day. Press `Esc`, click the title bar or click `^`, and the window collapses to a narrow strip at the top of the screen. A small robot at its left end marks it as this app's strip. The strip still shows how many sessions are in each state, and the same button appears when one of them needs you.

![The collapsed strip with labels: sessions that need you, working sessions, idle sessions, running subagents, a button to go to the session, CPU and memory usage](images/strip-explained.png)

*What each part of the strip means*

The dots have the same colours as in the full window, and the number next to each dot shows how many sessions or subagents are in that state. Colours with a count of zero are hidden.

**A session needs you.** The orange dot blinks, and an orange button shows what the session needs and its name. Click the button to go straight to the session.

![The strip with an orange button that says: Has a question, Plan the mobile app](images/strip-question.png)

**A session was stopped.** The button is red and shows the reason. For a usage limit, it also shows when the limit resets.

![The strip with a red button that says: 5-hour limit, resets at 19:00](images/strip-usage-limit.png)

**One session is working.** If nothing needs your attention, the strip shows the name of the working session and its current step.

![The strip showing the name and current step of the only working session](images/strip-one-working.png)

**Several sessions are working.** The strip shows how many. Point at the text to see their names.

![The strip with the text: 3 sessions are working](images/strip-several-working.png)

The strip never changes its width by itself: when more dots appear, the text gets shorter. To make the strip wider or narrower, drag its left or right edge.

The strip has up to four buttons, which light up under the mouse. The **left part** opens the sessions, the **chart** opens the [token statistics](#see-how-many-tokens-you-use), **CPU and RAM** open the [list of processes](#see-what-is-using-your-pc), and the loudspeaker switches the [sounds](#turn-session-sounds-on-and-off).

Click the strip to expand it again, or drag it to another place or monitor. `Ctrl+Alt+Home` switches between the window and the strip from any program. The window and the strip each reopen where you last left them.

## See what is using your PC

Click **CPU** or **RAM** in the strip, or **Processes →** above those numbers in the window. You get a short list of what is busy right now, without opening Task Manager. **← Claude Sessions** takes you back.

![The process list with pie charts of CPU and memory use, the buttons for averaging, pausing and programs with a window, a search field, and programs with their icons and their CPU and memory use as numbers and bars. Chrome is expanded into its processes](images/processes.png)

*Made-up programs*

- **Each program has its icon and full name**, such as **Desktop Window Manager** for `dwm.exe`, both taken from the program's file. Point at a name to see the file's name and what started it, or make the window wider: a **File** column then appears, and in a very wide one **Started by**: the Claude session behind the program, or else the program that started it. It is empty if that one has closed since, and for processes that the program started itself. In a narrow window the pie charts and bars are hidden, and the CPU and RAM columns show only numbers. Search finds either. A program whose file has no icon gets an outline of a window instead, and one without a description keeps its file name.
- **The two pie charts** show how much of the whole PC's processor and memory is in use, the memory also in gigabytes.
- **Only the programs that use much are listed:** more than 1% of the processor or more than 100 MB of memory. All processes of one program are added up, and their number is shown in brackets. Click the text above the table to see every program, and again to go back. While every program is listed, those under both limits are in darker grey (paler in light colours).
- **A program with several processes** has an arrow in front of its name. Click it to see each process with its own CPU and memory use, its process number (PID), the name of the Claude session it is or, for a helper of Claude Code, was started by, and, where Windows tells, what it is: for Chrome, Edge and programs built like them, a tab or page, an extension, the graphics process and so on. A process that uses less than 1% of the processor and less than 100 MB of memory is in darker grey (paler in light colours). While only the busy programs are listed, the processes under both limits share one line, such as **SMALL PROCESSES (18)**; a process that does not respond always has its own line. Only one program is open at a time. Chrome does not tell which tab a process belongs to; its own task manager (`Shift+Esc`) does.
- **Click a program's name** to bring its window to the front. With several windows, each further click shows the next one. A program that only runs in the background has none.
- **The window button**, beside the camera, lists only programs with an open or minimized window, however little they use. Programs that only have an icon next to the clock are left out, and command-line programs appear as the terminal they run in.
- **SMALL PROCESSES** adds up all the smaller programs; right-click it and choose **Show all processes** to list them. **OTHER: NOT TIED TO A PROCESS** is what belongs to no program: Windows itself, memory that programs share, and similar. Together, the rows add up to the used part of the pies, apart from rounding. Right-click **OTHER: NOT TIED TO A PROCESS** and choose **What is this?** to ask your assistant about it.
- **What counts as small** can be changed in the settings (**Small process: CPU** and **RAM**). Which programs are listed follows at the next refresh.
- **Click a column heading** to sort by name, processor use or memory use. The dashed line marks 20% of the processor.
- **Only your own apps:** set **My apps folder** in the settings to the folder where your apps are, and a button with a person appears above the list. It shows only the programs that run from that folder, however little they use. A script run by a program installed elsewhere, such as `node`, is not included.
- **Search by name** in the field at the top of the table. The cross in it, or `Esc`, shows the whole list again.
- **A frozen program**, one that does not respond, is red, and is listed however little it uses.
- **A red dot with a number** in the strip, after **RAM**, says how many processes are frozen. It can take about 10 seconds to appear. Click it to open the list.
- **Stop frozen processes:** while something is frozen, a red button above the list names it. After a question it stops only the frozen processes, not the others of the same program. Unsaved work in them is lost.
- **GPU use** (off by default): tick **Show GPU use** in the settings and make the window wide, from about 1000 pixels for **GPU** and 1200 for **GPU RAM**. More pies and columns then show how busy the graphics processor is and how much memory it uses. The GPU rows don't add up to their pies, because programs share graphics memory, and a GPU has parts, such as for 3D and video, that work side by side. As in Task Manager, the busiest part counts. On a PC without a graphics card, **GPU RAM** is the normal RAM that the built-in graphics borrow. While the setting is off, the app doesn't read any of this.
- **Above the CPU column**, **1s avg** or **10s avg** says over how long the values are averaged.
- **The hourglass**, pressed when the list opens, shows the average of the last 10 seconds and refreshes every 10 seconds. Release it to refresh every second.
- **The camera** pauses the list for up to a minute, so you can read it in peace. Click or press `Esc` to continue. Programs and processes that close before the list is refreshed, also between the hourglass's refreshes, turn grey and their names are struck through.
- **What is this?** Right-click a program or process and choose it: your web browser opens the assistant (claude.ai unless you choose another) with a question about it. Press Enter there to send it, if the site has not done so itself. The question holds the file's name, its description, the kind of process and its CPU and memory use, which go to that assistant's company like anything else you type there. It uses your own account on that site and the model selected there. The question also stays in your browser history.
- **What uses my CPU?** and **What uses my RAM?** Right-click a pie chart to ask in the same way, also for the GPU. The question names the eight programs that use most, with their figures.
- **Assistant** in the settings chooses whom these three **What …?** items ask: **Claude.ai** (the default), **ChatGPT**, **Google** (its AI Mode, which is not offered everywhere) or **None**, which hides them.
- **Only some frozen:** if some of a program's processes are frozen and others still work, the menu also offers to stop just the frozen ones. Afterwards the app says how many others are still running; they may have moved into **SMALL PROCESSES**.
- **To stop a program**, right-click it and choose **Stop**. In an opened program, this stops only the process you right-click. The app asks first, because unsaved work in that program is lost. It refuses to stop processes that Windows can't run without, and it can't stop programs that need administrator rights.

## See how many tokens you use

Click the **chart** in the strip, between the sessions and CPU. The window shows the tokens Claude Code used on this PC in the last 30 days:

- **The total**, and beside it a card for each of the four kinds that add up to it: **Input**, **Output**, **Cache write** (text stored for reuse) and **Cache read** (stored text used again). Cache reads are usually most of the total, and cost much less than the other kinds.
- **Colours:** every bar is made of up to four pieces, one per kind, in the colours of the squares on the cards.
- **Filter by kind:** click a card to leave its kind out of the total and all the charts, and click it again to include it. When the app starts, all are on except **Cache read** (grey), and at least one stays on.
- **By model**, with the number of models.
- **By session**, with the number of sessions. Subagents count for their session.
- **Categories** (off by default): tick **AI assistance in statistics** in the settings (this needs the command-line Claude Code, `claude.exe`; the app says so if it can't find it), then click **Categorize** and Claude Haiku sorts the sessions by the project they worked on, such as *Claude Session Monitor app development*, also if they were started in a folder that holds many projects. The view then shows a bar per category; click one to see its sessions: the 15 that used most, and the rest added up in one line. New sessions wait under **Not categorized yet** until you click the button again. A session keeps the category it got; nothing is refreshed by itself. **Recategorize all** asks about all sessions again and replaces the categories. While the setting is off, the sessions are listed by their own names.
- **By day**, as a line chart. Every chart has a title and a line under it that says what is shown. With one kind chosen the line has that kind's colour, with several it is white (dark in light colours).

Point at a bar or at the chart to see the chosen kinds. **← Claude Sessions** takes you back.

The numbers come from the logs Claude Code keeps on your PC. It deletes old logs after some weeks (30 days unless you changed it), and what is deleted is not counted. The first time after the app starts, reading the logs can take some seconds or longer. With AI assistance on, a **Tokens / $ Cost** switch appears. Each time you choose **$ Cost**, Claude Haiku reads the current prices from [Anthropic's pricing page](https://platform.claude.com/docs/en/about-claude/pricing). The dollars are an estimate at today's API list prices, also for earlier use: on a subscription plan you don't pay them, and extras such as fast mode or web searches are not counted.

## Check the tray icon

Even with the window and the strip out of sight, the round icon next to the clock keeps you informed. If you don't see it, look behind the `^` arrow.

**The colour** shows what matters most right now. If several apply, the one higher in this list wins:

- 🟠 **Orange**: a session needs your approval or an answer
- 🔴 **Red**: a session was stopped by an error or a usage limit, and you haven't gone to it yet
- 🟢 **Green**: at least one session is working
- 🟡 **Yellow**: only subagents are running
- ⚪ **Grey**: nothing is running and nothing needs you

**The number** shows how many sessions are working, whatever the colour of the icon. For example, an orange icon with the number 3 means that three sessions are working while another one needs you. There is no number if no session is working.

Point at the icon to see all the counts: open sessions, how many of them are working, need you or were stopped, and running subagents. Click it to open the window, or right-click it for a menu where you can also go to the session that needs you, collapse the window to the strip or exit the app.

The `X` of the window only hides it; the app keeps running next to the clock until you choose **Exit** there.

## Notice errors and usage limits

A session that has hit a usage limit looks much like one that has simply finished its work. In Claude Session Monitor it turns red and shows the reason, and for a usage limit also the time it resets.

The red button disappears once you have gone to the session. When the limit is over, it comes back to remind you that the work can continue.

![Claude Session Monitor window with a red button that says: 5-hour limit, resets at 19:00](images/usage-limit.png)

*Two sessions stopped by the 5-hour limit, with the time it resets*

## Start new sessions and reopen closed ones

**+ New session** offers the last seven folders you used and your default folder, and starts Claude there in a new Windows Terminal window with PowerShell 7.

**↺ Reopen session** lists the last seven sessions you closed, so you can continue one without searching for its folder or session ID. Closed sessions of the desktop app are not in this list; you can open them again in the desktop app itself.

![The Reopen session menu with a list of recently closed sessions, their folders and when they were closed](images/reopen-session.png)

*Recently closed sessions are one click away*

## Turn session sounds on and off

Claude Session Monitor makes no sounds and shows no Windows notifications itself, but it works together with the [sound-and-toast](https://github.com/avatorl/forclaude-plugins/tree/main/plugins/sound-and-toast) plugin for Claude Code. The plugin plays a sound when Claude finishes, needs your approval, asks a question or hits an error. It also shows a Windows notification if Claude is still waiting for you.

**Only if this plugin is installed and switched on**, a sound button appears in the strip and in the title bar of the window. Without the plugin you see no button, and everything else works the same. Each click switches to the next setting, for all sessions at once: all sounds, important alerts only or no sounds. It is the same setting as the plugin's `/sound` command.

![The strip with the sound button in its three settings: a loudspeaker for all sounds, a bell for important alerts only and a crossed-out loudspeaker for no sounds](images/sound-button.png)

*The sound button at the right end of the strip*

To install the plugin, type these commands in Claude Code. The last one turns the sounds on, because they are off right after installation:

```
/plugin marketplace add avatorl/forclaude-plugins
/plugin install sound-and-toast@avatorl
/sound on
```

## Make it fit your desktop

Click the gear to open the settings. Every change is applied and saved at once.

![The settings panel with colours, text size, glass, shortcuts, default folder and other options](images/settings.png)

| Setting | What it does |
|---|---|
| **Colours** | Dark, light or the same as Windows |
| **Text size** | Larger or smaller text, also with `Ctrl` and `+` or `-` |
| **Glass** | How much of the blurred desktop shines through. 0% is solid. Windows mixes grey and a fine grain into this effect, so for a clean dark window, choose 0% |
| **Shortcuts** | Which two [keyboard shortcuts](#keyboard) work in any program, or none |
| **Default folder** | The folder that is always offered for a new session |
| **Keep ended agents** | How many minutes a subagent stays in the list after it has ended |
| **Start with Windows** | Opens the app as the strip when you sign in. You can also switch this off in Task Manager under **Startup apps**. If you move the app to another folder, tick it again |
| **Keep space for the strip** | Reserves a band at the top of the strip's monitor, so that maximized and new windows start below the strip instead of behind it. If the strip of my ChromeMedia app is on the same monitor with the same setting, both strips share one band. With or without this setting, the two strips never cover each other. The band stays while the full window is open, and goes when you close the window with `X` |
| **Always on top** | Keeps the window in front of other windows |
| **My apps folder** | The folder with your own apps, for the button that lists only those. **Clear** removes the button |
| **AI assistance in statistics** | Lets the [token statistics](#see-how-many-tokens-you-use) ask Claude to group your sessions and to look up model prices. While it is off, nothing is sent |
| **Show GPU use** | Adds the graphics processor and its memory to the [process list](#see-what-is-using-your-pc) in a wide window. While it is off, they are not measured |
| **Collapse after switching to a session** | Collapses the window to the strip when you go to a session |
| **Show all ended agents** | Keeps ended subagents in the list for as long as their session is open |

The version number is in the top right corner of the settings. Click it to open this page in your browser.

**CPU and memory usage** of the whole PC are always shown. They are handy when many sessions are running at once. It's not just the Claude sessions themselves that use them, but also the tools they run and the apps they build and test. The numbers turn orange from 75% and red from 90%. If the memory is nearly full, closing sessions or programs you don't need frees some. Task Manager may show a somewhat different CPU number, because it also takes the processor's current speed into account.

![Claude Session Monitor window in light colours](images/light-theme.png)

*The same window in light colours*

## Keyboard

| Key | What it does |
|---|---|
| `Ctrl+Alt+Home` | Expand or collapse, from any program |
| `Ctrl+Alt+End` | Go to the session that needs you, from any program. Press again for the next one |
| `1` to `9`, `0` | Go to that session (while the window is in use) |
| `A` | Go to the session that needs you (while the window is in use) |
| `N` | Start a new session (while the window is in use) |
| `R` | Reopen a closed session (while the window is in use) |
| `Esc` | Continue a paused process list, empty the search field, close the settings, or collapse to the strip |
| `Backspace` | Go from the process list back to the sessions |
| `Ctrl` and `+`, `-` or `0` | Larger, smaller or normal text |

The two shortcuts for any program can be changed to `Ctrl+Shift+F12` and `Ctrl+Shift+F11`, or switched off.

## Private and lightweight

- **It only reads.** The app looks at the files that Claude Code already keeps on your PC. It never changes them, and it doesn't affect your running sessions. The only thing it can stop is a program that you choose to stop in the [process list](#see-what-is-using-your-pc), after you confirm.
- **It sends nothing over the network by itself.** Your sessions stay on your PC. If you click **Categorize** in the token statistics, the titles of your sessions, and the names of the folders they started in and worked in, go to Anthropic. **$ Cost** sends the model names and reads one page of platform.claude.com. Only when you click a **What …?** item in the process list does it open your browser with a question that names the programs and their CPU and memory use. Set **Assistant** to **None** to remove those items.
- **It doesn't use up your Claude limits by itself.** Only **Categorize**, **Recategorize all** and **$ Cost** ask Claude, through your own Claude Code.
- **It is made to run all day,** with low processor and memory use.

What the app stores on your PC is listed under [Technical details](#what-the-app-stores-on-your-pc).

## If something doesn't work

| Problem | What to do |
|---|---|
| The window is gone | Click the round icon next to the clock, or start the app again |
| A keyboard shortcut does nothing | Another program may be using it. Choose the other pair in the settings |
| Clicking a session shows the terminal but not the right tab | The app recognises a tab the first time it sees the session's name as the tab's title. This fails if two tabs have the same title, or if you renamed the tab before that |
| Clicking a session only shows a message | The session runs neither in Windows Terminal nor in the Claude desktop app, but for example in an editor |
| Clicking a desktop session opens the app but not that session | Pick the session in the app yourself, and check for updates of both apps. The link that opens a session belongs to the desktop app and may change |
| A program in the process list won't stop | It runs with administrator rights, or Windows needs it. Use Task Manager if you have to |
| The strip covers something | Drag it aside, or right-click the round icon and choose **Show window**, then close the window with `X` |

If you find another problem or have an idea for a new feature, please [open an issue](../../issues).

## Limitations

- Claude Code sessions in WSL, on other computers or in the cloud are not shown. Neither are ordinary chats in the Claude desktop app, only sessions from its **Code** tab.
- The app can't warn you before you reach a usage limit. It only knows about a limit once a session has hit it.
- Claude Code's files are not an official, documented format. A future version may change them, and the app may then need an update.

## Technical details

### How it works

While Claude Code runs, it keeps notes on your PC: which sessions are open, and what each one does. Once a second this app looks at those notes (in the `.claude` folder of your user folder) and shows what it finds. It opens them for reading only. When you click a session of the desktop app, it asks Windows to open that app's own link to the session (`claude://…`).

The app is written in C# with .NET 10 and WPF, and uses no other packages. For the process list it asks Windows which programs are running and how much processor time and memory each has used. While the strip or the sessions are shown, it does that every 10 seconds, so that the list has values as soon as you open it. Nothing of this is measured while the app is only an icon in the tray. When the app starts as the strip, it prepares the full window out of sight, so that the first click opens it quickly.

### What the app stores on your PC

- **Its settings**, with the positions and sizes of the window and the strip, in `%APPDATA%\ClaudeSessionMonitor\settings.json`. Apart from the next one, this is the only file the app itself writes. You can delete it while the app is closed to go back to the normal settings.
- **The categories of your sessions**, only after you click **Categorize**, in `%APPDATA%\ClaudeSessionMonitor\categories.json`.
- **An entry in your Windows startup list**, only if you tick **Start with Windows**. Unticking removes it again.
- **The sound setting of the `sound-and-toast` plugin**, the Windows user variable `CLI_SOUND`, only if you click the sound button.
- **A few helper files of .NET** in `%TEMP%\.net`, which .NET unpacks the first time the downloaded app starts.

### Building it yourself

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

More about the app: [Claude Session Monitor: Keep Track of All Your Claude Code Sessions](https://www.powerofbi.org/2026/12/24/claude-session-monitor/) on powerofbi.org.

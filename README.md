# Vital Signs Strip

**The vital signs of your Claude Code sessions and your PC, in one thin strip on your screen.**

Do you have Claude Code sessions scattered across multiple screens and terminal windows? It is easy to lose track of them. You think a session is still busy, but it finished its task a while ago or has been waiting for your approval behind another window all along.

Vital Signs Strip is a small, free and open-source app for Windows 11. It shows every Claude Code session running on your PC, and the helpers ("subagents") each one has started, in a single list that is updated every second. It includes sessions in Windows Terminal and in the Claude desktop app. When your PC gets slow, the same window also shows [which programs are using it](#see-what-is-using-your-pc), and it can show [how many tokens you used](#see-how-many-tokens-you-use), what they would cost and on which days you worked on what. It also lists [all your skills, agents, plugins and MCP servers](#see-and-switch-your-skills-agents-plugins-and-mcp-servers), and lets you switch them on and off.

Until version 1.16.0, this app was called **Claude Session Monitor**.

![Vital Signs Strip collapsed to a narrow strip and expanded to a full window with four sessions and their subagents](images/collapsed-expanded.png)

*Collapsed to a strip or expanded to the full window. The icons of sessions 1 and 3 have the colours of their terminal tabs. All pictures on this page show made-up sessions.*

**On this page:** [Install](#install) · [Terminals and shells](#which-terminals-and-shells-work) · [What every session is doing](#see-what-every-session-is-doing) · [Go to a session](#go-straight-to-the-right-session) · [The strip](#collapse-it-to-a-thin-strip) · [Processes](#see-what-is-using-your-pc) · [Claude Usage](#see-how-many-tokens-you-use) · [Extensions](#see-and-switch-your-skills-agents-plugins-and-mcp-servers) · [The tray icon](#check-the-tray-icon) · [Errors and limits](#notice-errors-and-usage-limits) · [New and closed sessions](#start-new-sessions-and-reopen-closed-ones) · [Sounds](#turn-session-sounds-on-and-off) · [Settings](#make-it-fit-your-desktop) · [Keyboard](#keyboard) · [Privacy](#private-and-lightweight) · [Problems](#if-something-doesnt-work) · [Technical details](#technical-details)

## Install

1. Download the ZIP file from the [latest release](../../releases/latest).
2. Open the ZIP and drag `VitalSignsStrip.exe` to a folder where it can stay, for example `Documents\Apps`.
3. Double-click it. There is no installer, and you don't need administrator rights. A window opens, and a round icon appears next to the clock.

Windows may show "Windows protected your PC", because the file is not signed with a paid certificate. If you downloaded it from this page, click **More info**, then **Run anyway**. You can also [build the app yourself](#building-it-yourself).

You need Windows 11 (version 22H2 or newer) and Claude Code, installed on Windows itself, not only inside Linux (WSL). It works best with sessions in Windows Terminal or in the **Code** tab of the Claude desktop app; see [which terminals and shells work](#which-terminals-and-shells-work). Starting or reopening sessions from the app also needs [PowerShell 7](https://aka.ms/powershell).

**To update**, right-click the round icon next to the clock, choose **Exit** and replace the file with the new one. Your settings are kept.

**To update from Claude Session Monitor**, the same app under its earlier name, exit it, delete `ClaudeSessionMonitor.exe` and start `VitalSignsStrip.exe`. Your settings, your usage numbers and the choice to start with Windows are taken over.

**To remove the app**, untick **Start with Windows** in the settings, exit the app and delete the file. To remove what it saved as well, delete the folder `%APPDATA%\VitalSignsStrip`.

## Which terminals and shells work

In short: **every Claude Code session that runs directly on Windows is shown, whatever terminal or shell it is in. Sessions inside Linux (WSL) are not.**

The *terminal* is the window, and the *shell* is the program in it that runs your commands. The terminal decides whether a click can take you to a session:

| Where the session runs | Shown in the list | A click takes you to it |
|---|---|---|
| Windows Terminal | ✅ | ✅ |
| Claude desktop app, **Code** tab | ✅ | ✅ |
| In the background, without a window of its own | ✅ | ✅ Opens in Windows Terminal (needs PowerShell 7) |
| Other terminal windows, such as the older Windows console or Git Bash's own window | ✅ | ❌ |
| Editors, such as VS Code and its built-in terminal, and scripts | ✅ | ❌ |
| WSL (Windows Subsystem for Linux), such as Ubuntu | ❌ | ❌ |
| Docker containers and virtual machines | ❌ | ❌ |
| Other computers, also over SSH, and the cloud | ❌ | ❌ |

**The shell makes no difference** to what is shown: PowerShell 7, Windows PowerShell 5.1, Command Prompt (CMD) and Git Bash all work. Only sessions that you [start or reopen from this app](#start-new-sessions-and-reopen-closed-ones) always use PowerShell 7 in Windows Terminal.

## See what every session is doing

Each session has a coloured dot, its name, its project folder, the current step (for example, *Bash: Run the test suite*) and how long it has been in that state. Subagents are listed below the session that started them, so you can also see what is going on behind a long-running task.

| Colour | Meaning |
|---|---|
| 🟠 Orange, blinking | A session needs your approval or an answer |
| 🔴 Red | A session or subagent was stopped by an error, a usage limit or an expired login |
| 🟢 Green | A session is working |
| 🟡 Yellow | A subagent is running |
| ⚪ Grey | A session is idle or has a menu open that you called up, such as `/skills`, or a subagent has finished, stopped or been inactive for 15 minutes |

The icon in front of the name shows where the session runs:

| Icon | Where the session runs |
|---|---|
| <img src="images/icon-terminal.png" width="32" alt="Small window with a prompt"> | In a terminal |
| <img src="images/icon-desktop-app.png" width="32" alt="Screen"> | In the Claude desktop app (**Code** tab) |
| <img src="images/icon-other-program.png" width="32" alt="Curly brackets"> | In another program, such as an editor or a script. Clicking it can't take you there |

If the session's tab in Windows Terminal has a colour, the terminal icon is drawn in the same one, so you can see at a glance which tab belongs to which session. See [Tab colours](#recognise-a-session-by-the-colour-of-its-tab).

Good to know about the list:

- **Sessions** appear within a second or two of starting Claude, and disappear when you close them. If a session you thought was closed is still listed, it is still open somewhere, perhaps in a terminal tab behind another window. Click it to find it.
- **Subagents** stay in the list for 10 minutes after they end. In the settings you can choose 0 to 60 minutes, or **Unlimited** to keep all of them for as long as their session is open. A grey line below the others says how many have already left the list, such as *and 4 more agents already finished*.
- **The time on the right** shows how long a session has been in its current state, how long a running subagent has been working, or how long ago a subagent was last active.
- **"No folder"** means that you started the session in the desktop app or in VS Code's own chat without choosing a folder. Point at the session to see the folder that was made for it.

### Recognise a session by the colour of its tab

Windows Terminal lets you give each tab a colour: right-click the tab and choose the colour there. The list then draws the session's terminal icon in the same colour, made a little lighter or darker if it would be hard to see on the window. In the [picture at the top](#vital-signs-strip), session 1 has a teal tab and session 3 a purple one. Point at the session to read the name of the colour, such as *Terminal session, green tab*.

It makes no difference where the colour comes from: the menu of the tab, the settings of Windows Terminal, or a script that colours tabs by itself. A new colour appears in the list after about two seconds while you are working in the terminal, otherwise within 15 seconds. A tab without a colour keeps the plain icon.

### See when Claude uses your browser

If you let Claude work in Chrome with the *Claude in Chrome* extension, a globe appears in the line of the session, before its state. When a subagent does the work, the globe is in the subagent's line, too, so you can see which one it is.

| Globe | Meaning |
|---|---|
| 🟠 Orange, blinking | Claude needs your permission in Chrome |
| 🟢 Green (session) or 🟡 yellow (subagent) | Claude is using Chrome |
| ⚪ Grey | Claude has tabs open in Chrome, but is not using them now |

Click the globe, and Claude's tab in Chrome comes to the front, even if its group is folded up or the window minimized. If the app can't tell which group of tabs belongs to the session, you choose it from a small menu.

The app checks Chrome in the background, every 2 seconds while Claude is using it and otherwise every 15 seconds or not at all. The list never waits for this.

### Switch between the views

The four icons at the left of the title bar open the four views of the window. The open one is highlighted, and the title beside the icons names it:

| Icon | View |
|---|---|
| Speech bubbles | Your sessions |
| Puzzle piece | [Extensions](#see-and-switch-your-skills-agents-plugins-and-mcp-servers): your skills, agents, plugins and MCP servers |
| Chart | [Claude Usage](#see-how-many-tokens-you-use): tokens and cost |
| Chip | [Processes](#see-what-is-using-your-pc): what is using your PC |

## Go straight to the right session

Click a session, or press its number (`1` to `9`, and `0` for the tenth), and its Windows Terminal tab comes to the front. A session of the Claude desktop app opens in the desktop app. A background session (for example one started with `/fork`) runs without a window of its own: the tab that displays it comes to the front, or, if none does, a new terminal window opens and displays it. Closing that window leaves the session running.

When a session needs you, an orange button appears at the top of the window. One click takes you to that session.

You don't even have to open the monitor first: from any program, `Ctrl+Alt+End` takes you to the session that needs you. Press it again for the next one.

## Collapse it to a thin strip

A full window is not something you want on your screen all day. Press `Esc`, click the title bar or click `^`, and the window collapses to a narrow strip at the top of the screen. A small robot at its left end marks it as this app's strip. The strip still shows how many sessions are in each state, and the same button appears when one of them needs you.

![The collapsed strip with labels: sessions that need you, working sessions, idle sessions, running subagents, a button to go to the session, extensions, Claude usage, CPU and memory usage](images/strip-explained.png)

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

The strip has up to five buttons, which light up under the mouse. The **left part** opens the sessions, the **puzzle piece** opens [Extensions](#see-and-switch-your-skills-agents-plugins-and-mcp-servers), the **chart** opens [Claude Usage](#see-how-many-tokens-you-use), **CPU and RAM** open the [list of processes](#see-what-is-using-your-pc), and the loudspeaker switches the [sounds](#turn-session-sounds-on-and-off).

Click the strip to expand it again, or drag it to another place or monitor. `Ctrl+Alt+Home` switches between the window and the strip from any program. The window and the strip each reopen where you last left them.

To have the whole screen for yourself, right-click the round icon next to the clock and choose **Hide strip**. The strip disappears, and so does the [space kept for it](#make-it-fit-your-desktop). Choose it again to bring the strip back.

## See what is using your PC

Click **CPU** or **RAM** in the strip, the **chip** in the window's title bar, or **Processes →** in the bottom right corner of the sessions. You get a short list of what is busy right now, without opening Task Manager.

![The process list with pie charts of CPU and memory use, a line with the speed of the processor, the power mode and the power source, the buttons for averaging, pausing and programs with a window, a search field, and programs with their icons and their CPU and memory use as numbers and bars, and the total below them. Chrome is expanded into its processes](images/processes.png)

*Made-up programs*

- **Each program has its icon and full name**, such as **Desktop Window Manager** for `dwm.exe`, both taken from the program's file. Point at a name to see the file's name and what started it, or [make the window wider](#more-columns-in-a-wide-window) to see both as columns. In a narrow window the pie charts and bars are hidden, and the CPU and RAM columns show only numbers. Search finds a program by either name. A program whose file has no icon gets an outline of a window instead, and one without a description keeps its file name.
- **The two pie charts** show how much of the whole PC's processor and memory is in use, the memory also in gigabytes.
- **The line below the pies** shows how fast the processor runs right now, Windows' power mode, and a plug while the PC is plugged in, or a battery that shows how full it is. It turns orange and says **Held back** when the processor is busy but slower than it should be. See [Is the processor running at full speed?](#is-the-processor-running-at-full-speed)
- **TOTAL**, below the list, adds up what the table shows. For the memory it also says how many percent of the PC's memory that is. While you search, or list only your own apps or programs with a window, it is the total of just those, and a thin ring around each pie shows how much of the whole PC they use together. An information icon beside **TOTAL** then says what the table is filtered to and explains the ring.
- **Only the programs that use much are listed:** more than 1% of the processor or more than 100 MB of memory. All processes of one program are added up, and their number is shown in brackets. Click the text above the table to see every program, and again to go back. While every program is listed, those under both limits are in darker grey (paler in light colours).
- **A program with several processes** has an arrow in front of its name. Click it to see each process with its own CPU and memory use, its process number (PID), the name of the Claude session it is or, for a helper of Claude Code, was started by, and, where Windows tells, what it is: for Chrome, Edge and programs built like them, a tab or page, an extension, the graphics process and so on. A process that uses less than 1% of the processor and less than 100 MB of memory is in darker grey (paler in light colours). While only the busy programs are listed, the processes under both limits share one line, such as **SMALL PROCESSES (18)**; a process that does not respond always has its own line. Only one program is open at a time. Chrome does not tell which tab a process belongs to; its own task manager (`Shift+Esc`) does.
- **Click a program's name** to bring its window to the front. With several windows, each further click shows the next one. A program that only runs in the background has none.
- **The window button**, beside the camera, lists only programs with an open or minimized window, however little they use. Programs that only have an icon next to the clock are left out, and command-line programs appear as the terminal they run in.
- **SMALL PROCESSES** adds up all the smaller programs; right-click it and choose **Show all processes** to list them. **OTHER: NOT TIED TO A PROCESS** is what belongs to no program: Windows itself, memory that programs share, and similar. Together, the rows add up to the used part of the pies, apart from rounding. Right-click **OTHER: NOT TIED TO A PROCESS** and choose **What is this?** to ask your assistant about it.
- **What counts as small** can be changed in the settings (**Small process: CPU** and **RAM**). Which programs are listed follows at the next refresh.
- **Click a column heading** to sort by name or by any of the numbers. The dashed line marks 20% of the processor.
- **Only your own apps:** set **My apps folder** in the settings to the folder where your apps are, and a button with a person appears above the list. It shows only the programs that run from that folder, however little they use. A script run by a program installed elsewhere, such as `node`, is not included.
- **Search by name** in the field at the top of the table. The cross in it, or `Esc`, shows the whole list again. The total then counts only what was found; the pies still show the whole PC.
- **A frozen program**, one that does not respond, is red, and is listed however little it uses.
- **A red dot with a number** in the strip, after **RAM**, says how many processes are frozen. It can take about 10 seconds to appear. Click it to open the list.
- **Stop frozen processes:** while something is frozen, a red button above the list names it. After a question it stops only the frozen processes, not the others of the same program. Unsaved work in them is lost.
- **Above the CPU column**, **1s avg** or **10s avg** says over how long the values are averaged.
- **The hourglass**, pressed when the list opens, shows the average of the last 10 seconds and refreshes every 10 seconds. Release it to refresh every second.
- **The camera** pauses the list for up to a minute, so you can read it in peace. Click or press `Esc` to continue. Programs and processes that close before the list is refreshed, also between the hourglass's refreshes, turn grey and their names are struck through.
- **What is this?** Right-click a program or process and choose it: your web browser opens the assistant (claude.ai unless you choose another) with a question about it. Press Enter there to send it, if the site has not done so itself. The question holds the file's name, its description, the kind of process and its CPU and memory use, which go to that assistant's company like anything else you type there. It uses your own account on that site and the model selected there. The question also stays in your browser history.
- **What uses my CPU?** and **What uses my RAM?** Right-click a pie chart to ask in the same way, also for the GPU. The question names the eight programs that use most, with their figures.
- **Assistant** in the settings chooses whom these three **What …?** items ask: **Claude.ai** (the default), **ChatGPT**, **Google** (its AI Mode, which is not offered everywhere) or **None**, which hides them.
- **Only some frozen:** if some of a program's processes are frozen and others still work, the menu also offers to stop just the frozen ones. Afterwards the app says how many others are still running; they may have moved into **SMALL PROCESSES**.
- **To stop a program**, right-click it and choose **Stop**. In an opened program, this stops only the process you right-click. The app asks first, because unsaved work in that program is lost. It refuses to stop processes that Windows can't run without, and it can't stop programs that need administrator rights.

### More columns in a wide window

Click the **+** at the right end of the column headings, and the window becomes just wide enough for all columns, or as wide as your screen. The **−** that is there afterwards makes it as narrow as before. You can also drag the window wider, and the columns appear one by one. The text at the bottom of the window names those that are still hidden. For the two **GPU** columns, first tick **Show GPU use** in the settings; it is off by default.

![A wide process list with four pie charts and four columns with bars: CPU, RAM, GPU and GPU RAM. A Python script uses most of the graphics processor and its memory](images/processes-gpu.png)

*CPU, RAM, GPU and GPU RAM. Made-up programs*

| Column | Appears from about | What it shows |
|---|---|---|
| **GPU** | 1000 pixels | How busy the graphics processor is, with a pie chart for the whole PC |
| **GPU RAM** | 1200 pixels | How much graphics memory is in use, also with a pie chart |
| **File** | 1400 pixels, or 1000 without GPU | The name of the program's file |
| **Started by** | 1650 pixels, or 1250 without GPU | The Claude session behind the program, or else the program that started it |

These widths are for the normal text size and a Windows scaling of 100%. Larger text or scaling needs more room, and so does the button for your own apps.

![The process list in a very wide window with all columns: Process, File, Started by, CPU, RAM, GPU and GPU RAM. Two programs were started by Claude sessions: Build the sales dashboard and Add search to the web shop](images/processes-wide.png)

*All columns, in a very wide window. Click the picture to enlarge it. Made-up programs*

- **Started by** answers the question where a program came from. In the picture, the Claude session "Build the sales dashboard" runs the Python script that keeps the graphics processor busy. **Claude** stands out in the orange of its logo, and comes first if a program was started by several others, too. The column is empty if the starter has closed since, and for processes that the program started itself.
- **The GPU rows don't add up to their pies**, because programs share graphics memory, and a GPU has parts, such as for 3D and video, that work side by side. Each program counts the memory it shares, so the total of **GPU RAM** can be higher than its pie. For **GPU**, as in Task Manager, the busiest part counts, also in the total.
- **On a PC without a graphics card**, **GPU RAM** is the normal RAM that the built-in graphics borrow.
- **A dash (–) under GPU RAM** means that Windows reported an impossible amount for that program, more than there is. The total leaves it out.
- **With GPU use shown**, a program is also listed if it uses more than 1% of the graphics processor, even if it needs little else. While the setting is off, the app doesn't read any of this.

### Is the processor running at full speed?

A processor constantly changes its speed. Its **base speed** is what it is made to keep up during long, heavy work. It goes faster, often by far, while heat and power allow, and slower to save power while there is little to do. Point at the line below the pies to see what the present speed means:

| The note says | Meaning |
|---|---|
| **Fast: 1.9 times its base speed** | All is well |
| **Normal speed** | About the base speed, which is normal during long, heavy work |
| **Slower … to save power** | There is little to do. This is normal, too |
| **Slower … at the moment** | Busy and slow, but not for long enough to mean anything |
| **Held back** | At least half of the processor was busy, and yet it ran more than 5% below its base speed for at least 5 seconds. The note names the probable reason: heat, an energy-saving power mode or running on battery. Often Windows doesn't tell why |

Below that, the note lists the power mode, the battery, the power the processor uses and the temperature of the warmest sensor. Not every PC tells all of this; what is unknown is left out. The temperature is that of a sensor somewhere in the PC, not of each processor core.

The speed covers the same seconds as the rest of the list, and only the time in which the processor was working. In a window too narrow for the pies, it stands in the text at the bottom.

## See how many tokens you use

Click the **chart** in the strip or in the window's title bar. It shows the tokens (the pieces of text Claude reads and writes) that Claude Code used on this PC in the last 7, 14, 30 or 90 days:

![The Claude Usage view: buttons for 7, 14, 30 and 90 days and for tokens or dollars, the total, a card for each kind of tokens, bars for each model and for each category of sessions, a line chart by day and one by model and day](images/statistics.png)

*Tokens by model, by category and session, and by day. Categories and the switch to dollars appear with AI assistance*

- **7 days**, **14 days**, **30 days** or **90 days** at the top choose the period of all the numbers and charts. The app starts with 30 days.
- **The total**, and beside it a card for each of the four kinds of tokens: **Input**, **Output**, **Cache write** (text stored for reuse) and **Cache read** (stored text used again).
- **Choose what is counted:** click a card to leave its kind out of the total and all the charts, and click it again to include it. When the app starts, all are on except **Cache read**, which is usually by far the largest number but costs much less per token. At least one stays on.
- **By model** and **by session**, as bars in the colours of the cards. The line under the title names the kinds shown, in the same colours. A model you stopped using, or started using during these days, says so behind its name. Subagents count for their session. The 15 sessions that used most are listed, and the rest are added up in one line.
- **By day**, as a line chart. With one kind chosen, the line has that kind's colour. The shaded end is today, which isn't over yet, so the line usually seems to fall there.
- **By model and day**, right below it and with each day at the same place, with a line for each model: Haiku is dotted, Sonnet dashed, Opus solid and Fable thick. The newest version you used of each is blue, older ones are white (black in light colours). A dotted vertical line marks where a newer version replaced an older one.
- **Over time**, at the end: a timeline that shows when you worked on what, with the days at the same places as in the line charts. The blocks of a session stand on the days you used it, and a thin line connects them across the days without use, for example if you resumed it some days later. Their height is the average of the days with use, so their area stands for everything the session used: low blocks over many days are light, steady work, and a single high one is a busy day. The length shows days, not hours: a block of one day means that the session was active that day, even if only for a few minutes. The blocks have the colours of the cards. Only the biggest sessions are shown: as many as together make up at least 80% of the total, but at most 30. The text at the top says how much of the total they are.

![The timeline: a row for each category with blocks in three colours on the days it was used, some of them connected by a thin line, and buttons to switch between categories and sessions](images/timeline.png)

*The timeline at the end of the view, here by category*

Point at a bar, at the lines of a chart or at a row of the timeline for the exact numbers.

The numbers come from the logs Claude Code keeps on your PC. It deletes old logs after some weeks (30 days unless you changed it), so once a day the app saves the numbers in files of its own, one for each month, also if you don't open this view. They stay there for good. What Claude Code had deleted before the app first saved the numbers is not counted, so at first the longer periods may be partly empty; the view then says on which day the numbers start. The very first time, reading all the logs can take some seconds or longer.

### Let Claude group the sessions and work out the cost

This is off until you tick **AI assistance in Claude Usage** in the settings. It uses your own Claude Code and counts against your plan. It needs the command-line version, `claude.exe`; the app tells you if it can't find it. Claude is asked only when you click one of these:

- **Categorize** lets Claude Haiku sort the sessions by the project they worked on, such as *Web shop development*, even if they were started in a folder that holds many projects. The view then shows a bar per category; click one to see its sessions as thin bars below it, or switch to **By session** to see all sessions in one list. New sessions wait under **Not categorized yet** until you click again. A session keeps its category until you click **Recategorize all**.
- Once there are categories, the **timeline** at the end of the view shows them instead of the sessions, in the order in which you began to work on them, with the same limits. **By category** and **By session** above it switch between the two.
- **$ Cost** shows dollars instead of tokens, and a table with the prices of each model below the cards. Amounts are in whole dollars; **<$1** means less than one:

![The same view in dollars: a note about the prices, the estimated cost in total, a table with the prices of each model, and the same charts](images/statistics-cost.png)

*The same sessions in dollars*

**To name or group things your way**, write it in **Category wishes** in the settings, for example: *Put everything about cooking, whatever the dish, into "Recipes"*. Then click **Recategorize all**.

**About the dollars:** Claude Haiku reads the prices from [Anthropic's pricing page](https://platform.claude.com/docs/en/about-claude/pricing) the first time you click **$ Cost** each day, and again if you have used a model that has no price yet. They are an estimate at that day's API list prices, also for earlier use. **–** instead of an amount, or a gap in a line, means that the price isn't known, not that it was free. On a subscription plan you don't pay them. Extras such as fast mode or web searches are not counted. **Cache read** is left out until you click its card.

## See and switch your skills, agents, plugins and MCP servers

Claude Code can be extended in four ways, and it is easy to lose track of what you have:

- **Skills** are instructions that teach it a task, such as writing release notes your way.
- **Agents** are helpers that Claude can start for a part of its work, such as proofreading a text.
- **Plugins** are packages that can bring skills, agents and more.
- **MCP servers** give it more tools, such as access to a database, a website or your browser. Some are programs on your PC, others run online. (MCP is short for Model Context Protocol.)

Click the **puzzle piece** in the strip or in the window's title bar to see them all. The four large buttons at the top right choose what is listed:

![The Extensions view with skills: buttons for skills, agents, plugins and MCP servers, a button to choose between all projects and one folder, buttons for all skills, those on and those off, a search field, and the skills in groups by origin, each with its description, a coloured dot for when it was last used and the choice between on, name only, typed only and off](images/skills.png)

*Skills grouped by where they came from. The choices at the right appear only if you allow them*

- **The groups** say where something came from: created by you, copied from others, without a recorded origin, from plugins, from your claude.ai account or built into Claude Code. Plugins of others are grouped by the marketplace they were installed from. Click a heading to close or open its group.
- **Created by me** lists what has you as its author. For that, enter **My author name** in the settings, see [Which ones are yours](#which-ones-are-yours).
- **All**, **On** and **Off** choose what is listed, and the search looks in names, descriptions and sources.
- **Point at the small ⓘ** for the full description, the source and more. Right-click a line to open its folder.
- **What the settings mean,** the larger ⓘ below the four buttons, explains On, Off and the other choices.
- **"Also in"** marks a skill that is there twice, for example your own and one from a plugin.

**To switch them on and off**, first tick **Switch extensions on and off** in the settings.

### Skills

You can set each of your own and copied skills to one of the four states Claude Code knows:

| Setting | Can Claude use it by itself? | Can you type its name? |
|---|---|---|
| **On** | Yes | Yes |
| **Name only** | Yes, but it sees only the name, not the description. That leaves more room for your conversation, but Claude may not notice when the skill fits | Yes |
| **Typed only** | No | Yes |
| **Off** | No | No |

In a narrow window, the four are in a menu. Sessions already open notice a change, too.

**The coloured dot** beside each skill shows when it was last used, whether Claude started it or you typed its name. That helps you find skills you could switch off. Point at the dot to read it in words, such as "Used 3 days ago".

| Dot | Meaning |
|---|---|
| 🟢 Green | Used today. The longer ago, the more yellow it gets |
| 🟡 Yellow | Used about 30 days ago |
| 🔴 Red | No use in the last 30 days is recorded. A skill that is new or was never used is red, too |

Skills of plugins, from claude.ai and built into Claude Code are only shown: plugins are switched as a whole, and the others on claude.ai or not at all here.

### Agents

![The Extensions view with agents: each with its model, what it is for and the choice between on and off](images/agents.png)

*Agents, with the model each one uses. Made-up examples*

Every agent can be on or off, also those of plugins and those built into Claude Code. While one is off, Claude can't start it. Behind the name stands the model it uses, if that is not simply the one of the session, and the ⓘ lists the tools it may use.

### Plugins

![The Extensions view with plugins: each with its version, what it adds to every session and the choice between on and off](images/plugins.png)

*Plugins, with the tokens they add to every session. Made-up examples*

- **On or off** counts for everything in the plugin: its skills, agents, servers and automatic actions. Sessions already open follow after you type `/reload-plugins` in them.
- **"Runs by itself"** marks plugins that do something without being asked, for example whenever a session starts. The ⓘ says when, and lists everything in the plugin.
- **The number of tokens** is what the plugin adds to every session while it is on, as Claude Code estimates it. It appears after some seconds.
- **The built-in plugins** are parts of Claude Code itself. One of them, **Privacy**, can only be switched for all projects.

### MCP servers

![The Extensions view with MCP servers: each with the number of its tools, what it adds to every session, how many copies are running, a coloured dot for when it was last used and the choice between on and off](images/servers.png)

*MCP servers, with their size and use. Made-up examples*

- **Added for all projects** are the servers in Claude Code's own list. They get there with `claude mcp add --scope user` or by a setup program. The other groups are the servers of plugins, those from your claude.ai account and those built into Claude Code.
- **Copies and memory:** every session starts its own copy of a server that runs on your PC. "2 running, 84 MB" says how many there are at the moment, and how much memory they use together. For a server that runs online, you see its website instead.
- **The number of tokens** is about how much the server adds to the start of every session: the names of its tools and what it tells Claude about itself. It is an estimate. A **+** means that it is more, because Claude also gets the full descriptions of some tools from the start.
- **The coloured dot** shows when a tool of the server was last used, with the same colours as for skills. It appears after some seconds. The ⓘ lists all tools, how often the server was used and which tools were used most.
- **Orange words** below a name say what is wrong with a server, for example that it did not answer in the last session or needs you to sign in.
- **Check connections** asks Claude Code to connect to every server once and to say which ones don't answer. That starts servers on your PC for a moment and contacts those online, so it happens only when you click. It doesn't check the servers built into Claude Code.
- **On or off** counts for new sessions. Those already open keep their servers until they end. While **claude-artifacts** is off, Claude may still publish pages with another tool of its own.

Servers that belong to a single project appear under **Added for this folder** when you choose its folder after **Applies to**. To add a server, remove one or sign in to one, use `claude mcp` or type `/mcp` in a session.

### Which ones are yours

Skills, agents and plugins can name their author. Enter your name as **My author name** in the settings, exactly as it stands there, and everything by this author is listed under **Created by me**. Capital letters make no difference.

| | Where the author stands |
|---|---|
| **Skill or agent** | At the top of its file, under `metadata`: `author: your name` |
| **Plugin** | In its `plugin.json`, as `author`. It also counts for the skills, agents and MCP servers in the plugin, unless they name another author |
| **MCP server** | There is no official place for it. Those in your own plugins are recognised. For others, you can add `"author": "your name"` to the server's entry in Claude Code's list by hand |

What names another author or a source is listed under **Copied from others**, and what names neither under **Origin not recorded**. As long as **My author name** is empty, nothing is listed as yours. The words `source: original` have no effect.

### For all projects or only one folder

The button after **Applies to**, at the top, says where the settings count. It always starts with **All projects**. Click it to choose the folder of an open session or one you used recently.

- **A folder's own settings win** over those for all projects. Agents and MCP servers are the exception: a folder can switch more of them off, but not switch on what is off for all projects. Claude Code's `/skills` command saves its choices in the folder, too. What you switch off with `/mcp` in a session is kept elsewhere: the app shows it, but only `/mcp` can change it. The list says how many own settings a folder has.
- **In a folder,** a filled choice is the folder's own, and an outlined one comes from all projects. **Reset** takes the folder's own setting away, so that the one for all projects counts again. An agent or server needs no **Reset**, because **On** does that.
- **With All projects chosen,** blue text behind a name says in which folder it is set differently, such as "off in D:\Projects\Web shop".
- **Only sessions started in exactly that folder** use its settings, not those started in a folder inside it.
- **If you use Git,** the app tells you when your settings in the folder could end up in a commit by accident.

**Good to know:** skills and agents that belong to a single project are not shown. The built-in skills, agents and servers are listed as your newest sessions named them, so these groups can be incomplete or slightly out of date.

## Check the tray icon

Even with the window and the strip out of sight, the round icon next to the clock keeps you informed. If you don't see it, look behind the `^` arrow.

**The colour** shows what matters most right now. If several apply, the one higher in this list wins:

- 🟠 **Orange**: a session needs your approval or an answer
- 🔴 **Red**: a session was stopped by an error or a usage limit, and you haven't gone to it yet
- 🟢 **Green**: at least one session is working
- 🟡 **Yellow**: only subagents are running
- ⚪ **Grey**: nothing is running and nothing needs you

**The number** shows how many sessions are working, whatever the colour of the icon. For example, an orange icon with the number 3 means that three sessions are working while another one needs you. There is no number if no session is working.

Point at the icon to see all the counts: open sessions, how many of them are working, need you or were stopped, and running subagents. Click it to open the window, or right-click it for a menu where you can also go to the session that needs you, collapse the window to the strip, hide the strip or exit the app.

**Hide strip** has a tick while it is on, also after a restart. You can still open the window then, and collapsing it leaves only the icon.

**Exit** in this menu is the only way to end the app. The window has no close button, and `Alt+F4` only collapses it.

## Notice errors and usage limits

A session that has hit a usage limit looks much like one that has simply finished its work. In Vital Signs Strip it turns red and shows the reason, and for a usage limit also the time it resets.

The red button disappears once you have gone to the session. When the limit is over, it comes back to remind you that the work can continue.

![Vital Signs Strip window with a red button that says: 5-hour limit, resets at 19:00](images/usage-limit.png)

*Two sessions stopped by the 5-hour limit, with the time it resets*

## Start new sessions and reopen closed ones

**+ New session** offers the last seven folders you used and your default folder, and starts Claude there in a new Windows Terminal window with PowerShell 7.

**↺ Reopen session** lists the last seven sessions you closed, so you can continue one without searching for its folder or session ID. Closed sessions of the desktop app are not in this list; you can open them again in the desktop app itself.

![The Reopen session menu with a list of recently closed sessions, their folders and when they were closed](images/reopen-session.png)

*Recently closed sessions are one click away*

## Turn session sounds on and off

Vital Signs Strip makes no sounds and shows no Windows notifications itself, but it works together with the [sound-and-toast](https://github.com/avatorl/forclaude-plugins/tree/main/plugins/sound-and-toast) plugin for Claude Code. The plugin plays a sound when Claude finishes, needs your approval, asks a question or hits an error. It also shows a Windows notification if Claude is still waiting for you.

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

Click the gear to open the settings. They fill the window. Click the gear again, or press `Esc`, to go back to where you were. Every change is applied and saved at once.

![The settings page with colours, text size, glass, shortcuts, default folder, author name, category wishes and other options](images/settings.png)

| Setting | What it does |
|---|---|
| **Colours** | Dark, light or the same as Windows |
| **Text size** | Larger or smaller text, from 12 to 20, also with `Ctrl` and `+` or `-`. With larger text the window can't be made quite as narrow, so that nothing is cut off |
| **Glass** | How much of the blurred desktop shines through. 0% is solid. Windows mixes grey and a fine grain into this effect, so for a clean dark window, choose 0% |
| **Shortcuts** | Which two [keyboard shortcuts](#keyboard) work in any program, or none |
| **Default folder** | The folder that is always offered for a new session |
| **Keep ended agents** | How long a subagent stays in the list after it has ended: 0 to 60 minutes, or **Unlimited**, which keeps it for as long as its session is open |
| **Small process: CPU** and **RAM** | Below both of these limits, a program counts as small in the [process list](#see-what-is-using-your-pc) |
| **Assistant** | Whom the **What …?** items in the process list ask: Claude.ai, ChatGPT, Google or None |
| **Start with Windows** | Opens the app as the strip when you sign in. You can also switch this off in Task Manager under **Startup apps**. If you move the app to another folder, tick it again |
| **Keep space for the strip** | Reserves a band at the top of the strip's monitor, so that maximized and new windows start below the strip instead of behind it. If the strip of my ChromeMedia app is on the same monitor with the same setting, both strips share one band. With or without this setting, the two strips never cover each other. The band stays while the full window is open, and goes when you choose **Hide strip** in the menu of the round icon next to the clock |
| **Always on top** | Keeps the window in front of other windows |
| **My apps folder** | The folder with your own apps, for the button that lists only those. **Clear** removes the button |
| **My author name** | Your name as it stands in the metadata of your own skills, agents and plugins. The [Extensions view](#which-ones-are-yours) then lists them under **Created by me** |
| **AI assistance in Claude Usage** | Lets [Claude Usage](#see-how-many-tokens-you-use) ask Claude to group your sessions and to look up model prices. While it is off, nothing is sent |
| **Show GPU use** | Adds the graphics processor and its memory to the [process list](#see-what-is-using-your-pc) in a [wide window](#more-columns-in-a-wide-window). While it is off, they are not measured |
| **Category wishes** | Your own wishes for naming and grouping sessions in Claude Usage. Shown with AI assistance |
| **Switch extensions on and off** | Lets you switch skills, agents, plugins and MCP servers in the [Extensions view](#see-and-switch-your-skills-agents-plugins-and-mcp-servers). This changes one entry in Claude Code's settings, for all projects or for the folder you choose. While it is off, the view only shows them |
| **Collapse after switching to a session** | Collapses the window to the strip when you go to a session |

The version number is in the top right corner of the settings. Click it to open this page in your browser.

**CPU and memory usage** of the whole PC are always shown. They are handy when many sessions are running at once. It's not just the Claude sessions themselves that use them, but also the tools they run and the apps they build and test. The numbers turn orange from 75% and red from 90%. If the memory is nearly full, closing sessions or programs you don't need frees some. Task Manager may show a different CPU number, often a higher one, because it also takes the processor's [current speed](#is-the-processor-running-at-full-speed) into account.

![Vital Signs Strip window in light colours](images/light-theme.png)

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
| `B` | Go to Claude's tab in Chrome, for the chosen line with a globe (while the window is in use) |
| `Esc` | Continue a paused process list, empty the search field, close the settings, or collapse to the strip |
| `Backspace` | Go from the process list, Claude Usage or Extensions back to the sessions, or close the settings |
| `Tab` | Go to the next button, card or list. A frame shows where the keyboard is |
| `↑` `↓`, `Page Up` `Page Down`, `Home` `End` | In the process list and Extensions, go to another line |
| `→` and `←` | In the process list, show a program's single processes, and hide them again. In Extensions, open and close a group |
| `Enter` | Go to the chosen session, bring the chosen program's window to the front, or open a category |
| `Space` | In Extensions, change the chosen line to the next setting, if you allowed it in the settings |
| Menu key or `Shift+F10` | In the process list and Extensions, the same menu as a right click |
| `Ctrl` and `+`, `-` or `0` | Larger, smaller or normal text |

The two shortcuts for any program can be changed to `Ctrl+Shift+F12` and `Ctrl+Shift+F11`, or switched off.

## Private and lightweight

- **It only reads,** unless you allow one exception. The app looks at the files that Claude Code already keeps on your PC. It never changes them, except for one entry in Claude Code's settings when you [switch a skill, agent, plugin or MCP server](#see-and-switch-your-skills-agents-plugins-and-mcp-servers), which is possible only after you tick it in the settings. Otherwise it doesn't affect your running sessions. The only thing it can stop is a program that you choose to stop in the [process list](#see-what-is-using-your-pc), after you confirm.
- **It sends nothing over the network by itself.** Your sessions stay on your PC. If you click **Check connections** in the list of MCP servers, Claude Code connects to your servers once. If you click **Categorize** or **Recategorize all** in Claude Usage, the titles of your sessions, the names of the folders they started in and worked in, and your **Category wishes** go to Anthropic. **$ Cost** sends the model names and reads one page of platform.claude.com, once a day and again when a new model appears. Only when you click a **What …?** item in the process list does it open your browser with a question that names the programs and their CPU and memory use. Set **Assistant** to **None** to remove those items.
- **In Chrome it only looks at the row of tabs,** and only if a running session has used Chrome: the names of the tabs and groups, never the pages. It keeps none of that. Only a click on the globe changes something there: it opens Claude's tab.
- **In Windows Terminal it only looks at the row of tabs:** their titles and their colours, never the text below. For the colours, Windows draws the upper edge of the terminal's window for the app. That picture is never saved and is gone after a few milliseconds.
- **It doesn't use up your Claude limits by itself.** Only **Categorize**, **Recategorize all** and **$ Cost** ask Claude, through your own Claude Code.
- **It is made to run all day,** with low processor and memory use.

What the app stores on your PC is listed under [Technical details](#what-the-app-stores-on-your-pc).

## If something doesn't work

| Problem | What to do |
|---|---|
| The window is gone | Click the round icon next to the clock, or start the app again |
| The strip is gone | Right-click the round icon next to the clock. If **Hide strip** has a tick, choose it to bring the strip back |
| A keyboard shortcut does nothing | Another program may be using it. Choose the other pair in the settings |
| Clicking a session shows the terminal but not the right tab | The app recognises a tab the first time it sees the session's name as the tab's title. This fails if two tabs have the same title, or if you renamed the tab before that |
| A session doesn't show the colour of its tab | The app first has to recognise the tab, see the line above. While the terminal is minimized or in full screen, a new colour can't be seen. With your own theme for Windows Terminal that colours all tabs, the colours in the list can be wrong |
| Clicking a session only shows a message | The session runs neither in Windows Terminal nor in the Claude desktop app, but for example in an editor. See [which terminals and shells work](#which-terminals-and-shells-work) |
| A session is missing from the list | It may run in WSL or on another computer, which the app [can't see](#which-terminals-and-shells-work), or use another Claude folder, see [Limitations](#limitations) |
| Clicking a desktop session opens the app but not that session | Pick the session in the app yourself, and check for updates of both apps. The link that opens a session belongs to the desktop app and may change |
| A session uses Chrome, but a click on the globe doesn't find its tab | An update of Chrome or of the extension may have changed the names the app looks for. Look in Chrome for the group of tabs called *Claude* |
| A program in the process list won't stop | It runs with administrator rights, or Windows needs it. Use Task Manager if you have to |
| The strip covers something | Drag it aside, or right-click the round icon next to the clock and choose **Hide strip** |
| The app says that something went wrong, or closes with a message | Start it again if it closed. The details are in `errors.log`, see [What the app stores on your PC](#what-the-app-stores-on-your-pc) |
| The app says that a file with your settings or categories is damaged | It goes on without them. Before it saves new ones, it copies the damaged file to one with `.damaged` at the end of its name |

If you find another problem or have an idea for a new feature, please [open an issue](../../issues).

## Limitations

- Claude Code sessions in WSL, in containers or virtual machines, on other computers or in the cloud are [not shown](#which-terminals-and-shells-work). Neither are ordinary chats in the Claude desktop app, only sessions from its **Code** tab.
- The app watches one Claude folder: `.claude` in your user folder, or the one named in the environment variable `CLAUDE_CONFIG_DIR` when the app starts. Sessions that use another folder, and those of other Windows users on the same PC, are not shown.
- The app can't warn you before you reach a usage limit. It only knows about a limit once a session has hit it.
- The globe works with Google Chrome only, not with Edge or other browsers.
- Claude Code's files are not an official, documented format. A future version may change them, and the app may then need an update.

## Technical details

### How it works

While Claude Code runs, it keeps notes on your PC: which sessions are open, and what each one does. Once a second this app looks at those notes (in the `.claude` folder of your user folder) and shows what it finds. Once a day, and while Claude Usage is open, it also adds up the token numbers in the conversation logs and counts the calls of MCP servers. The list of MCP servers does that, too. The app opens all of these files for reading only. When you open the Extensions view, it also reads the headers of the skill and agent files, Claude Code's lists of plugins and, from its file `.claude.json` in your user folder, when each skill was last used, which MCP servers are set up and which of them are off in a folder. The settings of a server can contain passwords and keys. The app shows and keeps none of them: it takes only the server's name, its author if there is one, its website and its command, and uses the command only to find the running copies. What a server's tools are called and whether it could connect comes from the beginning of the newest conversation logs. Nothing else in `.claude.json` is used. While you look at the plugins, it runs Claude Code's own commands `claude plugin list` and `claude plugin details`, because only Claude Code knows its built-in plugins and the token numbers. The button **Check connections** runs `claude mcp list`. None of these commands asks Claude a question or uses tokens. When you click a session of the desktop app, it asks Windows to open that app's own link to the session (`claude://…`).

If the notes say that a session has used Chrome, the app also reads the names of Chrome's tabs, through the same Windows service that screen readers use. The sign that Claude's extension puts in front of its group (⌛, 🔔 or ✅) tells what is going on, and the titles of the tabs, which are in Claude Code's notes as well, tell which session the group belongs to. This runs on a thread of its own, so a busy Chrome can't slow down the list.

Windows Terminal doesn't tell other programs which colours its tabs have. So while the list of sessions is open, the app asks Windows for a picture of the row of tabs, which also works if the terminal is covered by other windows. It compares one line of points above the titles with the last look. Only if that line has changed does it ask the terminal for the places of its tabs and read their colours. A tab that is not selected is drawn paler, and the app calculates the real colour from that.

The app is written in C# with .NET 10 and WPF, and uses no other packages. For the process list it asks Windows which programs are running and how much processor time and memory each has used. While the strip or the sessions are shown, it does that every 10 seconds, so that the list has values as soon as you open it. The speed of the processor, its power and the temperature come from Windows' performance counters, and the power mode and the battery from Windows' power functions, at the same pace. Nothing of this is measured while the app is only an icon in the tray or the PC is locked. While it is locked, the app also looks for sessions only once a minute. When the app starts as the strip, it prepares the full window out of sight, so that the first click opens it quickly.

### What the app stores on your PC

- **Its settings**, with the positions and sizes of the window and the strip, **My author name**, your **Category wishes** and the model prices it last read, in `%APPDATA%\VitalSignsStrip\settings.json`. You can delete it while the app is closed to go back to the normal settings.
- **The categories of your sessions**, only after you click **Categorize**, in `%APPDATA%\VitalSignsStrip\categories.json`.
- **Your token use**, in `%APPDATA%\VitalSignsStrip\usage`, one file for each month, such as `2026-12.json`: for each day, session and model the number of messages and tokens, with the session's title, the folder it started in and the names of the project folders it worked on, and for each day how often each tool of an MCP server was called. Nothing you or Claude wrote is in there, though a title can hint at it. The app never deletes these files. If you delete the whole folder, it is filled again from the logs that still exist.
- **An error log**, only if an unexpected error occurs, in `%APPDATA%\VitalSignsStrip\errors.log`: when it was and the technical details, which can contain the names of files and folders. It holds nothing you or Claude wrote, stays below about 200 KB and is never sent anywhere. You can delete it at any time.
- **What you switch in Extensions**, only if you ticked **Switch extensions on and off**: the entry of a skill under `skillOverrides`, of a plugin under `enabledPlugins`, the name of an MCP server under `deniedMcpServers`, or a rule such as `Agent(Explore)` under `permissions` and `deny`, in Claude Code's own `settings.json` or, for one folder, in `.claude\settings.local.json` in that folder. The rest of the file stays as it is. The file as it was before the last change is kept in `%APPDATA%\VitalSignsStrip`, as `claude-settings-before-switch.json` or, for a folder, `claude-folder-settings-before-switch.json`. It is a full copy, so if you keep passwords or keys in Claude Code's settings, they are in it, too.
- **A copy of a damaged settings, category or usage file**, with `.damaged` at the end of its name, so that nothing in it is lost for good.
- **An entry in your Windows startup list**, only if you tick **Start with Windows**. Unticking removes it again. An entry that the app made under its earlier name, Claude Session Monitor, is replaced once.
- **The sound setting of the `sound-and-toast` plugin**, the Windows user variable `CLI_SOUND`, only if you click the sound button.
- **A few helper files of .NET** in `%TEMP%\.net`, which .NET unpacks the first time the downloaded app starts.

### Building it yourself

You need Windows 11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). In the project folder, run:

```
dotnet build -c Release
```

This creates `bin\Release\net10.0-windows\VitalSignsStrip.exe` for use on this PC. To make the single file for other PCs, which has .NET built in, run:

```
dotnet publish VitalSignsStrip.csproj -c Release -r win-x64 --self-contained -o publish
```

## Licence

[MIT](LICENSE). This is an independent project, not made or endorsed by Anthropic. Claude is a trademark of Anthropic.

More about the app: [Claude Session Monitor: Keep Track of All Your Claude Code Sessions](https://www.powerofbi.org/2026/12/24/claude-session-monitor/) on powerofbi.org, written when the app still had its earlier name.

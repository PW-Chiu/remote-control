**English** | [中文](README.zh-TW.md)

# Remote Control — Lightweight Remote Desktop

A small AnyDesk-style remote desktop made of just two programs. **No runtime to install** (it uses the .NET Framework 4.8 built into Windows), and the source compiles with the `csc.exe` that ships with Windows.

| Program | Runs on | What it does |
|---|---|---|
| `RCHost.exe` | **Remote PC** (the one you control) | Runs in the background with a tray icon. While idle it only listens on a port (about 1–2 MB RAM, 0% CPU); screen capture starts only when someone connects |
| `RCClient.exe` | **Your PC** (the controller) | Open it when needed, enter IP + password and connect |
| Web client | iPad / phone | No app needed: open the remote PC's address in Safari (requires Tailscale) |

Features: GPU screen capture (DXGI), encrypted connection, automatic copy & paste (text and pictures) between the PCs, file transfer, **connecting before Windows sign-in**, remote lock / restart / Ctrl+Alt+Del, waking a sleeping PC, remote sound (hear the remote PC), remote microphone, privacy mode (remote screen goes black), black-screen standby after disconnect, automatic lower resolution on slow networks, wake alerts via Telegram with a face-picked camera photo, **Linux SSH sessions (MobaXterm-style: file panel + terminal)**, Chinese / English UI.

> Requirements: Windows 10 / 11 (.NET Framework 4.8, built in since Windows 10 1903). Privacy mode needs Windows 10 2004 or later.

## What you need

| Item | Purpose | Required? | Download / install |
|---|---|---|---|
| **Remote Control** | Host + client | Required | [Download `RemoteControl-Setup.exe` from the latest Release](https://github.com/PW-Chiu/remote-control/releases/latest) |
| .NET Framework 4.8 | Runtime | Built into Windows 10 1903 and later; only older systems need it | [Microsoft download](https://dotnet.microsoft.com/download/dotnet-framework/net48) |
| **Tailscale** (Windows) | Reach the remote PC from anywhere without router setup | Strongly recommended (install on both PCs) | [Tailscale download](https://tailscale.com/download/windows) |
| **Tailscale** (iPad / iPhone) | Web client on iPad | Required for iPad control | [App Store](https://apps.apple.com/app/tailscale/id1470499037) |
| Tailscale (Android / Mac) | Other devices | Optional | [Tailscale for all platforms](https://tailscale.com/download) |
| **Telegram** | Receive wake alerts and camera photos | Only for wake alerts | [Get Telegram](https://telegram.org/apps), create a bot: [@BotFather](https://t.me/BotFather) |
| **VB-Audio Virtual Cable** | Send your microphone to the remote PC | Only for the remote microphone (install on the remote PC) | [VB-Cable website](https://vb-audio.com/Cable/) |
| Camera (webcam) | Photos when woken | Only for wake-alert photos (remote PC) | A built-in laptop camera is fine |

### Setup steps

**Tailscale**
1. Install Tailscale on the remote PC, your PC (and iPad), and **sign in with the same account** (Google / Microsoft / GitHub all work).
2. The remote PC's Tailscale icon shows its IP (`100.x.x.x`); connect to that IP from the client.
3. In the [Tailscale admin console](https://login.tailscale.com/admin/machines), choose "Disable key expiry" for the remote PC so it does not drop off when the key expires.
4. On iPad, Tailscale is a VPN: turn the connection on in the app before use.

**Telegram bot (wake alert) tutorial**

When the remote PC is in "black-screen standby after disconnect" and someone touches its keyboard or mouse, it takes photos with the camera and sends them to your Telegram. The bot is created by you, belongs only to you, and is free.

*Step 1: Create the bot (in Telegram on your phone or PC)*
1. Install and sign in to [Telegram](https://telegram.org/apps).
2. Open [@BotFather](https://t.me/BotFather) with this link, or search for `@BotFather` in Telegram. **Choose the official account with the blue check mark** — search results contain many look-alike fake accounts (such as `@BotFathr`).
3. Press Start, then send:
   ```
   /newbot
   ```
4. BotFather asks two questions:
   - **Display name**: anything, e.g. `My PC Alerts`.
   - **Username**: letters, digits or underscores, and it **must end with `bot`**, e.g. `my_pc_alert_bot`. If it is taken, try another.
5. BotFather replies with a message starting with `Done!`. Under the line `Use this token to access the HTTP API:` is a string like `1234567890:AAH...` — that is the **bot token**. Copy it.

> ⚠️ The token is the bot's password: **paste it only into the remote PC's settings window — never send it to anyone or paste it into chats or web pages**. If it leaks, send `/revoke` to @BotFather and pick your bot to get a new token (the old one stops working immediately), then paste the new one into the settings window.

*Step 2: Talk to your bot*
1. Tap the `t.me/your_bot_username` link in BotFather's message (or search for the username) to open your bot.
2. Press Start. **Do not skip this**, otherwise the bot does not know who to message.

*Step 3: Set it up on the remote PC*
1. Find the RCHost icon in the remote PC's tray (bottom-right; you may need to click `^`), right-click → "**Wake notification (Telegram)...**".
2. Paste the token into "Bot token" (tick "Show" to check it).
3. Make sure "Take photos when woken" is ticked (untick it for text-only alerts).
4. Click "**Link bot**": on success Telegram receives "✅ Remote Control (PC name) is linked".
   - If it says "Found bot ..., but it has not received your message yet": go back to Telegram, press Start or send any message to your bot, then click "Link bot" again.
5. Click "**Test**": the camera light turns on for about 3 seconds and Telegram receives one test photo.
6. If everything looks fine, click "**Save**".

*How it works afterwards*
- When you disconnect with "Keep remote screen black after disconnect" ticked (or use "Black screen now" from the tray icon), the remote PC goes into standby. The first time someone touches the keyboard or mouse, the camera **starts a ~3-second burst right away** (first frame in about 0.5 s). Like a Live Photo, it keeps a dozen candidate frames from the burst, uses Windows' built-in face detection to find the frames with a clear frontal face, and sends you **the single sharpest one with the largest face**. If no face is found, the sharpest frame is sent. A person walking by is much more likely to be captured clearly, facing the camera.
- **One alert per standby**: the next alert is only sent after the PC enters standby again. Reconnecting remotely yourself does not trigger an alert.
- If the network is down, it retries for a few minutes.
- To turn it off: click "Turn off" in the same window.

*FAQ*
- **No photo, only text, or a camera error**: on the remote PC open Windows Settings → Privacy (& security) → Camera and turn on "Allow apps to access your camera" and "Allow desktop apps to access your camera". Also make sure no other app (video call etc.) is using the camera.
- **Link failed with `(401)` / Unauthorized**: the token is wrong or was revoked; copy the full token again.
- **Link failed: cannot connect**: the remote PC cannot reach `api.telegram.org`; check the network or firewall.
- **Photo too dark or backlit**: faces are brightened automatically, but avoid pointing the camera straight at a window or strong light.
- The token is stored encrypted with Windows DPAPI in `%LOCALAPPDATA%\RemoteControl\telegram.dat`; only that Windows user on that PC can decrypt it.

**VB-Audio Virtual Cable (remote microphone)**
1. On the **remote PC**, download the Windows zip from the [VB-Cable website](https://vb-audio.com/Cable/) and extract it.
2. Right-click `VBCABLE_Setup_x64.exe` → "Run as administrator" → Install Driver → restart.
3. No need to change the default microphone: it switches automatically when you turn "Mic: ON" in the "Privacy / Sound" menu of the RCClient toolbar.

---

## 1. Get the programs

**Option A: one-click installer (recommended)**: download **`RemoteControl-Setup.exe`** from [Releases](https://github.com/PW-Chiu/remote-control/releases/latest) and run it. Tick what this PC is:
- **Controller**: you use this PC to control other PCs and Linux. Installs `RCClient` with a desktop and Start menu shortcut "Remote Control".
- **Host**: other PCs / the iPad connect to this PC. Asks for administrator rights once, then does everything in "3. Install the host" below (password, autostart, firewall).

Running a newer `RemoteControl-Setup.exe` later updates in place and keeps your password and settings. Everything goes to `%LOCALAPPDATA%\RemoteControl`.

**Automatic updates (from v1.5.0)**: a PC with the host installed checks the latest GitHub release every 6 hours. A new version is downloaded and its publisher signature is checked; only a correctly signed installer is installed, and only while nobody is connected (the controller on the same PC is updated too). Results go to `host.log`. Turn it off, or check now, from the tray icon's menu. Versions before v1.5.0 need one manual install first.

The zip (`RemoteControl-*.zip`, with `Host` and `Client` folders) is still on the Release page if you prefer it.

> The programs are not code-signed, so Windows may show "Windows protected your PC": click "More info" → "Run anyway". If the zip is blocked, right-click it → Properties → tick "Unblock" before extracting.

**Option B: build it yourself**: no Visual Studio needed. Download the source and run in PowerShell inside the project folder:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

This produces:
- `dist\Host\` — remote PC (`RCHost.exe`, `install-host.cmd`, `uninstall-host.cmd`)
- `dist\Client\RCClient.exe` — client
- `dist\RemoteControl-Setup.exe` — one-click installer (contains all of the above)

## 2. Install Tailscale first (on both PCs)

If the remote PC is behind a router (most home networks are), the easiest way is to install [Tailscale](https://tailscale.com/download) on both PCs (see "What you need" above) and sign in with the same account. They can then reach each other via the `100.x.x.x` Tailscale IP **without port forwarding**. The iPad web client also requires Tailscale.

Without Tailscale: the remote PC needs a fixed public IP, and the router must forward TCP 5960 to the remote PC's LAN IP.

## 3. Install the host (remote PC)

With `RemoteControl-Setup.exe`: run it on the remote PC and tick **Host**; it does steps 1–2 below for you.

Or with the zip:
1. Copy the whole `Host` folder (download) or `dist\Host` (self-built) to the remote PC.
2. Double-click `install-host.cmd` (asks for administrator rights):
   - Set the port (default 5960) and password (at least 8 characters, 12+ recommended)
   - Installs to `%LOCALAPPDATA%\RemoteControl`
   - Starts automatically with administrator rights after Windows sign-in (so admin windows can be controlled remotely)
   - Adds a Windows Firewall rule
3. Restart once after the first install (so the black screen can also cover the Start menu).
4. The remote PC must be **on, signed in to Windows, and must not sleep** — follow "4. Disable sleep" below.

## 4. Disable sleep (required on the remote PC)

RCHost asks Windows not to sleep while it runs, but you should still change the power settings. Search "PowerShell" in the Start menu → right-click → "Run as administrator", and run these one by one:

```powershell
# Never sleep when plugged in
powercfg /change standby-timeout-ac 0
# Never sleep on battery (skip on desktops)
powercfg /change standby-timeout-dc 0
# Never hibernate
powercfg /change hibernate-timeout-ac 0
powercfg /change hibernate-timeout-dc 0
```

### Modern Standby PCs (S0) need one more step

Check whether the PC uses Modern Standby:

```powershell
powercfg /a
```

If the first section lists "**Standby (S0 Low Power Idle)**", it is a Modern Standby PC. On these PCs (most recent laptops and some new desktops) **turning off the display puts the PC into standby and drops the network, so it can no longer be reached**. You must also set "turn off display" to never:

```powershell
# Never turn off the display when plugged in
powercfg /change monitor-timeout-ac 0
# Never turn off the display on battery (laptops, if needed)
powercfg /change monitor-timeout-dc 0
```

### Switch Modern Standby to traditional standby (optional, recommended)

With traditional standby, turning off the display no longer puts the PC to sleep, and black-screen standby can **really turn off the backlight** (no faint glow). Run in an **administrator** PowerShell, then **restart**:

```powershell
reg add HKLM\System\CurrentControlSet\Control\Power /v PlatformAoAcOverride /t REG_DWORD /d 0 /f
```

After restarting, run `powercfg /a` again: if "Standby (S0 Low Power Idle)" is now in the "not available" section, it worked.

- Some PCs' firmware does not support traditional standby (S3) at all; afterwards there may be no sleep mode, only hibernate / shut down — this does not affect the host.
- To switch back to Modern Standby (run as administrator, then restart):

```powershell
reg delete HKLM\System\CurrentControlSet\Control\Power /v PlatformAoAcOverride /f
```

To make the screen look off, use "Black screen now (stay online)" from the RCHost tray icon, or tick "Keep remote screen black after disconnect" when disconnecting — the screen goes black with minimum brightness, without triggering standby.

Check which programs block or request sleep:

```powershell
powercfg /requests
```

## 5. Connect

### Windows client
Open `RCClient.exe`, enter `IP` or `IP:port` and the password, then click Connect. Tip: put `RCClient.exe` in `%LOCALAPPDATA%\RemoteControl` and create a desktop shortcut.

- Toolbar: full screen (or `Ctrl+Alt+F`), copy & paste between PCs (see below), "Picture" menu (quality, max fps, high quality, smooth, GPU streaming), "Privacy / Sound" menu (privacy mode, microphone, remote sound), "Match resolution" check box
- **Copy & paste between the two PCs** (text and pictures): copy on one side, paste on the other. Turn it off under "Copy & paste" → automatic sync; the manual items for text are in the same menu. Content that password managers mark as private is not sent.
  - To copy *files*, use "File transfer" instead.
- "Lock / Restart" menu: lock the remote PC, send Ctrl+Alt+Del (needs the feature below), restart it.
- "Network" shows which side is slow (your PC, your internet, or the remote side) when the connection is poor.
- If the connection drops, it reconnects by itself for up to 5 minutes (the host must also be v2).
- While the window is in front, all keys (including Alt+F4 and arrow keys) go to the remote PC

### iPad / web client
- Install **Tailscale** (App Store) on the iPad and sign in with the same account.
- Open `http://<remote PC Tailscale IP>:5961` in Safari (port = main port + 1) and enter the password.
- **Use Share → Add to Home Screen**: opened from the Home Screen it is full screen and swiping down does not exit.
- **One icon for several PCs**: tap "+ Add a PC" on the sign-in screen and enter the other PC's name and Tailscale IP. While connected, use ☰ → "Switch PC".
  - The PC that serves the page is the "entry PC". The screen comes straight from the PC you chose, not through the entry PC. With an icon made from the HTTPS address (see the microphone setup below), the page is stored on the iPad after you open it once while the entry PC is on, and the icon then works even when the entry PC is off. An icon made from an `http://` address needs the entry PC to be on.
  - The list and remembered passwords belong to that Home Screen icon, separate from Safari: add the icon first, then add PCs from inside it.
  - Always open it with the `http://` Tailscale address. Do not publish this page with a service such as Cloudflare Tunnel: its traffic looks like a local connection and bypasses the Tailscale-only rule.
- ☰ menu (bottom left, in the black border): touch mode (trackpad / direct), quality, privacy mode, reset zoom, disconnect, language.
- **Trackpad mode**: one finger moves the pointer, tap = left click, double tap = double click, tap then hold = drag; two-finger tap = right click, two-finger swipe = scroll, pinch = zoom.
- **Direct mode**: tap where you want to click, one-finger drag, long press = right click.
- Bluetooth mice, trackpads and hardware keyboards work too (⌘ acts as Ctrl; ⌘ + . is Esc; Shift alone switches the remote input method between Chinese and English).
- **Fit screen shape (in the menu, on by default)**: when the remote screen's shape is very different from the iPad's (for example a 21:9 ultrawide), it temporarily switches to a resolution closer to the iPad's shape while connected, so the picture is much bigger; similar shapes are left alone. It switches back when you disconnect.
- The page updates itself when a new version is ready: right away if you are not connected, otherwise after you disconnect.
- **Typing**: tap ⌨ (bottom left) to show the keyboard; any input method works. A bar above the keyboard has Esc, Tab, Ctrl, Alt, Shift, Win, arrows etc. Tap Ctrl/Alt/Shift/Win to latch it, then press the next key for a shortcut.
- The web client only accepts Tailscale and local connections. To disable it, add `WebPort=0` to `host.ini`.
- The web client plays the host's sound ("Remote sound" in the menu, on by default).
- **Copy & paste / files**: ☰ → send or get copied text, send files from the iPad, get files that were copied on the PC (Ctrl+C in File Explorer). One download can be up to 1 GB.
- ☰ also has lock PC, Ctrl+Alt+Del and restart PC.
- Locking from the controller or iPad also turns the remote screen black; you can still see and unlock it remotely. Moving the mouse or pressing a key at the PC brings the lock screen back.

### iPad microphone and camera (for meetings on the remote PC)
Use this when you join a meeting (Google Meet, Teams...) in the remote PC's browser but want the iPad's microphone and camera. No extra app is needed for the camera.

**One-time setup: an HTTPS address.** Browsers only allow the microphone and camera on HTTPS pages, so the web client needs an HTTPS address from Tailscale:
1. On the remote PC, right-click the tray icon and choose "**iPad microphone / camera (enable HTTPS address)...**".
2. If it says HTTPS certificates are not enabled, open the [Tailscale admin DNS page](https://login.tailscale.com/admin/dns), press "Enable HTTPS" under "HTTPS Certificates", then choose the menu item again. (The PC's Tailscale name then appears in the public certificate log; that is normal for HTTPS certificates.)
3. It shows an address like `https://your-pc.your-tailnet.ts.net/`. Open that on the iPad. If the old address is on the home screen, add the new one again.

The HTTPS address is still reachable only from your own Tailscale network. To remove it, run `tailscale serve reset` on the remote PC.

**Using it:** after connecting, open the ☰ menu and turn on "Microphone" and/or "Camera". They are off at the start of every connection.
- **Microphone**: needs VB-Audio Virtual Cable on the remote PC, the same as RCClient's remote microphone (see below).
- **Camera**: the remote PC gets a camera called "**RemoteControl Camera**"; choose it in the meeting app's camera list. **The first time**, a browser that was already open on the remote PC does not see the new camera: close that browser completely (all its windows) and open it again. After that it is always in the list. A small mirror view of yourself appears at the bottom left of the iPad. When the camera is off, that camera shows black.
- The camera is 1280x720 at about 15 frames per second. On a slow upload connection frames are skipped rather than delayed.
- The camera appears on the remote PC the first time you turn it on and stays in the camera list afterwards; uninstalling the host removes it.
- iPadOS stops the microphone and camera when Safari goes to the background.
- RCClient (Windows) can send its microphone but not a camera yet.

## Connect before Windows sign-in (optional)
Normally the host starts after someone signs in to Windows. With this feature you can also reach the sign-in screen after a restart and type the Windows password or PIN there.
1. On the remote PC, right-click the tray icon and choose "**Allow connecting before Windows sign-in**". This installs a Windows service.
2. In the Tailscale icon's menu, under Preferences, turn on "**Run unattended**", otherwise Tailscale itself only connects after sign-in.

- Before sign-in only the screen, mouse and keyboard work (no files, clipboard, SSH, microphone or camera). After sign-in the connection moves to the normal host; the clients reconnect by themselves.
- Anyone who has the Remote Control password can reach the sign-in screen, so use a strong one. Signing in still needs the Windows password.
- The service runs from `C:\Program Files\RemoteControl` and is updated together with the host. Its copy of the key can only be read by administrators and the system.
- A BitLocker PIN at startup still has to be typed at the PC.
- To remove it, choose the same menu item again.

## Wake a sleeping PC (Wake-on-LAN)
In the connect window, click "**Wake...**". The PC's network card address is filled in after you have connected once (host v2).
- The wake signal must be sent from **inside the PC's own local network**; it does not travel through Tailscale. Send it from this PC when it is on the same network, or through a Linux machine there that you have an SSH session for (needs `python3`, no root). Ask its administrator first if the machine is not yours.
- **Wake a home PC from outside**: choose "Home router (address + port)" and enter your home's public address and port (for example the router's DDNS name, `xxx.tplinkdns.com:40009`). Set up the router first: a fixed IP (address reservation), IP-MAC binding, and UDP port forwarding to port 9 on that PC. Your home connection also needs a public IP.
- The PC to wake needs Wake-on-LAN turned on in the BIOS and in the network card's settings, and for waking from shutdown a network cable. Some networks block the signal.

## File transfer (RCClient toolbar "File transfer")
- **Local → remote**: drag files or folders onto the remote screen, or use "Send files / folder to remote...". They are saved to a folder on the remote desktop.
- **Remote → local**: select files in the remote File Explorer, press **Ctrl+C**, then click "Download remote files". They are saved to `Downloads\RemoteControl` on your PC.
- Files with the same name are renamed to "name (2)" instead of being overwritten.
- To change the remote folder: add `Inbox=D:\Inbox` to the host's `host.ini`, then choose "Restart" from the tray icon.

## Privacy mode and black-screen standby (options in the connect window)
- **Privacy mode**: while connected, the remote screen is covered by a black overlay and the pointer is hidden; you still see the desktop normally.
- **Black-screen standby after disconnect**: after you disconnect, the remote screen stays black with brightness at 0; it restores as soon as someone at that PC uses the keyboard or mouse.
- **Backlight**: detected automatically (check yourself with `powercfg /a`):
  - **Traditional standby (S3) PCs** (most desktops): the backlight is **really turned off** during standby — completely dark — and restores on keyboard/mouse input.
  - **Modern Standby (S0) PCs** (most recent laptops): only "all black + minimum brightness" is possible, so a faint backlight remains, because really turning off the display would put the PC to sleep.
- A few system screens such as the Start menu or Task View may appear above the black overlay.

## Wake alert (Telegram + camera)
- After the remote PC enters black-screen standby, if someone uses its keyboard or mouse, it immediately takes a ~3-second camera burst, picks the one photo with the clearest frontal face (Windows built-in face detection) and sends it to you via your Telegram bot (the camera is kept at a fixed frame rate to reduce motion blur, and backlit faces are brightened).
- One alert per standby; reconnecting remotely yourself does not trigger one.
- For setup, see "What you need → Telegram bot (wake alert) tutorial" above.

## Smooth mode (watching video)
- While the picture keeps moving and you have not touched the mouse or keyboard for 2 seconds, RCClient buffers about 0.1–0.3 s of picture and plays it at an even pace, so scene changes do not stutter and sound stays in sync. Any mouse or key input goes back to real time at once. Switch it with "Smooth: AUTO/OFF" in the toolbar's "Picture" menu (on by default).

## Sound and picture sync test
- "Network log → Test sound and picture sync" makes the host flash a white square and beep 12 times. RCClient measures when each flash and beep is played on your PC and shows how many milliseconds apart they are. The delay of your own screen and speakers cannot be measured: if the flash and beep still do not match for you, adjust "Network log → Sound correction" in 20 ms steps.

## Remote sound
- Whatever the remote PC plays (video, music, system sounds) is played on the client's speakers. It is on by default; use "Remote sound: ON/OFF" in the "Privacy / Sound" menu of the RCClient toolbar. Uses about 1.5 Mbps while sound is playing, nothing when silent. Nothing to install.

## Remote microphone (use your PC's mic as the remote PC's mic)
- Install the free [VB-Audio Virtual Cable](https://vb-audio.com/Cable/) on the remote PC (run `VBCABLE_Setup_x64.exe` as administrator → Install Driver → restart).
- After connecting, switch "Mic: OFF" to "ON" in the toolbar's "Privacy / Sound" menu; the remote PC switches its default microphone to "CABLE Output" automatically and switches back when you turn it off or disconnect.

## Linux (SSH): file panel + terminal
Connect to any Linux machine you have an SSH account on — nothing is installed on the Linux side. The window works like MobaXterm: **files on the left, terminal on the right**, one tab per connection.

1. In the RCClient connect window, slide the switch at the top from "PC" to "**Linux**" ("PC" is remote desktop).
2. Enter host, port (usually 22), username and password. Tick "Remember password" to store it encrypted (Windows DPAPI) on this PC only. Saved sessions appear in the list on the left.
3. The first time you connect, you are asked to confirm the host's key fingerprint. If it ever changes, you get a warning (the host may have been reinstalled, or someone may be impersonating it).

**Terminal (right)**: full xterm-256color terminal — colors, Chinese / wide characters, `vim`, `htop`, `nano`, `less`, mouse in full-screen programs.
- Select text with the mouse = copied automatically. Right-click for Copy / Paste / larger / smaller text. Ctrl+Shift+C / Ctrl+Shift+V also work; Ctrl+C is sent to Linux (interrupt).
- Mouse wheel or Shift+PgUp/PgDn scrolls back (5,000 lines). Ctrl+wheel or Ctrl+= / Ctrl+- changes the font size.
- The input method switches to English mode when you click into the terminal; press Shift to type Chinese.
- When the connection ends, press Enter in the terminal (or "Reconnect") to reconnect. Ctrl+Shift+T opens a new tab; Ctrl+Tab switches tabs.

**File panel (left, SFTP)**:
- Double-click a folder to open it; double-click a file to open a copy with its Windows program (view only — upload it again if you change it).
- **Upload**: drag files or folders from Explorer onto the list, or click "Upload". **Download**: drag files or folders straight onto the desktop or any folder (the download starts when you release the mouse), or select items → "Download" (folders are downloaded with everything inside).
- New folder, rename (F2), delete (Del, asks first, cannot be undone), copy path, "cd here in terminal" are in the right-click menu.
- "**Follow**" (on by default): the file panel follows the terminal's current folder almost instantly when you `cd` (bash, zsh and tcsh/csh).
- "**Commands**" (Ctrl+Shift+H): a searchable list of common Linux shortcuts and commands, including vi / vim keys; type what you want to do in plain words (Chinese, Traditional or Simplified, or English). Double-click or Enter pastes the command into the terminal without running it.

- The file panel zooms with **Ctrl + mouse wheel** (or Ctrl + = / - / 0), like the terminal; the size is remembered.

**School / company VPN (works with any VPN app)**: if the Linux machine is only reachable from the campus, company or lab network, connect the VPN first. Every place uses a different VPN, so you choose:
- "**VPN ▾ → VPN settings...**" at the bottom of the window (or "VPN settings..." in the connect window) picks the VPN app(s) this PC uses. Built in: **FortiClient, Cisco Secure Client / AnyConnect, GlobalProtect, OpenVPN GUI, OpenVPN Connect, WireGuard, Ivanti / Pulse Secure, Windows built-in VPN**; anything else via "Other app (choose)". The first time, VPN apps already installed on the PC are added automatically.
- In a connection's settings, "**VPN**" says which VPN must be up first. If it isn't, the program **connects it for you**: it runs the connect command if there is one (e.g. Windows VPN, OpenVPN GUI), otherwise it opens the app and presses its Connect button. If the app asks for a password or code, finish it there; sign-in continues automatically.
- "**Disconnect the VPN when done**": about 10 s after the last tab for that host closes, the VPN is disconnected. **Only a VPN the program connected is disconnected**; one you connected yourself is left alone.
- Whether a VPN is up is detected from its network adapter name ("Adapter match"); known apps fill it in, for others use "Pick..." to choose from current adapters. For apps whose buttons can't be pressed automatically, enter their command-line connect / disconnect commands.
- Your VPN password stays in the VPN app; RCClient never reads it.


### Linux on the iPad (web client)
On the iPad web client, tap "**Linux (SSH)**" on the sign-in screen or in the ☰ menu (or open `http://<host Tailscale IP>:<port>/linux`). The SSH connection is made by the **host PC**; the iPad only displays it, so:
- **With several PCs, go through the one that has the VPN**: tap "Change" next to "Via" on the Linux page. Remote desktop and Linux can use different PCs, each remembered. Every PC has its own list of Linux connections and VPN settings. The chosen PC also needs this version for uploads and text previews.
- **Only the host PC needs the VPN** (choose the VPN app in RCClient on that PC); the iPad needs no VPN. If a connection has a VPN selected, the PC connects it for you; if that can't be done automatically (e.g. a code is needed) the page asks you to finish it over remote desktop, and sign-in continues automatically. "Disconnect the VPN when done" works here too.
- The file panel (tap "Files" in portrait): tap folders to open; ⋯ or long-press for more (open/preview, download to iPad, rename, delete, cd here in the terminal); "Upload" picks files or photos from the iPad; "Follow" tracks the terminal folder; "Grid" shows thumbnails for finding images.
- **Image viewer**: tap an image for full screen; pinch to zoom, double-tap to zoom, swipe left/right for previous/next, swipe down to close; "Download" saves to the iPad, long-press the image to add it to Photos.
- Below the terminal are keys the iPad keyboard lacks (Esc, Tab, Ctrl, Alt, arrows...); "Copy text" lets you select terminal text; A− / A+ change the font size.
- When the iPad switches apps the connection drops; coming back reconnects automatically and resumes the same terminal (the host keeps the SSH session for 15 minutes).
- Saved connections and remembered passwords live on the host PC (shared with RCClient on that PC; passwords encrypted with Windows DPAPI).

## Interface language (Chinese / English)
- **Host**: tray icon → "語言 / Language" → choose "中文" or "English"; the menu switches immediately.
- **Client**: click "English" or "中文" at the bottom-left of the connect window.
- **Web client**: the "English / 中文" button below the login form or in the ☰ menu (remembered per iPad).
- On first run the language follows the Windows display language. The host and client on the same PC share the setting (stored in `%LOCALAPPDATA%\RemoteControl\lang.txt`).

## Performance
- **GPU streaming (Windows client toolbar, on by default)**: the host compresses the screen into H.264 video on the GPU's hardware encoder (NVIDIA NVENC, Intel Quick Sync, AMD), giving sharper text, smoother scrolling and less data; the client decodes it with the decoder built into Windows. Without a hardware encoder, or with an older client, the normal way is used. On laptops whose screen is wired to the integrated GPU, the integrated GPU's encoder is used.
- **Match resolution (Windows client toolbar, on by default)**: while connected, if the host has a resolution that exactly fits the client's view (usually in full screen, e.g. 2560×1600 → 1920×1080), its screen temporarily switches to it, so text is sharpest; otherwise it keeps its own resolution. It switches back when you disconnect. Not used when the host has several monitors.
- **GPU display**: the Windows client scales (high-quality cubic) and shows the picture with Direct2D on the GPU and uploads only the changed areas, so the CPU does no scaling; it falls back to the normal way when unsupported.
- **Max 30 / 60 fps** (client toolbar): choose 30 on a slower network or PC for steadier playback; GPU streaming uses the same rate.
- `network.log` records decode and display time and display rate; `host.log` records the encoder used and the fps limit.
- **High quality mode** (client toolbar or iPad menu): GPU streaming becomes near lossless (up to about 60 Mbps at 1080p; the host lowers the bitrate by itself when the network cannot keep up, so the picture does not stall); in the normal way, no blurry first pass, quality at least 90, and no lower resolution on slow networks.
- Screen capture uses DXGI Desktop Duplication, so an unchanged screen costs almost no CPU; GDI is used as a fallback.
- Large changes are sent at lower quality first, then refined about 0.15 s after things stop moving.
- The client draws the mouse pointer itself, so pointer movement does not wait for screen updates.
- **Automatic lower resolution on slow networks**: the host estimates network speed; when it is too slow (e.g. Tailscale relayed through DERP) it sends half-width/half-height frames, and switches back on LAN or when the network gets faster.
- Performance stats are written to the host's `host.log` every 10 seconds, including how long the host waited for the network and the longest gap between two frames (a stall).
- Check whether Tailscale is direct: `tailscale ping <other IP>` — `via DERP(...)` means relayed (slower).
- After updating the host, update RCClient to the same version too.
- **Small animations are sent less often**: after 1 second without input, when only a small area is changing (spinners, timers), at most 5 frames per second are sent. Input or a large change restores full speed. To adjust it, add `IdleFps=10` (frames per second) to `host.ini` on the host, or `IdleFps=0` for no limit, then restart RCHost.
- **Network log**: while connected, both ends' network condition is written every 10 seconds to `network.log` on the host (tray icon → "View network log"). The client pings its router, `1.1.1.1` and the host. When it feels slow, click "Network log → Mark: it is slow now" on the toolbar. The web client only provides the host's half.

## Security
- The password is never sent over the network: a key derived with PBKDF2-SHA256 is used for challenge/response, and both sides verify each other.
- Screen and keyboard data are encrypted with AES-256 and protected with HMAC-SHA256.
- 5 wrong passwords from the same IP block it for 10 minutes; connections are logged in `%LOCALAPPDATA%\RemoteControl\host.log`.
- The log cleans itself: entries older than **5 days** are deleted automatically (at startup and every 6 hours). To keep them longer, add `LogDays=10` (number of days) to `host.ini`; `LogDays=0` turns automatic cleanup off.
- The host only stores a DPAPI-encrypted key, never the plain password.

## Limitations
- UAC prompts ("Do you want to allow this app to make changes?") can be seen and clicked remotely: RCHost runs as administrator and starts a small SYSTEM helper (`RCHelper.exe`, bundled inside RCHost — nothing extra to install) that captures and controls the UAC secure desktop. It appears automatically while a UAC prompt is up. To turn it off, add `SecureDesktop=0` to `host.ini`.
- The sign-in screen can only be reached with "Connect before Windows sign-in" turned on (see above), and so can Ctrl+Alt+Del.
- The screen is sent as JPEG diffs: fine for normal work, not for video or games.

## Change password / uninstall
- Change password: tray icon → "Change password / port...", or run `%LOCALAPPDATA%\RemoteControl\RCHost.exe --setup` and restart RCHost.
- Uninstall: run `uninstall-host.cmd` from the `Host` folder, or remove it manually in an administrator PowerShell:

```powershell
# Only if "Connect before Windows sign-in" was turned on:
Start-Process "$env:LOCALAPPDATA\RemoteControl\RCHost.exe" --remove-service -Wait
Get-Process RCHost -ErrorAction SilentlyContinue | Stop-Process -Force
schtasks /Delete /TN RemoteControlHost /F
netsh advfirewall firewall delete rule name="RemoteControl Host"
Remove-Item "$env:LOCALAPPDATA\RemoteControl" -Recurse -Force
```

## License

[MIT License](LICENSE)

The Linux (SSH) feature uses [SSH.NET](https://github.com/sshnet/SSH.NET) 2023.0.0 (`Renci.SshNet.dll`, MIT license, see `SSH.NET-LICENSE.txt` in the Client folder). The web terminal uses [xterm.js](https://github.com/xtermjs/xterm.js) 5.5.0 (MIT license, see `xterm.js-LICENSE.txt` in the Host folder).

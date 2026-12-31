# u5shell

Customizable shell (explorer replacement). HEAVILY WIP. Tested on Windows 11 25H2 only (potentially won't work on older Windows versions).

![](/example.jpg)
![](/example2.jpg)
##### (this is small portion of what possible, more themes expose what missing and what is not possible)

# How to test?
*I hope it works on your machine*

> [!CAUTION]
> **ATTENTION**
>
> **This replaces Explorer for your account right away and at every sign-in!!! Install it at your own risk!!!**

You'll need the [.NET 11 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/11.0) and the .NET Framework 4.8 targeting pack.

Open a regular PowerShell window (no admin) in the repo folder and run:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

The installer sets `Startup.exe` as your sign-in shell. If u5shell crashes or its taskbar fails to respond within 60 seconds of launch, Startup switches your sign-in shell back to Explorer and starts it before showing the error. **Report on GitHub** opens an issue draft with the failure type and version information

To switch back to Explorer, uninstall the shell via PowerShell. If the desktop is blank, press `Ctrl+Shift+Esc`, click **Run new task** and open `powershell` first

```powershell
powershell -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\Programs\u5shell\uninstall.ps1"
```

u5shell loads settings and styles from `%USERPROFILE%/.config/u5shell` and reloads them when you save
It copies any missing files there on startup. You can also copy the defaults from [config.ini](app/config.ini) and [theme.css](app/theme.css) yourself

### Features:
- Avalonia UI
- [config.ini](/app/config.ini) dot file for config (like in Wayfire)
- Frees almost every Win keybind
- Optional elevated helper for keybinds and window controls in apps running as admin (asks for admin rights on install)
- CSS styling
- Taskbar with:
  - Start Menu
  - Pinned and opened apps
  - Spacer
  - Traybar
  - Clock
  - Network applet
  - Audio applet
- Media controls
- ALT-Tab
- Notification Center and daemon (much better than stock one)
- Runner (Win+R replacement)
- Clipboard History (based on KDE)
- Emojji selector
- Workaround to restore UWP app functionality without explorer.exe running
- FreeDesktop icons support
- Logoff/Restart/Shutdown screen (like in KDE)
- Better magnification (works instantly and is usable with Ctrl+Alt+Scroll like in Wayland KDE)

### Planned:
- Complete explorer (file manager) replacement (maybe other apps too, who knows)
- Desktop
- Missing applets I don't use
- GUI Installer
- Config editor
- Optimize some CPU usage and memory even further
- better code

It lacks many other applets/widgets at this moment

Feel free to request and contribute anything you want and miss.

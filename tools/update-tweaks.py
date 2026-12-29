#!/usr/bin/env python3
"""Updates the settings in the library, src/HermitCrab.Engine/Library/library.json, that the Add item screen offers.

macOS comes from yannbertrand/macos-defaults and Windows from ChrisTitusTech/winutil (both MIT; see library-NOTICE.txt)
and Raphire/Win11Debloat (reviewed by hand in win11debloat()), plus the per-user preferences in local_windows() and local_macos().
Whatever lands in the file ends up running on someone's machine, so nothing is copied through on trust: a macOS command
must be exactly one plain `defaults write` of a scalar, optionally restarting an app (best effort: no app to restart
isn't a failure) or making it live (activated(), also best effort), and Windows commands are written
here from the registry values, leaving out anything WinUtil runs as a script. Windows keeps to HKCU, because a chezmoi
script isn't elevated. Skips are printed, so a change upstream shows up as a count that moved.

Every tweak also carries `undo`, the data HermitCrab builds its save-before-set and Undo commands from: on macOS the
domain and key the `defaults write` names and the app it restarts; on Windows each registry value with WinUtil's
`OriginalValue` (null where WinUtil removes the value), which is what Undo falls back to when nothing was saved. `slot`
names the file the previous value is saved in, shared by the tweaks that write the same thing.

A published version of a setting never changes and never goes away, since a spec pins it (`tweak: id@2`) and Undo relies
on its check: a tweak that comes out different from its newest version is added as the next version, one upstream no
longer has keeps every version it had, and each new version gets its line in published.lock. The library's serial goes up
whenever the file changes. See src/HermitCrab.Engine/Library/README.md.

Needs: gh, signed in. Usage: python3 -I tools/update-tweaks.py   (then review the diff of library.json)
       python3 -I tools/update-tweaks.py --same-sources   regenerates from the commits library.json already records
       python3 -I tools/update-tweaks.py --local-only     rebuilds local choices and Windows catalogs without fetching upstream
"""
import concurrent.futures
import hashlib
import json
import pathlib
import re
import subprocess
import sys

LIBRARY = pathlib.Path(__file__).resolve().parent.parent / "src/HermitCrab.Engine/Library"
OUT = LIBRARY / "library.json"
LOCK = LIBRARY / "published.lock"
MACOS = "yannbertrand/macos-defaults"
WINUTIL = "ChrisTitusTech/winutil"
SAFE = r'[^"$`\\\n]'
WRITE = re.compile(
    rf'(?P<write>defaults(?P<host> -currentHost)? write (?P<domain>[\w.-]+) "(?P<key>{SAFE}+)" -(?P<type>bool|int|float|string) "(?P<value>{SAFE}*)")(?: && killall (?P<restart>[A-Za-z]+))?')
READ = re.compile(rf'defaults(?P<host> -currentHost)? read (?P<domain>[\w.-]+) "(?P<key>{SAFE}+)"')
REG_SAFE = re.compile(r"^[^'`$\"\n]+$")


def gh(*args):
    return subprocess.run(["gh", "api", *args], check=True, capture_output=True, text=True, encoding="utf-8").stdout


def raw(repo, path, sha):
    return gh(f"repos/{repo}/contents/{path}?ref={sha}", "-H", "Accept: application/vnd.github.raw")


def head(repo):
    return gh(f"repos/{repo}/commits/HEAD", "--jq", ".sha").strip()


def slot(text):
    # One plain file name inside HermitCrab's undo folder, whatever upstream names a tweak: no separators, no "..", no
    # leading dot, nothing but letters, digits, dot, dash and underscore.
    name = re.sub(r"\.{2,}", ".", re.sub(r"[^A-Za-z0-9._-]+", "-", text)).strip("-.")
    if not name:
        sys.exit(f"no file name can be made from {text!r}")
    return name


def plain(text):
    text = re.sub(r"<[^>]+>", "", text).replace("`", "")
    return " ".join(text.split())


def expected(kind, value):
    if kind == "bool":
        return "1" if value.lower() in ("true", "yes", "1") else "0"
    if kind == "float":
        return f"{float(value):g}"
    return value


def restarted(write, app):
    """The write, then the app restarted to pick it up: best effort, since with nobody logged in at the desktop (over SSH,
    on a headless Mac) there's no Finder or Dock to restart, and killall exits 1 although the value is written."""
    return write if app is None else f"{write} && {{ killall {app} 2>/dev/null || true; }}"


def macos_page(path, text, skipped):
    title = re.search(r"^title: (.+?) \| (.+)$", text, re.M)
    read = re.search(r"## Read current value\s+```bash\n(.+?)\n```", text)
    if not title or not read or not (reader := READ.fullmatch(read.group(1).strip())):
        skipped["macOS: no plain read command"] += 1
        return []

    tested = re.search(r"Tested on macOS\*\*:\n\s+- (.+)", text)
    slug = re.sub(r"[^a-z0-9]+", "-", path.removeprefix("docs/").removesuffix(".md").lower()).strip("-")
    options = [o for o in re.finditer(r"^## Set to (.+?)\n(.*?)```bash\n(.+?)\n```", text, re.M | re.S)]
    choices = []
    for option in options:
        if "default" in option.group(1).lower():
            continue
        write = WRITE.fullmatch(option.group(3).strip())
        if not write or (write["domain"], write["key"], write["host"]) != (reader["domain"], reader["key"], reader["host"]):
            skipped["macOS: set isn't one plain defaults write"] += 1
            continue
        choices.append((option, write))

    result = []
    for option, write in choices:
        value = write["value"]
        result.append({
            "id": slug if len(choices) == 1 else f"{slug}-{re.sub(r'[^a-z0-9]+', '-', value.lower()).strip('-') or 'empty'}",
            "os": "macos",
            "category": plain(title[2]),
            "title": f"{plain(title[1])}: {value}",
            "description": plain(option.group(2)),
            "tested": tested.group(1).strip() if tested else None,
            "check": f'{read.group(1).strip()} 2>/dev/null | grep -qxF "{expected(write["type"], value)}"',
            "set": restarted(write["write"], write["restart"]),
            "undo": {
                "slot": slot(f"{write['domain']}.{write['key']}" + (".currentHost" if write["host"] else "")),
                "domain": write["domain"],
                "key": write["key"],
                "currentHost": bool(write["host"]),
                "restart": write["restart"],
            },
        })
    return result


def macos(sha, skipped):
    tree = json.loads(gh(f"repos/{MACOS}/git/trees/{sha}?recursive=1"))["tree"]
    pages = [t["path"] for t in tree if re.fullmatch(r"docs/[^/]+/[^/]+\.md", t["path"]) and not t["path"].endswith("index.md")]
    with concurrent.futures.ThreadPoolExecutor(8) as pool:
        texts = list(pool.map(lambda p: raw(MACOS, p, sha), pages))
    return [t for path, text in zip(pages, texts) for t in macos_page(path, text, skipped)]


def ps_value(entry, value):
    return value if entry["Type"] == "DWord" else f"'{value}'"


def ps_check(registry, field):
    tests = [f"((Get-ItemProperty '{r['Path']}' -ErrorAction SilentlyContinue).'{r['Name']}' -eq {ps_value(r, r[field])})" for r in registry]
    return f"exit [int](-not ({' -and '.join(tests)}))"


def ps_set(registry, field):
    steps = []
    for path in dict.fromkeys(r["Path"] for r in registry):
        # Only if it's missing: New-Item -Force on a key that exists empties it.
        steps.append(f"if (-not (Test-Path '{path}')) {{ New-Item -Path '{path}' -Force | Out-Null }}")
    steps += [f"Set-ItemProperty -Path '{r['Path']}' -Name '{r['Name']}' -Value {ps_value(r, r[field])} -Type {r['Type']} -Force" for r in registry]
    return "; ".join(steps)


def windows(sha, skipped, policies):
    tweaks = json.loads(raw(WINUTIL, "config/tweaks.json", sha).lstrip("﻿"), strict=False)
    result = []
    for name, tweak in tweaks.items():
        if not isinstance(tweak, dict):
            continue
        registry = tweak.get("registry")
        if "CAUTION" in (tweak.get("category") or ""):
            skipped["Windows: marked caution upstream"] += 1
        elif not registry or tweak.get("InvokeScript") or tweak.get("service") or tweak.get("UndoScript") or tweak.get("ScheduledTask"):
            skipped["Windows: runs a script or touches services"] += 1
        elif not all(r["Path"].startswith("HKCU:") for r in registry):
            skipped["Windows: needs elevation (HKLM)"] += 1
        elif any(re.search(r"\\Policies(\\|$)", r["Path"], re.IGNORECASE) for r in registry):
            # Only administrators can write HKCU's Policies keys: MachineSetting.cs has the ones Microsoft documents. One
            # published before this rule stays in the library (merge keeps it), and RetiredScripts there stops offering it.
            skipped["Windows: needs elevation (a Policies key)"] += 1
            slug = re.sub(r"(?<!^)(?=[A-Z])", "-", re.sub(r"^WPF(Toggle|Tweaks)", "", name)).lower()
            policies.update({f"windows-{slug}", f"windows-{slug}-on", f"windows-{slug}-off"})
        elif not all(r["Type"] in ("DWord", "String") and all(REG_SAFE.match(str(r[f])) for f in ("Path", "Name", "Value", "OriginalValue")) for r in registry):
            skipped["Windows: value not plain enough"] += 1
        else:
            slug = re.sub(r"(?<!^)(?=[A-Z])", "-", re.sub(r"^WPF(Toggle|Tweaks)", "", name)).lower()
            base = {"os": "windows", "category": plain(tweak["category"]), "description": plain(tweak["Description"]), "tested": None}
            title = plain(tweak["Content"])
            undo = {"slot": slot(f"windows-{slug}"), "registry": [
                {"path": r["Path"], "name": r["Name"], "type": r["Type"], "original": None if r["OriginalValue"] == "<RemoveEntry>" else str(r["OriginalValue"])}
                for r in registry]}
            if tweak.get("Type") != "Toggle":
                result.append({**base, "id": f"windows-{slug}", "title": title, "check": ps_check(registry, "Value"), "set": ps_set(registry, "Value"), "undo": undo})
                continue

            result.append({**base, "id": f"windows-{slug}-on", "title": f"{title}: on", "check": ps_check(registry, "Value"), "set": ps_set(registry, "Value"), "undo": undo})
            if any(r["OriginalValue"] == "<RemoveEntry>" for r in registry):
                skipped["Windows: no off value to set (toggle kept as on only)"] += 1
            else:
                result.append({**base, "id": f"windows-{slug}-off", "title": f"{title}: off", "check": ps_check(registry, "OriginalValue"), "set": ps_set(registry, "OriginalValue"), "undo": undo})
    return result


def local_windows():
    # Each setting starts with the usual Windows 11 default. Keep the values independent of
    # WinUtil's rollback conventions, especially for inverted flags and non-boolean choices.
    # https://learn.microsoft.com/en-us/windows/apps/develop/settings/settings-common
    # https://winhance.net/docs/features/customizations/{explorer,theme,taskbar}.html
    # The pull request that adds a setting lists the sources for its values and default.
    current = r"HKCU:\Software\Microsoft\Windows\CurrentVersion"
    advanced = current + r"\Explorer\Advanced"
    personalize = current + r"\Themes\Personalize"
    result = []

    def pair(category, slug, title, key, name, default, alternative, advice):
        choices(category, slug, title, key, name, default, alternative, advice=advice)

    def choices(category, slug, title, key, name, default, *alternatives, advice):
        base = f"windows-{slug}"
        undo = {"slot": base, "registry": [{"path": key, "name": name, "type": "DWord", "original": str(default[1])}]}
        for label, value in (default, *alternatives):
            registry = [{"Path": key, "Name": name, "Type": "DWord", "Value": str(value)}]
            result.append({
                "id": base + "-" + re.sub(r"[^a-z0-9]+", "-", label.lower().replace("'", "")).strip("-"),
                "os": "windows", "category": category, "title": f"{title} · {label}",
                "choice": label, "defaultChoice": default[0], "description": advice, "tested": None,
                "check": ps_check(registry, "Value"), "set": ps_set(registry, "Value"), "undo": undo,
            })

    pair("File Explorer", "file-extensions", "Known file extensions", advanced, "HideFileExt", ("Hidden", 1), ("Shown", 0),
         "Show extensions to distinguish files like report.pdf and report.exe. Hide them for shorter names.")
    pair("File Explorer", "hidden-files", "Hidden files and folders", advanced, "Hidden", ("Hidden", 2), ("Shown", 1),
         "Show items marked hidden, such as AppData and .git folders. Most dotfiles show either way. System files are separate.")
    pair("File Explorer", "protected-files", "Protected operating system files", advanced, "ShowSuperHidden", ("Hidden", 0), ("Shown", 1),
         "These are system files Windows needs to run. Show them only to inspect them: moving or deleting one can stop Windows starting.")
    pair("File Explorer", "full-path", "Title bar path", current + r"\Explorer\CabinetState", "FullPath", ("Folder name", 0), ("Full path", 1),
         "Show the full path to tell same-named folders apart. Use just the folder name for shorter titles.")
    pair("File Explorer", "status-bar", "Status bar", advanced, "ShowStatusBar", ("Shown", 1), ("Hidden", 0),
         "Show file counts and selection details at the bottom of the window or hide the bar for more space.")
    pair("File Explorer", "item-checkboxes", "Item checkboxes", advanced, "AutoCheckSelect", ("Hidden", 0), ("Shown", 1),
         "Show checkboxes to select several files without Ctrl. Hide them if you prefer keyboard selection.")
    pair("File Explorer", "restore-folders", "Restore folders at sign-in", advanced, "PersistBrowsers", ("Off", 0), ("On", 1),
         "Reopen your previous folders when you sign in or leave this off to start with a clear desktop.")
    choices("File Explorer", "open-to", "Open File Explorer to", advanced, "LaunchTo", ("Home", 2), ("This PC", 1),
            ("Downloads", 3), ("OneDrive", 4), advice="Choose Home for recent files and pinned folders or This PC for drives and storage.")
    pair("File Explorer", "typing", "Typing in a folder", advanced, "TypeAhead", ("Select item", 0), ("Search", 1),
         "Select a matching name in the current folder or send what you type to the search box.")

    pair("Appearance", "app-theme", "App theme", personalize, "AppsUseLightTheme", ("Light", 1), ("Dark", 0),
         "Choose a light or dark background in apps that follow Windows. The taskbar has its own theme.")
    pair("Appearance", "system-theme", "Windows system theme", personalize, "SystemUsesLightTheme", ("Light", 1), ("Dark", 0),
         "Use a light or dark Start menu and taskbar independently of your app theme.")
    pair("Appearance", "transparency", "Transparency effects", personalize, "EnableTransparency", ("On", 1), ("Off", 0),
         "Turn on for translucent surfaces or off for solid backgrounds with less visual distraction.")
    pair("Appearance", "accent-borders", "Accent on title bars and borders", r"HKCU:\Software\Microsoft\Windows\DWM", "ColorPrevalence", ("Off", 0), ("On", 1),
         "Use your accent color to spot the active window or leave borders neutral.")

    pair("Taskbar", "taskbar-alignment", "Icon alignment", advanced, "TaskbarAl", ("Center", 1), ("Left", 0),
         "Choose Left for a fixed Start button position or Center for icons in the middle on Windows 11.")
    pair("Taskbar", "taskbar-badges", "App badges", advanced, "TaskbarBadges", ("Shown", 1), ("Hidden", 0),
         "Show unread counts on app icons or hide badges to reduce distractions.")
    pair("Taskbar", "taskbar-monitors", "Show taskbar on", advanced, "MMTaskbarEnabled", ("All displays", 1), ("Main display", 0),
         "Keep the taskbar within reach on every monitor or free up space on secondary displays.")
    pair("Taskbar", "clock-seconds", "Clock seconds", advanced, "ShowSecondsInSystemClock", ("Hidden", 0), ("Shown", 1),
         "Show seconds for precise timing on supported Windows 11 builds. Hide them to save power.")
    choices("Taskbar", "taskbar-app-buttons", "Taskbar apps on multiple displays", advanced, "MMTaskbarMode",
            ("All taskbars", 0), ("Main and window's taskbar", 1), ("Window's taskbar only", 2),
            advice="Show open apps on every monitor's taskbar or only on the screen their window is on. "
                   "Applies only when the taskbar shows on all displays.")
    choices("Taskbar", "taskbar-combine", "Combine buttons and hide labels", advanced, "TaskbarGlomLevel",
            ("Always", 0), ("When full", 1), ("Never", 2),
            advice="Combine an app's windows into one icon to save space or never combine to see each window's label.")
    choices("Taskbar", "taskbar-combine-other", "Combine buttons on other taskbars", advanced, "MMTaskbarGlomLevel",
            ("Always", 0), ("When full", 1), ("Never", 2),
            advice="The same choice for the taskbars on secondary displays, when the taskbar shows on all of them.")
    choices("Taskbar", "taskbar-small-buttons", "Smaller buttons", advanced, "IconSizePreference",
            ("When full", 2), ("Always", 0), ("Never", 1),
            advice="Shrink icons to fit more apps or keep them full size. Needs Windows 11 24H2 with the June 2025 update or later.")
    pair("Taskbar", "taskbar-flashing", "Flashing apps", advanced, "TaskbarFlashing", ("On", 1), ("Off", 0),
         "Flash an app's button when it needs attention. Turn off to avoid distraction.")
    pair("Taskbar", "taskbar-show-desktop", "Show desktop from far corner", advanced, "TaskbarSd", ("On", 1), ("Off", 0),
         "Select the far end of the taskbar to reveal the desktop. Turn off to avoid doing it by accident.")
    pair("Taskbar", "taskbar-share-window", "Share any window", advanced, "TaskbarSn", ("On", 1), ("Off", 0),
         "Share a window into a call from its taskbar button. Newer builds can limit it to some apps; that reads as Unknown.")

    pair("System", "run-dialog", "Run dialog (Win+R)", advanced + r"\TaskbarDeveloperSettings", "Run", ("Classic", 0), ("Modern", 1),
         "Use the new Run box or the classic one. Needs Windows 11 25H2 or 26H2 with the November 2026 update; rolls out gradually.")

    pair("Multitasking", "snap-assist", "Snap Assist suggestions", advanced, "SnapAssist", ("Shown", 1), ("Hidden", 0),
         "Suggest windows to fill the remaining space after snapping or hide suggestions to arrange them yourself.")
    pair("Multitasking", "snap-flyout", "Snap layouts on maximize hover", advanced, "EnableSnapAssistFlyout", ("Shown", 1), ("Hidden", 0),
         "Show layouts over the maximize button on Windows 11 or hide the popup if you use Win+Z.")
    pair("Multitasking", "snap-bar", "Snap bar at top of screen", advanced, "EnableSnapBar", ("Shown", 1), ("Hidden", 0),
         "Show layouts when dragging to the top on Windows 11 or hide the bar to avoid accidental activation.")
    return result


def win11debloat():
    """Reviewed HKCU data only. See docs/windows-settings.md for limits and upstream feature names."""
    privacy, ads, ai = "Privacy & tracking", "Ads & recommendations", "AI & Copilot"
    desktop, start, explorer = "Desktop & appearance", "Start & taskbar", "File Explorer"
    system, apps, inputs = "System & performance", "Apps & defaults", "Input & accessibility"
    ms = r"HKCU:\Software\Microsoft"
    cv = ms + r"\Windows\CurrentVersion"
    advanced = cv + r"\Explorer\Advanced"
    delivery = cv + r"\ContentDeliveryManager"
    notifications = cv + r"\Notifications\Settings\Windows.SystemToast."
    result = []

    def choice(category, slug, title, label, advice, *writes, default="Varies", suffix=None, original=None):
        # Every value belongs to this slot, including values reset by deleting just the named override.
        # Registry.GetValue preserves the distinction between a missing value and an explicit zero.
        base = "windows-" + slug
        registry, tests, steps = [], [], []
        for key, name, value in writes:
            assert key.startswith("HKCU:\\") and REG_SAFE.fullmatch(key) and REG_SAFE.fullmatch(name)
            assert not re.search(r"\\Policies(\\|$)", key, re.I), "Policies require administrator approval"
            kind = "String" if isinstance(value, str) else "DWord"
            registry.append({"path": key, "name": name, "type": kind, "original": original})
            read = f"[Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER{key[5:]}', '{name}', $null)"
            if name == "InitialKeyboardIndicators":
                tests.append(f"(({read} -is [string]) -and (([long][uint32]{read} -band 2L) -eq {value}))")
                steps.append(f"$flags = [long][uint32]{read}; Set-ItemProperty -Path '{key}' -Name '{name}' "
                             f"-Value ([string](($flags -band (-bnot 2L)) -bor {value}L)) -Type String -Force")
            elif value is None:
                tests.append(f"($null -eq {read})")
                steps.append(f"if ($null -ne {read}) {{ Remove-ItemProperty -Path '{key}' -Name '{name}' -ErrorAction Stop }}")
            else:
                assert isinstance(value, int) or value.isdecimal()
                entry = {"Path": key, "Name": name, "Value": str(value), "Type": kind}
                tests.append(f"[object]::Equals({read}, {ps_value(entry, entry['Value'])})")
                steps.append(ps_set([entry], "Value"))
        result.append({
            "id": base + "-" + (suffix or label.lower().replace(" ", "-")), "os": "windows",
            "category": category, "title": f"{title} · {label}", "choice": label, "defaultChoice": default,
            "description": advice, "tested": None, "check": f"exit [int](-not ({' -and '.join(tests)}))",
            "set": "; ".join(steps), "undo": {"slot": base, "registry": registry},
        })

    def off(category, slug, title, advice, *writes):
        choice(category, slug, title, "Off", advice, *writes)

    off(privacy, "advertising-id", "Advertising ID", "Stop apps from using your Windows advertising ID.",
        (cv + r"\AdvertisingInfo", "Enabled", 0))
    off(privacy, "tailored-experiences", "Personalized experiences", "Stop tailoring suggestions using diagnostic data.",
        (cv + r"\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0))
    off(privacy, "online-speech", "Online speech recognition", "Turn off cloud speech recognition. Voice typing may stop working.",
        (ms + r"\Speech_OneCore\Settings\OnlineSpeechPrivacy", "HasAccepted", 0))
    off(privacy, "input-diagnostics", "Inking and typing diagnostics", "Stop contributing handwriting and typing samples.",
        (ms + r"\Input\TIPC", "Enabled", 0))
    off(privacy, "input-personalization", "Inking and typing personalization", "Limit learning from handwriting, typed text and contacts.",
        (ms + r"\InputPersonalization", "RestrictImplicitInkCollection", 1),
        (ms + r"\InputPersonalization", "RestrictImplicitTextCollection", 1),
        (ms + r"\InputPersonalization\TrainedDataStore", "HarvestContacts", 0),
        (ms + r"\Personalization\Settings", "AcceptedPrivacyPolicy", 0))
    off(privacy, "app-tracking", "App launch tracking", "Stop using app launches to improve Start and search.", (advanced, "Start_TrackProgs", 0))
    choice(privacy, "feedback-frequency", "Feedback frequency", "Never", "Set the number of feedback requests to zero and clear the interval.",
           (ms + r"\Siuf\Rules", "NumberOfSIUFInPeriod", 0), (ms + r"\Siuf\Rules", "PeriodInNanoSeconds", None))
    off(privacy, "language-sharing", "Language list for websites", "Opt out of sharing the Windows language list with websites.",
        (r"HKCU:\Control Panel\International\User Profile", "HttpAcceptLanguageOptOut", 1))

    off(ads, "welcome", "Windows welcome experience", "Skip suggestions at sign-in after updates.", (delivery, "SubscribedContent-310093Enabled", 0))
    off(ads, "start-suggestions", "Start suggestions", "Hide suggested apps, shortcuts and tips in Start.",
        (delivery, "SubscribedContent-338388Enabled", 0), (delivery, "SystemPaneSuggestionsEnabled", 0), (advanced, "Start_IrisRecommendations", 0))
    off(ads, "tips", "Windows tips", "Hide tips and suggestions while using Windows.",
        (delivery, "SubscribedContent-338389Enabled", 0), (delivery, "SoftLandingEnabled", 0))
    off(ads, "settings-suggestions", "Settings suggestions", "Hide suggested content in Settings.",
        *((delivery, f"SubscribedContent-{number}Enabled", 0) for number in (338393, 353694, 353696, 353698)))
    off(ads, "settings-notifications", "Account notices in Settings", "Hide account notifications in Settings.",
        (cv + r"\SystemSettings\AccountNotifications", "EnableAccountNotifications", 0))
    off(ads, "finish-setup", "Finish setup prompts", "Skip reminders to finish setting up your device.",
        (cv + r"\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0))
    off(ads, "sync-provider-ads", "Sync provider notifications", "Hide cloud provider notifications in File Explorer.",
        (advanced, "ShowSyncProviderNotifications", 0))
    off(ads, "promoted-apps", "Promoted app installation", "Limit silent installation of suggested and manufacturer apps. Keeps installed apps.",
        *((delivery, name, 0) for name in ("SilentInstalledAppsEnabled", "PreInstalledAppsEnabled", "OemPreInstalledAppsEnabled")))
    off(ads, "suggestion-toasts", "Suggested notifications", "Suppress suggestion banners.", (notifications + "Suggested", "Enabled", 0))
    off(ads, "mobility", "Mobile device integration", "Opt out of Windows Mobility integration.", (cv + r"\Mobility", "OptedIn", 0))
    off(ads, "start-account-notifications", "Start account notifications", "Hide notices on your Start account icon.", (advanced, "Start_AccountNotifications", 0))
    off(ads, "backup-reminders", "Windows Backup reminders", "Silence Windows Backup reminders. Check backup status separately.",
        (notifications + "BackupReminder", "Enabled", 0))
    off(ads, "share-promotions", "Share suggestions", "Hide promoted apps in Share.", (cv + r"\CDP", "EnablePromotionalAppsForShare", 0))
    off(ads, "lock-screen-tips", "Lock screen tips", "Hide suggestions and trivia on the lock screen.",
        (delivery, "SubscribedContent-338387Enabled", 0), (delivery, "RotatingLockScreenOverlayEnabled", 0))
    off(start, "store-suggestions", "Store search suggestions", "Request fewer Store suggestions in search. Leaves Store database permissions alone.",
        (cv + r"\SearchSettings", "IsStoreSuggestionsEnabled", 0))
    off(ai, "copilot", "Copilot taskbar buttons and prompts", "Hide Copilot buttons, pinning and prompts for this account. Keeps the app.",
        *((advanced, name, 0) for name in ("ShowCopilotButton", "CopilotPWAPin", "TaskbarCompanion", "ShowCopilotNudges")))
    choice(ai, "recall-pin", "Recall pin", "Hidden", "Suppress Recall pinning. This does not stop snapshot collection.",
           (advanced, "RecallPin", 0))
    choice(start, "chat", "Chat", "Hidden", "Hide Chat on older taskbars through build 22621.", (advanced, "TaskbarMn", 0))
    for slug, title, guid in (("3d-objects", "3D Objects", "0DB7E03F-FC29-4DC6-9020-FF41B59E513A"),
                              ("music", "Music", "3dfdf296-dbec-4fb4-81d1-6a3438bcf4de")):
        choice(explorer, slug, title + " in This PC", "Hidden", "Hide the shortcut for this account on Windows 10. Keeps folders and files.",
               (cv + r"\Explorer\HideMyComputerIcons", "{" + guid + "}", 1))

    off(system, "notifications", "App notifications", "Turn off toast notifications for this account.", (cv + r"\PushNotifications", "ToastEnabled", 0))
    off(apps, "background-apps", "Background apps", "Limit background activity for supported apps. Notifications may be delayed.",
        (cv + r"\BackgroundAccessApplications", "GlobalUserDisabled", 1), (cv + r"\Search", "BackgroundAppGlobalToggle", 0))
    off(apps, "game-recording", "Game recording", "Disable Game DVR and game capture for this account.",
        (r"HKCU:\System\GameConfigStore", "GameDVR_Enabled", 0), (cv + r"\GameDVR", "AppCaptureEnabled", 0))
    off(apps, "game-bar-controller", "Controller shortcut for Game Bar", "Keep the Xbox controller button from opening Game Bar.",
        (ms + r"\GameBar", "UseNexusForGameBarEnabled", 0))
    choice(desktop, "desktop-spotlight-icon", "Desktop Spotlight icon", "Hidden", "Hide the desktop icon without changing the collection.",
           (cv + r"\Explorer\HideDesktopIcons\NewStartPanel", "{2cc5ca98-6485-489a-920e-b3e88a6ccce3}", 1))
    off(start, "start-phone", "Phone Link in Start", "Hide the Phone Link panel in Start.", (cv + r"\Start\Companions\Microsoft.YourPhone_8wekyb3d8bbwe", "IsEnabled", 0))
    choice(start, "start-user-info", "Start user information", "Hidden", "Hide account information in Start on build 26200 or later.",
           (cv + r"\Start", "HideUserInformation", 1))
    for label, mode in (("Category", 0), ("Grid", 1), ("List", 2)):
        choice(start, "start-all-apps", "All apps layout in Start", label, "Choose a layout on build 26200 or later. Visibility is a separate policy.",
               (cv + r"\Start", "AllAppsViewMode", mode))

    for slug, title, guid in (("home", "Home", "f874310e-b6b7-47dc-bc84-b9e6b38f5903"),
                              ("gallery", "Gallery", "e88865ea-0e1c-4e20-9aa6-edcd0212c87c"),
                              ("onedrive", "OneDrive", "018D5C66-4533-4307-9B53-224DE2ED1FE6")):
        choice(explorer, "nav-" + slug, title + " in navigation pane", "Hidden", "Unpin this entry for your account. Leaves files and syncing alone.",
               ("HKCU:\\Software\\Classes\\CLSID\\{" + guid + "}", "System.IsPinnedToNameSpaceTree", 0))
    off(explorer, "explorer-preload", "File Explorer preloading", "Stop File Explorer from preloading on build 26100 or later.",
        (advanced, "ShouldPrelaunchFileExplorer", 0))
    off(system, "storage-sense", "Storage Sense", "Turn off automatic storage cleanup for this account.", (cv + r"\StorageSense\Parameters\StoragePolicy", "01", 0))
    off(system, "startup-delay", "Startup app delay", "Start apps without waiting for an idle period at sign-in.",
        (cv + r"\Explorer\Serialize", "Startupdelayinmsec", 0), (cv + r"\Explorer\Serialize", "WaitForIdleState", 0))
    choice(start, "last-active-click", "Last active window", "On", "Click a grouped taskbar button to open the last active window.",
           (advanced, "LastActiveClick", 1))
    for label, value in (("Windows only", 3), ("3 tabs", 2), ("5 tabs", 1), ("20 tabs", 0)):
        choice(desktop, "alt-tab", "Browser tabs in Alt+Tab", label, "Choose how many recent browser tabs to include when switching windows.",
               (advanced, "MultiTaskingAltTabFilter", value))
    for label, value in (("First", 4), ("Last", 0), ("Network first", 1), ("Hidden", 2)):
        choice(explorer, "drive-letters", "Drive letters", label, "Show letters before or after names, put network letters first or hide letters.",
               (cv + r"\Explorer", "ShowDriveLettersFirst", value), default="Last", original="0")
    for label, value in (("Icon and label", 3), ("Search box", 2)):
        choice(start, "taskbar-search", "Search", label, "Choose the taskbar search control on Windows 11.",
               (cv + r"\Search", "SearchboxTaskbarMode", value), default="Search box", original="2")

    # WinUtil's v1 sets a DWORD. Preserve the id and slot but pin the corrected REG_SZ type in a new version.
    for suffix, flags in (("on", "506"), ("off", "58")):
        choice(inputs, "sticky-keys", "Sticky Keys", "Off with feedback" if suffix == "on" else "Off without feedback",
               "Disable the five-Shift shortcut and Sticky Keys. The feedback choice sets the other flags to 506.",
               (r"HKCU:\Control Panel\Accessibility\StickyKeys", "Flags", flags), suffix=suffix, default="Off")
    for label, bit in (("On", 2), ("Off", 0)):
        key, name = r"HKCU:\Control Panel\Keyboard", "InitialKeyboardIndicators"
        choice(inputs, "num-lock", "Num Lock at sign-in", label, "Change just the Num Lock bit for your account. The sign-in screen is separate.",
               (key, name, str(bit)))
    return result


def by_hand():
    """Windows settings apps can't write: HC checks the value, says what to choose and opens Settings. Windows' UserChoice
    Protection Driver refuses these writes whatever the key's permissions say, and HC doesn't get round it."""
    result = []

    def choice(category, slug, title, label, value, key, name, page, where, advice, default):
        # Only a bare page address: the engine refuses anything else (SettingsPage).
        assert re.fullmatch(r"ms-settings:[a-z0-9-]+", page) and all(REG_SAFE.fullmatch(t) for t in (key, name, value))
        base = "windows-" + slug
        read = f"[Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER{key[5:]}', '{name}', $null)"
        result.append({
            "id": base + "-" + label.lower().replace(" ", "-"), "os": "windows", "category": category,
            "title": f"{title} · {label}", "choice": label, "defaultChoice": default, "description": advice, "tested": None,
            "check": f"exit [int](-not ([object]::Equals({read}, '{value}')))", "set": "",
            "byHand": {"slot": base, "page": page, "instructions": f"In {where}, choose {label}."},
        })

    # Microsoft documents the key and value name, and the page's address, but not these two values: they're what Windows 11
    # stored for each choice on a PC with the key, in December 2026. The address
    # is listed under Personalization, and on that PC opened Bluetooth & devices > Keyboard, where the choice is.
    # https://learn.microsoft.com/en-us/windows/apps/develop/windows-integration/microsoft-copilot-key-provider
    # https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-settings-app
    needs = "Needs a Copilot key and a late 2026 Windows 11 update. You set it in Settings."
    for label, value, advice in (
            ("Right control", "RightControl", "Make it a right Ctrl, though not with Win or Shift. "),
            ("Context menu", "ContextMenu", "Make it open the context menu, as a Menu key does. ")):
        choice("Input & accessibility", "copilot-key", "Copilot key", label, value,
               r"HKCU:\Software\Microsoft\Windows\Shell\BrandedKey", "BrandedKeyChoiceType",
               "ms-settings:personalization-textinput-copilot-hardwarekey",
               "Settings › Bluetooth & devices › Keyboard › Customize Copilot key on keyboard", advice + needs, default="Copilot")
    return result


ACTIVATE_SETTINGS = "/System/Library/PrivateFrameworks/SystemAdministration.framework/Resources/activateSettings"


def activated(write):
    """The write, then made live. A keyboard or trackpad setting written with `defaults write` is only saved: macOS
    applies it at the next sign-in, or when Apple's activateSettings -u applies the saved values of the account that runs
    it. That goes to whoever is signed in at the Mac's screen, so it runs only for that account (otherwise it applies at
    the account's next sign-in). Best effort, like a restart: the tool is undocumented, and one that's missing or fails
    leaves the value saved. stat and id are macOS's own, by path: GNU stat (coreutils first on PATH) doesn't read
    `-f %Su`, which would turn activation off. SettingUndo.ActivateScript is the same line, for Undo."""
    return f'{write} && {{ [ "$(/usr/bin/stat -f %Su /dev/console)" = "$(/usr/bin/id -un)" ] && {ACTIVATE_SETTINGS} -u 2>/dev/null || true; }}'


# Imported settings (macos-defaults) that `defaults write` only saves until the next sign-in, measured on macOS 26.6:
# activateSettings -u makes each live, and deleting the key then activating leaves the value live as it was. So each is
# activated as local_macos()'s keyboard settings are, with `unset`, the value macOS acts on while the key isn't set, in
# the type macOS stores it (an int, or a bool for three-finger drag), which Undo makes live before it deletes the key.
# Applied to what upstream gives, so a refresh keeps it; upstream's own text for these says too little, so each choice
# gets a plain description here.
ACTIVATED = {
    ("com.apple.AppleMultitouchTrackpad", "FirstClickThreshold"): 1,
    ("com.apple.AppleMultitouchTrackpad", "Dragging"): 0,
    ("com.apple.AppleMultitouchTrackpad", "DragLock"): 0,
    ("com.apple.AppleMultitouchTrackpad", "TrackpadThreeFingerDrag"): False,
}
DESCRIBED = {
    "trackpad-firstclickthreshold-0": "Light: how hard you press a Force Touch trackpad to click. Applies right away.",
    "trackpad-firstclickthreshold-2": "Firm: how hard you press a Force Touch trackpad to click. Applies right away.",
    "trackpad-dragging": "Double-tap an item and drag it, without pressing to click. Applies right away.",
    "trackpad-draglock": "For tap dragging (Dragging without drag lock): the item stays held after you lift your finger, "
                         "until you tap. Applies right away.",
    "trackpad-trackpadthreefingerdrag": "Drag an item with three fingers, without pressing to click. Applies right away.",
}


def with_activation(tweak):
    undo = tweak.get("undo") or {}
    if tweak["os"] != "macos" or (undo.get("domain"), undo.get("key")) not in ACTIVATED:
        return tweak
    # The plain write alone, whether this is upstream's command or one already activated (--local-only).
    write = WRITE.match(tweak["set"])
    if not write or write["restart"] or undo["restart"] or undo["currentHost"]:
        sys.exit(f"{tweak['id']}: an activated setting is one plain defaults write, restarting nothing")
    return {**tweak, "description": DESCRIBED.get(tweak["id"], tweak["description"]), "set": activated(write["write"]),
            "undo": {**undo, "activate": True, "unset": ACTIVATED[(undo["domain"], undo["key"])]}}


def local_macos():
    # Settings with named choices that macos-defaults doesn't have. Each writes one integer with the same plain
    # `defaults write` and check the imported pages use, so Undo puts back what was saved or deletes the key when it
    # wasn't set, which on a fresh Mac it isn't.
    # The pull request that adds a setting lists the sources for its values and default.
    result = []

    def ms(value):
        return round(value * 1000 / 60)

    # Choices are in the slider's order. One unit is 1/60 s, which a title shows in ms. `unset` is the value macOS acts
    # on while the key isn't set, which isn't one of the choices: Undo writes it and activates it before it deletes the
    # key, since deleting and activating leaves the keyboard at the value before (macOS 26.6). The picker names it by
    # its time.
    def choices(category, slug, title, domain, key, positions, unset, advice):
        undo = {"slot": slot(f"{domain}.{key}"), "domain": domain, "key": key, "currentHost": False, "restart": None,
                "activate": True, "unset": unset}
        for label, value in positions:
            write = f'defaults write {domain} "{key}" -int "{value}"'
            if not WRITE.fullmatch(write):
                sys.exit(f"not one plain defaults write: {write}")
            result.append({
                "id": slug + "-" + re.sub(r"[^a-z0-9]+", "-", label.lower()).strip("-"),
                "os": "macos", "category": category, "title": f"{title} · {label} ({ms(value)} ms)",
                "choice": label, "defaultChoice": f"{ms(unset)} ms", "description": advice, "tested": None,
                "check": f'defaults read {domain} "{key}" 2>/dev/null | grep -qxF "{value}"',
                "set": activated(write), "undo": undo,
            })

    # System Settings › Keyboard. Key repeat rate's stops run 120, 90, 60, 30, 12, 6, 2 from Slow to Fast, after Off;
    # Delay until repeat's run 120, 94, 68, 35, 25, 15 from Long to Short. With neither key set, macOS repeats every 5
    # (83 ms) after 30 (500 ms), IOHIDSystem's own defaults, which no stop gives. The ends, the middle and Standard (6
    # and 25) are offered, with one step past each slider's end that sources agree works (0 is reported not to on Sierra and later). Off is left out: sources disagree about which key it writes.
    choices("Keyboard", "keyboard-key-repeat-rate", "Key repeat rate", "NSGlobalDomain", "KeyRepeat",
            [("Slow", 120), ("Medium", 30), ("Standard", 6), ("Fast", 2), ("Faster than Settings", 1)], 5,
            "How fast a held key repeats (keyboard speed). Applies right away. "
            "Held letters may show accents instead: see Key held down behavior.")
    choices("Keyboard", "keyboard-repeat-delay", "Delay until repeat", "NSGlobalDomain", "InitialKeyRepeat",
            [("Long", 120), ("Medium", 68), ("Standard", 25), ("Short", 15), ("Shorter than Settings", 10)], 30,
            "How long a key is held before it repeats (keyboard speed). Applies right away. "
            "Very short delays can repeat a key on an ordinary tap.")
    return result


def fingerprint(entry):
    """What published.lock records of an entry: a SHA-256 of its JSON with sorted keys, no spaces and non-ASCII escaped.
    PublishedLibraryTests computes the same."""
    text = json.dumps(entry, sort_keys=True, separators=(",", ":"), ensure_ascii=True)
    return hashlib.sha256(text.encode("ascii")).hexdigest()


def newest_versions(settings):
    newest = {}
    for t in settings:
        if t["id"] not in newest or t["version"] > newest[t["id"]]["version"]:
            newest[t["id"]] = t
    return newest


def unversioned(entry):
    return {k: v for k, v in entry.items() if k != "version"}


def merge(published, generated, sort_key):
    """Every published version stays exactly as it is. A generated tweak that isn't its newest version becomes the next
    version; one no longer generated keeps the versions it has, since a spec may pin one of them."""
    newest = newest_versions(published)
    added = []
    for t in generated:
        latest = newest.get(t["id"])
        if latest is None or unversioned(latest) != t:
            added.append({"id": t["id"], "version": latest["version"] + 1 if latest else 1, **{k: v for k, v in t.items() if k != "id"}})
    settings = published + added
    newest = newest_versions(settings)
    settings.sort(key=lambda t: (sort_key(newest[t["id"]]), t["version"]))
    dropped = sorted(set(newest) - {t["id"] for t in generated})
    return settings, added, dropped


def update_lock(library):
    lines = LOCK.read_text(encoding="utf-8").splitlines() if LOCK.exists() else []
    listed = {(kind, ref): digest for kind, ref, digest in (line.split() for line in lines if line and not line.startswith("#"))}
    new = []
    for kind in ("settings", "recipes"):
        for entry in library[kind]:
            ref, digest = f"{entry['id']}@{entry['version']}", fingerprint(entry)
            if listed.get((kind, ref), digest) != digest:
                sys.exit(f"{kind} {ref} is published and has changed; a published version never changes. Restore it and add a new version.")
            if (kind, ref) not in listed:
                new.append(f"{kind} {ref} {digest}")
    if new:
        LOCK.write_text("\n".join(lines + new) + "\n", encoding="utf-8")
    return new


def main():
    local_only = sys.argv[1:] == ["--local-only"]
    library = json.loads(OUT.read_text(encoding="utf-8"))
    if local_only or sys.argv[1:] == ["--same-sources"]:
        shas = library["sources"]
    elif sys.argv[1:]:
        sys.exit("usage: update-tweaks.py [--same-sources | --local-only]")
    else:
        shas = {MACOS: head(MACOS), WINUTIL: head(WINUTIL)}

    class Count(dict):
        def __missing__(self, key):
            return 0

    skipped = Count()
    policies = set()
    imported = ([unversioned(t) for t in newest_versions(library["settings"]).values() if "defaultChoice" not in t] if local_only
                else macos(shas[MACOS], skipped) + windows(shas[WINUTIL], skipped, policies))
    # A local macOS setting's choices stay in its sliders' order, slow to fast, rather than in the order of their names.
    mac = local_macos()
    position = {t["id"]: i for i, t in enumerate(mac)}
    setup = LIBRARY.parent / "Setup"
    windows_settings = json.loads((setup / "windows-settings.json").read_text(encoding="utf-8"))
    windows_apps = json.loads((setup / "windows-apps.json").read_text(encoding="utf-8"))
    shas = {**shas, "Raphire/Win11Debloat": windows_settings["revision"]}
    imported = [with_activation(t) for t in imported if t["id"] not in ("windows-sticky-keys-on", "windows-sticky-keys-off")]
    if missing := sorted(set(DESCRIBED) - {t["id"] for t in imported if t.get("undo", {}).get("activate")}):
        sys.exit(f"described but not imported as an activated setting: {missing}")
    generated = imported + local_windows() + win11debloat() + by_hand() + mac
    ids = [t["id"] for t in generated]
    if len(ids) != len(set(ids)):
        sys.exit(f"duplicate ids: {sorted({i for i in ids if ids.count(i) > 1})}")
    if missing := [t["id"] for t in generated if not t.get("undo") and not t.get("byHand")]:
        sys.exit(f"no undo for: {missing}")

    settings, added, dropped = merge(library["settings"], generated, lambda t: (
        t["os"], t["category"], t["title"].split(" · ")[0] if t["id"] in position else t["title"], position.get(t["id"], 0)))
    updated = {**library, "sources": shas, "settings": settings,
               "windowsSettings": windows_settings, "windowsApps": windows_apps}
    if updated != library:
        updated["serial"] = library["serial"] + 1
    OUT.write_text(json.dumps(updated, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    locked = update_lock(updated)

    newest = newest_versions(settings).values()
    print(f"{len(newest)} settings: {sum(t['os'] == 'macos' for t in newest)} macOS, {sum(t['os'] == 'windows' for t in newest)} Windows; serial {updated['serial']}")
    for t in added:
        print(f"added    {t['id']}@{t['version']}")
    for i in dropped:
        print(f"kept     {i}: " + ("writes a Policies key, so it's not offered (MachineSetting.RetiredScripts), but a spec may pin it"
                                   if i in policies else "no longer upstream, but a spec may pin it"))
    print(f"locked   {len(locked)} new versions in {LOCK.name}")
    for reason, count in sorted(skipped.items()):
        print(f"skipped {count:3}  {reason}")


if __name__ == "__main__":
    main()

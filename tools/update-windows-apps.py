#!/usr/bin/env python3
"""Refresh the Windows app catalog source with python3 -I tools/update-windows-apps.py.
Review IDs and warnings before changing the pinned revision. No upstream removal code or defaults are imported.
After review, regenerate the library with tools/update-tweaks.py.
"""
import json
import pathlib
import re
import subprocess

REVISION = "3d9cf0438b3a9e09cf2d86bd78e9cc974913a1d3"
OUT = pathlib.Path(__file__).resolve().parents[1] / "src/HermitCrab.Engine/Setup/windows-apps.json"


def fetch(path):
    raw = subprocess.check_output(["gh", "api", f"repos/Raphire/Win11Debloat/contents/Config/{path}?ref={REVISION}",
                                   "-H", "Accept: application/vnd.github.raw"])
    return json.loads(raw.decode("utf-8-sig"))


GROUPS = {
    "Gaming": r"Xbox|GamingApp|Solitaire|Asphalt|Casino|CookingFever|DisneyMagic|FarmVille|HiddenCity|king\.com|MarchofEmpires|Crossword|RoyalRevolt",
    "Entertainment": r"Clipchamp|Zune|Player|PrimeVideo|MediaSuite|Disney\.|HULU|Radio|Netflix|Pandora|SlingTV|Spotify|TikTok",
    "Productivity": r"Office|Journal|PowerBI|StickyNotes|PowerAutomate|Todos|DevHome|Teams|OneCalendar|Drawboard|Actipro|WinZip|Outlook|M365|Whiteboard|Windows365|Notepad|Calculator|communicationsapps|RemoteDesktop",
    "Social and messaging": r"FACEBOOK|LinkedIn|WhatsApp|Skype|Messaging|YourPhone|People",
    "OEM software": r"^(AD2F1837|AcerIncorporated|B9ECED6F|SAMSUNGELECTRONICS|9426MICRO|E04696|LGElectronics|LenovoCompanyLimited|DellInc|Sidia|Microsoft\.SurfaceHub)",
    "Creative tools": r"3D|Adobe|SketchBook|Phototastic|PicsArt|Polarr|Paint|ScreenSketch|Windows\.Photos|Camera|SoundRecorder",
    "Microsoft apps": r"^Microsoft",
}
TITLES = {"Microsoft.BingNews": "Microsoft News", "Microsoft.MicrosoftSolitaireCollection": "Microsoft Solitaire Collection",
          "Clipchamp.Clipchamp": "Clipchamp", "Microsoft.GamingApp": "Xbox"}
OVERLAY = "Some games need this overlay. Removing it may reduce game performance."
WARNINGS = {
    "Microsoft.GetHelp": "Some Windows troubleshooters need Get Help.",
    "Microsoft.WindowsStore": "Installing, updating or recovering Store apps may become difficult.",
    "Microsoft.WindowsTerminal": "Removing Terminal can end this session and interrupt setup.",
    "Microsoft.Xbox.TCUI": "Xbox invitations and in-game profile screens may stop working.",
    "Microsoft.XboxIdentityProvider": "Games and services that depend on Xbox sign-in may stop working.",
    "Microsoft.XboxSpeechToTextOverlay": "Game chat accessibility features may be difficult to reinstall.",
    "Microsoft.XboxGameOverlay": OVERLAY,
    "Microsoft.XboxGamingOverlay": OVERLAY,
    "Microsoft.GamingApp": "Installing some PC games requires the Xbox app.",
    "Microsoft.WidgetsPlatformRuntime": "Windows Widgets depends on this runtime.",
    "MicrosoftWindows.Client.WebExperience": "The Windows Widgets board may stop working.",
    "MicrosoftWindows.CrossDevice": "Connected phone features may stop working.",
    "Microsoft.YourPhone": "Phone calls and messages through Phone Link will be unavailable.",
    "Microsoft.ScreenSketch": "The Windows screenshot shortcut may stop working.",
    "Microsoft.Windows.Photos": "You may need another default image viewer.",
    "Microsoft.WindowsNotepad": "You may need another default text editor.",
    "Microsoft.ZuneMusic": "You may need another default media player.",
    "Microsoft.WindowsAlarms": "Alarms and timers set in Clock will stop.",
    "Microsoft.MicrosoftStickyNotes": "Back up unsynced notes first.",
    "Microsoft.Office.OneNote": "Sync notebooks before removal.",
    "Microsoft.OutlookForWindows": "Save any local drafts and mail first.",
    "Microsoft.windowscommunicationsapps": "Save any unsynced mail and calendar entries first.",
    "MicrosoftCorporationII.QuickAssist": "Quick Assist remote support will be unavailable.",
    "MicrosoftCorporationII.MicrosoftFamily": "The Family Safety dashboard will be unavailable.",
    "AD2F1837.HPPrinterControl": "HP Smart printer setup and scanning features will be unavailable.",
    "AD2F1837.HPPowerManager": "Battery and charging controls may become unavailable.",
    "AD2F1837.HPSureShieldAI": "Removing this app may affect HP security features.",
    "LenovoCompanyLimited.LenovoVantageService": "Lenovo Vantage device controls may stop working.",
}


def main():
    labels = fetch("Languages/en-US/Apps.json")
    # Upstream uses a special uninstaller. HC only targets Microsoft's current-user Appx family.
    entries = [dict(category="Microsoft apps", title="Copilot (standalone)", names=["Microsoft.Copilot"])]
    for item in fetch("Apps.json")["Apps"]:
        if item["RemovalFunction"] != "Remove-AppxApp":
            print("Skipped special uninstaller:", item["AppId"])
            continue
        ids = item["AppId"] if isinstance(item["AppId"], list) else [item["AppId"]]
        key = ids[0]
        if any(not re.fullmatch(r"[A-Za-z0-9.-]+", name) for name in ids):
            raise ValueError(ids)
        category = next((group for group, pattern in GROUPS.items() if re.search(pattern, key, re.I)), "Other apps")
        title = TITLES.get(key, labels[key]["FriendlyName"])
        manual = item["Recommendation"] == "unsafe"
        warning = WARNINGS.get(key)
        if manual and not warning:
            raise ValueError(f"Review impact for {key}")
        if category == "OEM software" and not warning:
            warning = "Manufacturer tools for this device may be unavailable."
        entry = dict(category=category, title=title, names=ids)
        if warning:
            entry["warning"] = warning
        if manual:
            entry["manual"] = True
        entries.append(entry)
    entries.sort(key=lambda e: (e["category"], e["title"].casefold()))
    OUT.write_text("[\n" + ",\n".join("  " + json.dumps(e, ensure_ascii=False) for e in entries) + "\n]\n", encoding="utf-8")
    print(f"Wrote {len(entries)} apps to {OUT}")


if __name__ == "__main__":
    main()

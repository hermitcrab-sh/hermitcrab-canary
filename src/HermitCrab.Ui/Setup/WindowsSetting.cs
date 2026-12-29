using HermitCrab.Engine.Setup;

namespace HermitCrab.Ui.Setup;

/// <summary>Picker labels for WinUtil pins that predate named choices. Keep the meaning of each
/// choice fixed even when the library changes its advice or heading.</summary>
internal sealed record WindowsSetting(string Name, string Default, string On, string? Off)
{
    internal static string Section(Tweak tweak, WindowsSettingsData settings)
    {
        var categories = settings.Categories;
        if (categories.FirstOrDefault(c => c.Equals(tweak.Category, StringComparison.OrdinalIgnoreCase)) is { } category)
        {
            return category;
        }

        // Older pins and the original administrator choices use the source's own headings.
        var heading = tweak.Slot switch
        {
            "windows-login-blur" => "Desktop & appearance",
            "windows-widgets" => "Start & taskbar",
            "windows-settings-home-page" => "Apps & defaults",
            "windows-clipboard-sync" or "windows-clipboard-history" => "Privacy & tracking",
            _ => tweak.Category switch
            {
                "Appearance" or "Multitasking" or "Desktop" => "Desktop & appearance",
                "Taskbar" or "Start" or "Search" => "Start & taskbar",
                "Office" or "Apps" or "Settings" => "Apps & defaults",
                "Mouse" or "Accessibility" or "Input" => "Input & accessibility",
                _ => "System & performance",
            },
        };
        return categories.Contains(heading) ? heading : categories[0];
    }

    internal static string Aliases(Tweak tweak, string category)
    {
        var keywords = category == "Privacy & tracking" ? "spyware telemetry diagnostics tracking"
            : category == "Ads & recommendations" ? "ads advertising promotions suggestions" : "";
        if (tweak.Slot.Contains("advertising") || tweak.Slot.Contains("tailored"))
        {
            keywords += " ads advertising";
        }

        if (tweak.Slot is "windows-bing-search" or "windows-search-suggestions" or "windows-cortana" or "windows-cortana-consent")
        {
            keywords += " bing web search";
        }

        return tweak.MachineSlot is null ? keywords : keywords + " administrator policy";
    }

    internal static string Advice(Tweak tweak, WindowsSettingsData settings)
    {
        if (tweak.MachineSlot is not null)
        {
            return WindowsSettingsData.AdministratorAdvice(tweak);
        }

        var text = settings.Guidance.FirstOrDefault(g => g.Slot == tweak.Slot)?.Description ?? tweak.Description;
        return tweak.Slot switch
        {
            "windows-recall-pin" when !text.StartsWith("Hiding the pin does not stop snapshot collection.", StringComparison.Ordinal) =>
                $"Hiding the pin does not stop snapshot collection. {text}",
            "windows-end-task-on-taskbar" when !text.EndsWith("Ending a task can discard unsaved work.", StringComparison.Ordinal) =>
                $"Ending a task can discard unsaved work. {text}",
            _ => text,
        };
    }

    internal static Tweak Describe(Tweak tweak, WindowsSettingsData settings)
    {
        var guidance = settings.Guidance.FirstOrDefault(g => g.Slot == tweak.Slot);
        if (guidance is not null)
        {
            tweak = tweak with { Category = guidance.Category };
        }

        if (tweak.Choice is not null || For(tweak) is not { } setting)
        {
            return tweak;
        }

        var choice = tweak.Id.EndsWith("-off", StringComparison.Ordinal) ? setting.Off ?? "Off" : setting.On;
        return tweak with
        {
            Title = $"{setting.Name} · {choice}",
            Choice = choice,
            DefaultChoice = setting.Default,
            // Retain WinUtil's wording for searches such as "task view off".
            Description = $"{tweak.Title} {tweak.Description}",
        };
    }

    private static WindowsSetting? For(Tweak tweak) => tweak.Undo?.Slot switch
    {
        "windows-game-mode" => new("Game Mode", "On", "On", "Off"),
        "windows-mouse-acceleration" => new("Mouse acceleration", "Accelerated", "Accelerated", "Constant"),
        "windows-scrollbars" => new("Scrollbars", "Auto-hide", "Always visible", "Auto-hide"),
        "windows-bing-search" => new("Bing in Start search", "Varies", "On", "Off"),
        "windows-sticky-keys" => new("Sticky Keys", "Off", "Off with feedback", "Off without feedback"),
        "windows-battery-percentage" => new("Battery percentage", "Hidden", "Shown", null),
        "windows-taskbar-search" => new("Search", "Search box", "Icon only", "Hidden"),
        "windows-task-view" => new("Task View button", "Shown", "Shown", "Hidden"),
        "windows-window-snapping" => new("Window snapping", "On", "On", "Off"),
        "windows-end-task-on-taskbar" => new("End task on right-click", "Hidden", "Shown", null),
        _ => null,
    };
}

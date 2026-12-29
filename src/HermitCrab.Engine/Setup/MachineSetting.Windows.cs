using System.Globalization;

namespace HermitCrab.Engine.Setup;

public sealed partial class MachineSetting
{
    // These are single policy choices. Undo restores the actual prior configuration, including absence.
    // Do not infer a complementary policy or turn an opt-out into consent.
    private MachineSetting(string category, string slug, string title, string key, string name, int value,
        string label = "Off", string? advice = null, int maximum = 1, bool service = false,
        bool forUser = false, string? absent = null)
    {
        Slot = "windows-" + slug;
        Key = key;
        Name = name;
        Title = title;
        On = value;
        Maximum = maximum;
        RequiresExistingService = service;
        ForUser = forUser;
        var hive = forUser ? "HKEY_CURRENT_USER" : "HKEY_LOCAL_MACHINE";
        PolicyRead = $"[Microsoft.Win32.Registry]::GetValue('{hive}\\{key}', '{name}', $null)";
        var check = $"exit [int](-not [object]::Equals({PolicyRead}, {value.ToString(CultureInfo.InvariantCulture)}))";
        Choices = absent is null
            ? [(value, Choice(label, check))]
            : [(value, Choice(label, check)), (null, Choice(absent, $"exit [int]($null -ne {PolicyRead})"))];

        Tweak Choice(string option, string test) =>
            new($"{Slot}-{option.ToLowerInvariant()}", "windows", category, $"{title} · {option}",
                advice ?? $"Set {name} for {(forUser ? "your account" : "all users")} where supported. Undo restores the previous value.",
                null, test, "", Choice: option, DefaultChoice: absent ?? (service ? "Varies" : "Not configured"), MachineSlot: Slot);
    }

    private int Maximum { get; } = 1;
    private bool RequiresExistingService { get; }

    // Only this service, and only automatic <-> manual. Never create a service, enable a disabled
    // service, or let a snapshot supply arbitrary DWORDs to an elevated command.
    private bool Permits(int? value) => Text is not null ? value is null or 1
        : RequiresExistingService ? value is 2 or 3 : value is null || value >= 0 && value <= Maximum;

    private const string Start = "Start & taskbar";
    private const string Privacy = "Privacy & tracking";
    private const string Ads = "Ads & recommendations";
    private const string Ai = "AI & Copilot";
    private const string SystemSettings = "System & performance";
    private const string Apps = "Apps & defaults";
    private const string Updates = "Updates & security";

    private const string Policies = @"SOFTWARE\Policies\Microsoft\";
    private const string Windows = Policies + @"Windows\";
    private const string Edge = Policies + "Edge";
    private const string Chrome = @"SOFTWARE\Policies\Google\Chrome";
    private const string Brave = @"SOFTWARE\Policies\BraveSoftware\Brave";
    private const string Current = @"SOFTWARE\Microsoft\Windows\CurrentVersion\";
    private const string Standby = Policies + @"Power\PowerSettings\f15576e8-98b7-4186-b944-eafa664402d9";

    // Raphire/Win11Debloat, pinned in WindowsRecommendations. One explicit approval per value.
    private static MachineSetting[] WindowsPolicies() =>
    [
        new(Start, "search-suggestions", "Search box web suggestions", Windows + "Explorer", "DisableSearchBoxSuggestions", 1,
            advice: "Disable Bing suggestions for your account. This can also hide search history.", forUser: true),
        new(Ai, "copilot-user", "Windows Copilot policy for your account", Windows + "WindowsCopilot", "TurnOffWindowsCopilot", 1,
            advice: "Disable Windows Copilot where supported. Keeps the app.", forUser: true),
        new(Ai, "click-to-do", "Click to Do for your account", Windows + "WindowsAI", "DisableClickToDo", 1, forUser: true),
        new(Start, "meet-now", "Meet Now", Current + @"Policies\Explorer", "HideSCAMeetNow", 1, "Hidden",
            "Hide Meet Now on older taskbars through build 22621.", forUser: true),
        new("Desktop & appearance", "desktop-spotlight", "Desktop Spotlight", Windows + "CloudContent",
            "DisableSpotlightCollectionOnDesktop", 1, "Disabled", "Control the collection independently of the desktop icon.",
            forUser: true, absent: "Allowed"),
        new(Start, "start-recommended", "Recommended section", Windows + "Explorer", "HideRecommendedSection", 1,
            advice: "Hide the Recommended section in Start where supported.", forUser: true),
        new(Start, "start-all-apps-visibility", "All apps in Start", Current + @"Policies\Explorer", "NoStartMenuMorePrograms", 1,
            "Hidden", "Hide All apps without changing its layout.", forUser: true),

        new(Privacy, "diagnostic-data", "Windows diagnostic data", Current + @"Policies\DataCollection", "AllowTelemetry", 0,
            "Minimum", "Request the lowest diagnostic data level the Windows edition permits.", maximum: 3),
        new(Privacy, "publish-activities", "Activity history publishing", Windows + "System", "PublishUserActivities", 0),
        new(Privacy, "upload-activities", "Activity history upload", Windows + "System", "UploadUserActivities", 0),
        new(Privacy, "feedback-prompts", "Windows feedback requests", Windows + "DataCollection", "DoNotShowFeedbackNotifications", 1),
        new(Privacy, "application-telemetry", "Application compatibility telemetry", Windows + "AppCompat", "AITEnable", 0),
        new(Privacy, "edge-personalization", "Edge personalization reporting", Edge, "PersonalizationReportingEnabled", 0),
        new(Privacy, "edge-diagnostics", "Edge diagnostic data", Edge, "DiagnosticData", 0, maximum: 2),
        new(Ads, "copilot-pin-prompt", "Copilot pin prompt", Windows + "CloudContent", "DisableCopilotPinScreen", 1),
        new(Ads, "get-started", "Get Started prompts", Windows + "CloudContent", "DisableGetStarted", 1),
        new(Ads, "personalized-sites", "Suggested websites in Start", Windows + "Explorer", "HideRecommendedPersonalizedSites", 1),

        new(Ads, "edge-new-tab-feed", "Edge new tab feed", Edge, "NewTabPageContentEnabled", 0),
        new(Ads, "edge-top-sites", "Edge default top sites", Edge, "NewTabPageHideDefaultTopSites", 1),
        new(Ads, "edge-shopping", "Edge shopping assistant", Edge, "EdgeShoppingAssistantEnabled", 0),
        new(Ads, "edge-tab-services", "Edge tab services", Edge, "TabServicesEnabled", 0),
        new(Ads, "edge-error-pages", "Edge alternate error pages", Edge, "AlternateErrorPagesEnabled", 0),
        new(Ads, "edge-feedback", "Edge feedback", Edge, "UserFeedbackAllowed", 0),
        new(Ads, "edge-recommendations", "Edge recommendations", Edge, "ShowRecommendationsEnabled", 0),
        new(Ads, "edge-donations", "Edge wallet donations", Edge, "WalletDonationEnabled", 0),
        new(Ads, "edge-first-run", "Edge first run experience", Edge, "HideFirstRunExperience", 1),
        new(Ads, "edge-rewards", "Edge Microsoft Rewards", Edge, "ShowMicrosoftRewards", 0),
        new(Ads, "edge-default-browser", "Edge default browser checks", Edge, "DefaultBrowserSettingEnabled", 0),
        new(Ads, "edge-default-campaign", "Edge default browser campaign", Edge, "DefaultBrowserSettingsCampaignEnabled", 0),
        new(Ads, "edge-spotlight", "Edge Spotlight recommendations", Edge, "SpotlightExperiencesAndRecommendationsEnabled", 0),
        new(Ads, "edge-acrobat", "Edge Acrobat subscription button", Edge, "ShowAcrobatSubscriptionButton", 0),
        new("Start & taskbar", "cortana", "Cortana in Windows Search", Windows + "Windows Search", "AllowCortana", 0),
        new("Start & taskbar", "cortana-consent", "Cortana consent", Windows + "Windows Search", "CortanaConsent", 0),
        new(Ai, "copilot-device", "Windows Copilot device policy", Windows + "WindowsCopilot", "TurnOffWindowsCopilot", 1),
        new(Ai, "click-to-do-device", "Click to Do device policy", Windows + "WindowsAI", "DisableClickToDo", 1),
        new(Ai, "ai-service", "Windows AI service startup", @"SYSTEM\CurrentControlSet\Services\WSAIFabricSvc", "Start", 3,
            "Manual", "Switch the installed Windows AI service from automatic to manual startup. Does not stop a running service.", service: true),
        new(SystemSettings, "standby-ac", "Modern Standby on AC", Standby, "ACSettingIndex", 0, "Disconnected",
            "Disconnect networking while plugged in on PCs with Modern Standby. Background updates may wait.", maximum: 2),
        new(SystemSettings, "standby-dc", "Modern Standby on battery", Standby, "DCSettingIndex", 0, "Disconnected",
            "Disconnect networking on battery on PCs with Modern Standby. Messages may arrive later.", maximum: 2),

        new(Privacy, "location", "Location services", Windows + "LocationAndSensors", "DisableLocation", 1,
            advice: "Block location for all users. This can affect maps and device recovery."),
        new(Apps, "game-dvr", "Game recording policy", Windows + "GameDVR", "AllowGameDVR", 0),
        new(Ads, "settings-365", "Microsoft 365 offers in Settings", Windows + "CloudContent", "DisableConsumerAccountStateContent", 1),
        new(Apps, "edge-boost", "Edge startup boost", Edge, "StartupBoostEnabled", 0),
        new(Apps, "edge-background", "Edge background processes", Edge, "BackgroundModeEnabled", 0),
        new(SystemSettings, "fast-startup", "Fast startup", @"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", 0),
        new(Updates, "early-updates", "Early access to non-security updates", @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings", "IsContinuousInnovationOptedIn", 0),
        new(Apps, "device-metadata", "Device metadata downloads", Windows + "Device Metadata", "PreventDeviceMetadataFromNetwork", 1),
        new(Apps, "device-coinstallers", "Device co-installers", Current + "Device Installer", "DisableCoInstallers", 1,
            advice: "Block device co-installers. Some peripherals may need manual setup."),
        new(Apps, "firmware-apps", "Firmware app installation", @"SYSTEM\CurrentControlSet\Control\Session Manager", "DisableWpbtExecution", 1,
            advice: "Block software delivered through the Windows Platform Binary Table. Check vendor requirements first."),

        new(Ai, "edge-copilot-cdp", "Edge Copilot CDP page context", Edge, "CopilotCDPPageContext", 0),
        new(Ai, "edge-copilot-context", "Edge Copilot page context", Edge, "CopilotPageContext", 0),
        new(Ai, "edge-sidebar", "Edge sidebar", Edge, "HubsSidebarEnabled", 0),
        new(Ai, "edge-copilot-icon", "Edge Microsoft 365 Copilot icon", Edge, "Microsoft365CopilotChatIconEnabled", 0),
        new(Ai, "edge-entra-context", "Edge Entra Copilot page context", Edge, "EdgeEntraCopilotPageContext", 0),
        new(Ai, "edge-history-ai", "Edge AI history search", Edge, "EdgeHistoryAISearchEnabled", 0),
        new(Ai, "edge-compose", "Edge inline compose", Edge, "ComposeInlineEnabled", 0),
        new(Ai, "edge-local-ai", "Edge local AI model", Edge, "GenAILocalFoundationalModelSettings", 1),
        new(Ai, "edge-bing-chat", "Edge new tab Bing Chat", Edge, "NewTabPageBingChatEnabled", 0),
        new(Ai, "edge-ai-apis", "Edge built-in AI APIs", Edge, "BuiltInAIAPIsEnabled", 0),
        new(Ai, "edge-ai-themes", "Edge AI themes", Edge, "AIGenThemesEnabled", 0),
        new(Ai, "edge-history-sharing", "Edge Copilot history sharing", Edge, "ShareBrowsingHistoryWithCopilotSearchAllowed", 0),

        new(Ai, "chrome-ai-mode", "Chrome AI Mode", Chrome, "AIModeSettings", 1),
        new(Ai, "chrome-autofill-ai", "Chrome autofill predictions", Chrome, "AutofillPredictionSettings", 2, maximum: 2),
        new(Ai, "chrome-suggestions", "Chrome suggestions", Chrome, "ChromeSuggestionsSettings", 1),
        new(Ai, "chrome-ai-themes", "Chrome AI themes", Chrome, "CreateThemesSettings", 2, maximum: 2),
        new(Ai, "chrome-devtools-ai", "Chrome DevTools AI", Chrome, "DevToolsGenAiSettings", 2, maximum: 2),
        new(Ai, "chrome-gemini-fill", "Chrome Gemini form filling", Chrome, "FindAndFillWithGeminiSettings", 2, maximum: 2),
        new(Ai, "chrome-gemini", "Chrome Gemini", Chrome, "GeminiSettings", 1),
        new(Ai, "chrome-gemini-spark", "Chrome Gemini Spark", Chrome, "GeminiSparkSettings", 1),
        new(Ai, "chrome-local-ai", "Chrome local AI model", Chrome, "GenAILocalFoundationalModelSettings", 1),
        new(Ai, "chrome-writing", "Chrome Help me write", Chrome, "HelpMeWriteSettings", 2, maximum: 2),
        new(Ai, "chrome-history-ai", "Chrome AI history search", Chrome, "HistorySearchSettings", 2, maximum: 2),
        new(Ai, "chrome-content-sharing", "Chrome search content sharing", Chrome, "SearchContentSharingSettings", 1),
        new(Ai, "chrome-tab-sharing", "Chrome smart tab sharing", Chrome, "SmartTabSharingSettings", 1),
        new(Ai, "chrome-tab-compare", "Chrome tab comparison", Chrome, "TabCompareSettings", 2, maximum: 2),
        new(Ai, "chrome-ai-chat", "Chrome third-party AI chat", Chrome, "ThirdPartyAiChatSettings", 1),
        new(Ai, "chrome-voice", "Chrome voice typing", Chrome, "VoiceTypingSettings", 2, maximum: 2),

        new(Ai, "paint-cocreator", "Paint Cocreator", Current + @"Policies\Paint", "DisableCocreator", 1),
        new(Ai, "paint-fill", "Paint generative fill", Current + @"Policies\Paint", "DisableGenerativeFill", 1),
        new(Ai, "paint-creator", "Paint Image Creator", Current + @"Policies\Paint", "DisableImageCreator", 1),
        new(Ai, "paint-erase", "Paint generative erase", Current + @"Policies\Paint", "DisableGenerativeErase", 1),
        new(Ai, "paint-background", "Paint background removal", Current + @"Policies\Paint", "DisableRemoveBackground", 1),
        new(Ai, "notepad-ai", "Notepad AI", @"SOFTWARE\Policies\WindowsNotepad", "DisableAIFeatures", 1),
        new(Apps, "brave-wallet", "Brave Wallet", Brave, "BraveWalletDisabled", 1),
        new(Ai, "brave-chat", "Brave AI Chat", Brave, "BraveAIChatEnabled", 0),
        new(Apps, "brave-rewards", "Brave Rewards", Brave, "BraveRewardsDisabled", 1),
        new(Apps, "brave-talk", "Brave Talk", Brave, "BraveTalkDisabled", 1),
        new(Apps, "brave-news", "Brave News", Brave, "BraveNewsDisabled", 1),
    ];
}

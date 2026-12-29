# Windows settings from Win11Debloat

HermitCrab adapts preferences from [Raphire/Win11Debloat at 3d9cf0438b3a9e09cf2d86bd78e9cc974913a1d3](https://github.com/Raphire/Win11Debloat/tree/3d9cf0438b3a9e09cf2d86bd78e9cc974913a1d3) under the [MIT license](../src/HermitCrab.Engine/Library/library-NOTICE.txt). The inventory follows `Config/Features.json`, `Config/DefaultSettings.json`, the corresponding registry files and feature functions. No upstream code runs on a target.

Of 113 feature IDs, 86 have a mapping, including the partial mappings and substitutes described below. The others are actions or exclusions. All 14 preset preferences have at least one component. The restore point is separate. Use **Create a restore point** in Windows before applying changes if desired.

## Reading the table

- Prefix each choice ID with `windows-`. A group needs all the listed choices. **Yes** marks a recommended group. A dash means no setting is offered. Numbers in the last column are stored registry values.
- HC checks stored values. It does not infer an effective default from a missing key or guarantee a feature is installed. The catalog is portable across Windows machines and does not filter by build. Windows may ignore older preferences and unsupported policies. Some changes require a sign-out or restart.
- Ordinary account preferences use HKCU, versioned check and apply scripts, and local per-slot snapshots. Absent values are removed on undo. Without a snapshot HC uses each entry’s recorded fallback. A single opt-out has no automatic inverse that would grant consent.
- Device settings and protected account policies are compiled into `src/HermitCrab.Engine/Setup/MachineSetting.Windows.cs` and `src/HermitCrab.Engine/Setup/MachineSetting.cs`. Each needs its own local desktop approval for one fixed registry value under HKLM or the signed-in user’s hive. Undo requires a saved, permitted prior value or absence. Generic fix and sync do not elevate.
- [Microsoft’s policy guidance](https://learn.microsoft.com/en-us/windows/client-management/mdm/policy-csp-windowsai) says disabling snapshot saving can delete existing Recall snapshots. HC leaves capture unchanged. For older This PC shortcuts HC uses the [per-user Explorer override documented by Keith Miller](https://superuser.com/questions/1470599/hide-3d-objects-from-this-pc), without deleting machine keys.

## Inventory

| Feature | Preset | HC choices | Scope and limitations |
| --- | --- | --- | --- |
| RemoveApps | No | - | App cleanup, outside settings. |
| Apps | No | - | App selection parameter for cleanup. |
| RemoveGamingApps | No | - | App removal. |
| RemoveHPApps | No | - | App removal. |
| CreateRestorePoint | Guidance | - | Preset guidance only. Create a one-time point in Windows before applying changes if wanted. |
| DisableTelemetry | Yes | advertising-id-off tailored-experiences-off online-speech-off input-diagnostics-off input-personalization-off app-tracking-off feedback-frequency-never language-sharing-off diagnostic-data-minimum publish-activities-off upload-activities-off feedback-prompts-off application-telemetry-off edge-personalization-off edge-diagnostics-off | Partial. Includes account preferences, feedback interval reset, Windows and Edge policies. Leaves DiagTrack, WerSvc and telemetry scheduled tasks alone. Minimum diagnostics depend on edition. |
| DisableDefenderSampleSubmission | No | - | Excluded to preserve Defender protection. |
| DisableSuggestions | Yes | welcome-off start-suggestions-off tips-off settings-suggestions-off settings-notifications-off finish-setup-off sync-provider-ads-off promoted-apps-off suggestion-toasts-off mobility-off start-account-notifications-off backup-reminders-off share-promotions-off copilot-pin-prompt-off get-started-off personalized-sites-off | Includes backup reminders, mobile integration and promoted app installation. |
| DisableNotifications | No | notifications-off | Toast notifications. |
| DisableLocationServices | No | location-off | All users. Can affect device recovery. |
| DisableFindMyDevice | No | - | Excluded to retain lost-device protection. |
| DisableLockscreenTips | Yes | lock-screen-tips-off | Both content and overlay preferences. |
| EnableDesktopSpotlight | No | desktop-spotlight-allowed | Remove the collection policy. The desktop icon is independent. |
| DisableDesktopSpotlight | No | desktop-spotlight-disabled | Disable collection without changing the icon override. |
| HideDesktopSpotlightIcon | No | desktop-spotlight-icon-hidden | Hide the icon without changing collection policy. |
| DisableEdgeAds | Yes | edge-new-tab-feed-off edge-top-sites-off edge-shopping-off edge-tab-services-off edge-error-pages-off edge-feedback-off edge-recommendations-off edge-donations-off edge-first-run-off edge-rewards-off edge-default-browser-off edge-default-campaign-off edge-spotlight-off edge-acrobat-off | All 14 Edge policies. Also suppresses feedback and first-run prompts. |
| DisableBackgroundApps | No | background-apps-off | Both account values. |
| DisableCopilot | Yes | copilot-off copilot-user-off copilot-device-off | Partial. Policy, taskbar and prompts. No package removal or machine shell extension block list edit. |
| DisableRecall | Yes | recall-pin-hidden click-to-do-off click-to-do-device-off | Partial. Hiding the pin leaves snapshot capture unchanged. Disables Click to Do. Omits DisableAIDataAnalysis, AllowRecallEnablement and TurnOffSavingSnapshots to avoid data loss or component removal. |
| DisableAISvcAutoStart | Yes | ai-service-manual | Only an existing WSAIFabricSvc with Start 2 or 3. No service creation, stop or change to disabled services. |
| DisableDVR | No | game-recording-off game-dvr-off | Game DVR and capture plus device policy. |
| DisableGameBarIntegration | No | game-bar-controller-off | Partial. Controller shortcut only. Leaves protocol handlers intact. |
| ClearStart | No | - | Destructive replacement of Start pins. |
| ClearStartAllUsers | No | - | Destructive replacement across profiles. |
| ReplaceStart | No | - | One-time Start template replacement. |
| ReplaceStartAllUsers | No | - | One-time replacement across profiles. |
| DisableStartRecommended | No | start-recommended-off | Build 22621+. |
| DisableStartAllApps | No | start-all-apps-visibility-hidden | Build 26200+. Hide without changing layout. |
| DisableStartPhoneLink | No | start-phone-off | Build 22621+. |
| HideStartUserInformation | No | start-user-info-hidden | Build 26200+. |
| DisableBing | Yes | search-suggestions-off bing-search-off cortana-off cortana-consent-off | Explorer DisableSearchBoxSuggestions and both device Cortana policies. Adds HC’s older BingSearchEnabled flag for compatibility. The flag alone is insufficient on newer builds. |
| DisableStoreSearchSuggestions | Yes | store-suggestions-off | Partial. IsStoreSuggestionsEnabled only. No deletion or deny ACL on store.db. Suggestions may persist. |
| DisableStartWebView2 | No | - | Undocumented feature override, outside the policy allowlist. |
| DisableSettings365Ads | No | settings-365-off | Consumer account content policy. |
| DisableSettingsHome | No | settings-home-page-off | Partial. Existing account visibility setting only. Omits machine-wide string policy. |
| DisableEdgeAI | No | edge-copilot-cdp-off edge-copilot-context-off edge-sidebar-off edge-copilot-icon-off edge-entra-context-off edge-history-ai-off edge-compose-off edge-local-ai-off edge-bing-chat-off edge-ai-apis-off edge-ai-themes-off edge-history-sharing-off | 12 browser policies. |
| DisableChromeAI | No | chrome-ai-mode-off chrome-autofill-ai-off chrome-suggestions-off chrome-ai-themes-off chrome-devtools-ai-off chrome-gemini-fill-off chrome-gemini-off chrome-gemini-spark-off chrome-local-ai-off chrome-writing-off chrome-history-ai-off chrome-content-sharing-off chrome-tab-sharing-off chrome-tab-compare-off chrome-ai-chat-off chrome-voice-off | 16 browser policies. Preserves the distinct DWORD values 1 and 2. |
| DisablePaintAI | No | paint-cocreator-off paint-fill-off paint-creator-off paint-erase-off paint-background-off | Five Paint feature policies. |
| DisableNotepadAI | No | notepad-ai-off | Notepad policy. |
| EnableDarkMode | No | app-theme-dark system-theme-dark | Both existing theme choices. |
| RevertContextMenu | No | - | Would override COM server registrations using unnamed string values. Outside named preference scope. |
| DisableMouseAcceleration | No | mouse-acceleration-off | All three mouse strings. |
| DisableStickyKeys | No | sticky-keys-on | The historical “on” ID means off with feedback. Version 2 uses string 506. Version 1 remains pinned as a DWORD. |
| EnableNumLock | No | num-lock-on | Partial. Set bit 2 of the current account’s InitialKeyboardIndicators only. No sign-in desktop hive. |
| DisableNumLock | No | num-lock-off | Partial. Clear that bit only. No sign-in desktop hive. |
| DisableWindowSnapping | No | window-snapping-off | WindowArrangementActive. |
| DisableSnapAssist | No | snap-assist-hidden | Snap suggestions. |
| DisableSnapLayouts | No | snap-bar-hidden snap-flyout-hidden | Both hover and drag layouts. |
| HideTabsInAltTab | No | alt-tab-windows-only | 3 |
| Show3TabsInAltTab | No | alt-tab-3-tabs | 2 |
| Show5TabsInAltTab | No | alt-tab-5-tabs | 1 |
| Show20TabsInAltTab | No | alt-tab-20-tabs | 0 |
| TaskbarAlignLeft | No | taskbar-alignment-left | Windows 11. |
| HideSearchTb | No | taskbar-search-off | 0 |
| ShowSearchIconTb | No | taskbar-search-on | 1 |
| ShowSearchLabelTb | No | taskbar-search-icon-and-label | 3 |
| ShowSearchBoxTb | No | taskbar-search-search-box | 2 |
| HideTaskview | No | task-view-off | Task View button. |
| DisableWidgets | Yes | widgets-blocked | Substitute. Existing machine policy, subject to Windows refusal. No process termination or app removal. |
| HideChat | Yes | chat-hidden meet-now-hidden | Chat button and Meet Now through build 22621. |
| DisableStorageSense | No | storage-sense-off | Account cleanup preference. |
| DisableStartupDelay | No | startup-delay-off | Both delay and wait values. |
| DisableEdgeStartup | No | edge-boost-off edge-background-off | Startup boost and background mode. |
| DisableFastStartup | No | fast-startup-off | Machine startup preference. |
| DisableLockScreen | No | - | Keep lock-screen protection. |
| DisableBitlockerAutoEncryption | No | - | Keep automatic encryption. |
| DisableModernStandbyNetworking | Yes | standby-ac-disconnected standby-dc-disconnected | Both device policies on Modern Standby hardware. HC’s older standby-fix slot only addresses the account’s AC value. |
| EnableEndTask | No | end-task-on-taskbar | Build 22631+. |
| EnableLastActiveClick | No | last-active-click-on | Grouped taskbar buttons. |
| CombineTaskbarAlways | No | taskbar-combine-always | 0 |
| CombineMMTaskbarAlways | No | taskbar-combine-other-always | 0 |
| CombineTaskbarWhenFull | No | taskbar-combine-when-full | 1 |
| CombineMMTaskbarWhenFull | No | taskbar-combine-other-when-full | 1 |
| CombineTaskbarNever | No | taskbar-combine-never | 2 |
| CombineMMTaskbarNever | No | taskbar-combine-other-never | 2 |
| MMTaskbarModeAll | No | taskbar-app-buttons-all-taskbars | 0 |
| MMTaskbarModeMainActive | No | taskbar-app-buttons-main-and-windows-taskbar | 1 |
| MMTaskbarModeActive | No | taskbar-app-buttons-windows-taskbar-only | 2 |
| ExplorerToHome | No | open-to-home | 2 |
| ExplorerToThisPC | No | open-to-this-pc | 1 |
| ExplorerToDownloads | No | open-to-downloads | 3 |
| ExplorerToOneDrive | No | open-to-onedrive | 4. Requires OneDrive. |
| ShowKnownFileExt | Yes | file-extensions-shown | HideFileExt = 0. |
| ShowHiddenFolders | No | hidden-files-shown | Hidden = 1. Keeps protected files separate. |
| HideDupliDrive | No | - | Would delete a machine namespace key. |
| HideHome | No | nav-home-hidden | Partial. Current account pin only. No class name replacement or machine checkbox registration. |
| HideGallery | No | nav-gallery-hidden | Partial. Current account pin only. No machine checkbox registration. |
| DisableTransparency | No | transparency-off | Account appearance. |
| DisableAnimations | No | - | The binary mask overwrites unrelated preferences. No binary undo. |
| DisableUpdateASAP | No | early-updates-off | Early rollout opt-in only. |
| PreventUpdateAutoReboot | No | - | Avoid delaying security update restarts or overriding the update schedule. |
| DisableDriverUpdates | No | - | Avoid blocking driver security updates. |
| DisableDeliveryOptimization | No | - | Network Service hive is outside HC’s user and machine scopes. |
| DisableDeviceAutoAppDownload | No | device-metadata-off device-coinstallers-off firmware-apps-off | Metadata, co-installers and Windows Platform Binary Table. May affect peripheral setup. |
| ForceRemoveEdge | No | - | Destructive app removal. |
| HideOnedrive | No | nav-onedrive-hidden | Partial. Current account pin only. No machine checkbox registration. |
| Hide3dObjects | Yes | 3d-objects-hidden | Substitute on Windows 10 through build 21999. Use HideMyComputerIcons for the current account. No deletion from either machine registry view. |
| HideMusic | No | music-hidden | Same account-only substitute on Windows 10. |
| AddFoldersToThisPC | No | - | Machine namespace edits and deletion of multiple HideIfEnabled values are outside the allowlist. |
| HideIncludeInLibrary | No | - | Deletes shell handler registrations on Windows 10. |
| HideGiveAccessTo | No | - | Deletes sharing handler registrations on Windows 10. |
| HideShare | No | - | Deletes sharing handler registration on Windows 10. |
| DisableExplorerPreloading | No | explorer-preload-off | Build 26100+. |
| DisableBraveBloat | No | brave-wallet-off brave-chat-off brave-rewards-off brave-talk-off brave-news-off | Partial. Leaves the VPN available. |
| EnableWindowsSandbox | No | - | Optional component installation and reboot. |
| EnableWindowsSubsystemForLinux | No | - | Optional component installation and reboot. |
| ShowDriveLettersFirst | No | drive-letters-first | 4 |
| ShowDriveLettersLast | No | drive-letters-last | 0 |
| ShowNetworkDriveLettersFirst | No | drive-letters-network-first | 1 |
| HideDriveLetters | No | drive-letters-hidden | 2 |
| StartAllAppsCategory | No | start-all-apps-category | 0. Layout on build 26200+. Visibility is a separate policy. |
| StartAllAppsGrid | No | start-all-apps-grid | 1. Layout on build 26200+. Visibility is a separate policy. |
| StartAllAppsList | No | start-all-apps-list | 2. Layout on build 26200+. Visibility is a separate policy. |

## Maintaining the mapping

Review registry changes, undo files, build limits and feature functions at the pinned revision before updating. Use `python3 -I tools/update-tweaks.py --local-only` to regenerate account choices offline and check the result with `tools/check-library-published.py` against the base revision. Keep existing versions and lock lines intact. The recommendation list in `src/HermitCrab.Engine/Setup/WindowsRecommendations.cs` names choices without version numbers so adding the preset uses the newest offered version.

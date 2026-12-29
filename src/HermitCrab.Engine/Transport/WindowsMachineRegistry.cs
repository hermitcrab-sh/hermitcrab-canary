using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Principal;
using HermitCrab.Engine.Setup;
using Microsoft.Win32;

namespace HermitCrab.Engine.Transport;

internal interface IMachineRegistry
{
    // Null means absent, so an unsupported type must produce a value outside the accepted 0/1 range.
    const int UnsupportedType = -1;

    /// <summary>The signed-in user's SID, whose hive a setting of their own is written in (as <c>HKU\&lt;SID&gt;</c>), or null
    /// when it can't be told.</summary>
    string? UserSid { get; }

    /// <summary>The value: a DWORD's number, 1 for a REG_SZ setting's own string, null when there's none.</summary>
    int? Read(MachineSetting setting);
    Task<RegistryWrite> WriteAsync(MachineSetting setting, int? value);
}

/// <summary>How a write went: reg.exe's exit code once Windows' approval was given and it ran, or why it never ran (the
/// approval refused, the tool not started).</summary>
internal sealed record RegistryWrite(int? ExitCode, string? NotRun = null);

[SupportedOSPlatform("windows")]
internal sealed class WindowsMachineRegistry : IMachineRegistry
{
    // This process's own account: HermitCrab runs unelevated, as the person signed in.
    public string? UserSid => WindowsIdentity.GetCurrent().User?.Value;

    public int? Read(MachineSetting setting)
    {
        // A user's setting is read where it's written, HKU\<SID>, which is that account's HKCU.
        using var hive = RegistryKey.OpenBaseKey(setting.ForUser ? RegistryHive.Users : RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = hive.OpenSubKey(setting.ForUser ? $"{UserSid}\\{setting.Key}" : setting.Key);
        if (key is null || !key.GetValueNames().Contains(setting.Name, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        if (setting.Text is { } text)
        {
            // Another string (other pages hidden too) is someone else's choice: not one to overwrite.
            return key.GetValueKind(setting.Name) == RegistryValueKind.String && key.GetValue(setting.Name) is string s
                && string.Equals(s, text, StringComparison.OrdinalIgnoreCase) ? 1 : IMachineRegistry.UnsupportedType;
        }

        return key.GetValueKind(setting.Name) == RegistryValueKind.DWord && key.GetValue(setting.Name) is int value
            ? value
            : IMachineRegistry.UnsupportedType;
    }

    public async Task<RegistryWrite> WriteAsync(MachineSetting setting, int? value)
    {
        // Elevate only Windows' registry tool. Never pass a shell command, the spec directory or a PATH lookup.
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe"))
        {
            WorkingDirectory = Environment.SystemDirectory,
            UseShellExecute = true,
            Verb = "runas",
        };
        foreach (var argument in setting.Arguments(value, setting.ForUser ? UserSid : null))
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            using var process = await Task.Run(() => Process.Start(start)).ConfigureAwait(false);
            if (process is null)
            {
                return new(null, "Windows could not start the registry tool.");
            }

            await process.WaitForExitAsync().ConfigureAwait(false);
            return new(process.ExitCode);
        }
        catch (Win32Exception ex)
        {
            return new(null, ex.NativeErrorCode == 1223 ? "Windows approval was refused. Nothing changed." : ex.Message);
        }
    }
}

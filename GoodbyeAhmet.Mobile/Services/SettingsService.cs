using System.Globalization;
using System.Net;
using GoodbyeAhmet.Mobile.Core;

namespace GoodbyeAhmet.Mobile.Services;

/// <summary>The user's choices, saved as soon as they change.</summary>
public sealed class SettingsService
{
    public const string DefaultBlocklistUrl = "https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts";
    public const string DefaultSites = "discord.com\ndiscord.gg\ndiscordapp.com\ndiscordapp.net\nroblox.com\nrbxcdn.com\nwattpad.com\npastebin.com";

    private static string Text(string key, string fallback) => Preferences.Default.Get(key, fallback);
    private static bool Flag(string key, bool fallback) => Preferences.Default.Get(key, fallback);

    public string ProfileKey { get => Text("profile", BypassProfile.All[0].Key); set => Preferences.Default.Set("profile", value); }
    public bool StartOnBoot { get => Flag("start_on_boot", false); set => Preferences.Default.Set("start_on_boot", value); }
    public bool ActivateOnStart { get => Flag("activate_on_start", false); set => Preferences.Default.Set("activate_on_start", value); }
    public bool AdBlockEnabled { get => Flag("adblock_enabled", false); set => Preferences.Default.Set("adblock_enabled", value); }
    public string AdBlockListUrl { get => Text("adblock_list_url", DefaultBlocklistUrl); set => Preferences.Default.Set("adblock_list_url", value); }
    public bool TargetedMode { get => Flag("targeted", false); set => Preferences.Default.Set("targeted", value); }
    public string TargetSites { get => Text("target_sites", DefaultSites); set => Preferences.Default.Set("target_sites", value); }
    public string CustomDns { get => Text("custom_dns", ""); set => Preferences.Default.Set("custom_dns", value); }
    public bool CheckForUpdates { get => Flag("check_updates", true); set => Preferences.Default.Set("check_updates", value); }
    /// <summary>Whether the VPN should be on, so it can return after an app update.</summary>
    public bool WasConnected { get => Flag("was_connected", false); set => Preferences.Default.Set("was_connected", value); }

    /// <summary>The name other members of a room see.</summary>
    public string RoomMemberName { get => Text("room_member_name", DeviceInfo.Name); set => Preferences.Default.Set("room_member_name", value); }
    /// <summary>The last room, as the user typed it.</summary>
    public string RoomCode { get => Text("room_code", ""); set => Preferences.Default.Set("room_code", value); }

    /// <summary>Package names of apps that keep their normal connection.</summary>
    public HashSet<string> ExcludedApps
    {
        get => [.. Text("excluded_apps", "").Split('\n', StringSplitOptions.RemoveEmptyEntries)];
        set => Preferences.Default.Set("excluded_apps", string.Join('\n', value));
    }

    public string Language
    {
        get => Text("language", "") is { Length: > 0 } saved ? saved : LocalizationService.Match(CultureInfo.CurrentUICulture);
        set => Preferences.Default.Set("language", value);
    }

    public BypassProfile Profile => BypassProfile.Get(ProfileKey);

    public void ResetAll()
    {
        var language = Language;
        var connected = WasConnected;
        Preferences.Default.Clear();
        (Language, WasConnected) = (language, connected);
    }

    public IPEndPoint[] DnsServers =>
        TryParseDns(CustomDns, out var custom) && custom != null ? [custom]
        : AdBlockEnabled ? BypassOptions.AdBlockDns : BypassOptions.CleanDns;

    /// <summary>Accepts "1.2.3.4" and "1.2.3.4:5353". Empty text is valid and means no custom server.</summary>
    public static bool TryParseDns(string text, out IPEndPoint? server)
    {
        server = null;
        text = text.Trim();
        if (text.Length == 0) return true;
        // "1.2.3" would be read as an address too, so insist on four parts.
        if (text.Split(':')[0].Split('.').Length != 4 || !IPEndPoint.TryParse(text, out var parsed)) return false;
        if (!text.Contains(':')) parsed.Port = 53;
        if (parsed.Port == 0) return false;
        server = parsed;
        return true;
    }

    /// <summary>One site a line. Pasted links are reduced to their host name.</summary>
    public static HashSet<string> ParseSites(string text)
    {
        var sites = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in text.Split(['\n', '\r', ',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            var site = part.Contains("://") && Uri.TryCreate(part, UriKind.Absolute, out var uri) ? uri.Host : part.Split('/')[0];
            site = site.Trim('.', '*').ToLowerInvariant();
            if (site.StartsWith("www.")) site = site[4..];
            if (site.Contains('.') && Uri.CheckHostName(site) == UriHostNameType.Dns) sites.Add(site);
        }
        return sites;
    }
}

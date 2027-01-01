using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace GoodbyeAhmetWPF.Models
{
    public class SettingsFile : INotifyPropertyChanged
    {
        private string _modeset = "";
        public string Modeset
        {
            get => _modeset;
            set { _modeset = value; OnPropertyChanged(); }
        }

        private string _ttl = "";
        public string TTL
        {
            get => _ttl;
            set { _ttl = value; OnPropertyChanged(); }
        }

        private string _v4Address = "";
        public string V4Address
        {
            get => _v4Address;
            set { _v4Address = value; OnPropertyChanged(); }
        }

        private string _v4Port = "";
        public string V4Port
        {
            get => _v4Port;
            set { _v4Port = value; OnPropertyChanged(); }
        }

        private string _v6Address = "";
        public string V6Address
        {
            get => _v6Address;
            set { _v6Address = value; OnPropertyChanged(); }
        }

        private string _v6Port = "";
        public string V6Port
        {
            get => _v6Port;
            set { _v6Port = value; OnPropertyChanged(); }
        }

        private bool _launchOnStart = false;
        public bool LaunchOnStart
        {
            get => _launchOnStart;
            set { _launchOnStart = value; OnPropertyChanged(); }
        }

        private bool _activateOnStart = false;
        public bool ActivateOnStart
        {
            get => _activateOnStart;
            set { _activateOnStart = value; OnPropertyChanged(); }
        }

        private string _language = "en-US";
        public string Language
        {
            get => _language;
            set { _language = value; OnPropertyChanged(); }
        }

        private bool _adBlockEnabled = false;
        public bool AdBlockEnabled
        {
            get => _adBlockEnabled;
            set { _adBlockEnabled = value; OnPropertyChanged(); }
        }

        private string _extraArgs = "";
        public string ExtraArgs
        {
            get => _extraArgs;
            set { _extraArgs = value; OnPropertyChanged(); }
        }

        private bool _targetedMode = false;
        /// <summary>Apply the bypass only to <see cref="TargetSites"/>.</summary>
        public bool TargetedMode
        {
            get => _targetedMode;
            set { _targetedMode = value; OnPropertyChanged(); }
        }

        private string _targetSites = string.Join('\n',
            "discord.com", "discord.gg", "discordapp.com", "discordapp.net", "discord.media",
            "roblox.com", "rbxcdn.com", "wattpad.com", "pastebin.com");
        public string TargetSites
        {
            get => _targetSites;
            set { _targetSites = value; OnPropertyChanged(); }
        }

        private bool _autoRestartOnCrash = true;
        public bool AutoRestartOnCrash
        {
            get => _autoRestartOnCrash;
            set { _autoRestartOnCrash = value; OnPropertyChanged(); }
        }

        private bool _checkForUpdates = true;
        public bool CheckForUpdates
        {
            get => _checkForUpdates;
            set { _checkForUpdates = value; OnPropertyChanged(); }
        }

        private string _roomMemberName = Environment.UserName;
        /// <summary>The name other members of a room see.</summary>
        public string RoomMemberName
        {
            get => _roomMemberName;
            set { _roomMemberName = value; OnPropertyChanged(); }
        }

        private string _roomCode = "";
        /// <summary>The last room, so the same friends can meet again.</summary>
        public string RoomCode
        {
            get => _roomCode;
            set { _roomCode = value; OnPropertyChanged(); }
        }

        public bool Matches(Preset p) =>
            Modeset == p.Modeset && TTL == p.TTL && ExtraArgs == p.ExtraArgs &&
            V4Address == p.DNSV4Address && V4Port == p.DNSV4Port &&
            V6Address == p.DNSV6Address && V6Port == p.DNSV6Port;

        public void UsePreset(Preset preset)
        {
            Modeset = preset.Modeset;
            TTL = preset.TTL;
            V4Address = preset.DNSV4Address;
            V4Port = preset.DNSV4Port;
            V6Address = preset.DNSV6Address;
            V6Port = preset.DNSV6Port;
            ExtraArgs = preset.ExtraArgs;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}

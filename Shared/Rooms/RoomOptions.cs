using System.IO;
using System.Text;
using System.Text.Json;

namespace GoodbyeAhmet.Rooms
{
    /// <summary>
    /// Room settings shipped with the apps, kept in GoodbyeAhmetWPF/essentials/easytier/rooms.json. They are
    /// not user settings: an update can move everybody to another server.
    /// </summary>
    public sealed class RoomOptions
    {
        /// <summary>Servers that introduce members and relay between those who cannot connect directly.</summary>
        public required string[] Servers { get; init; }

        /// <summary>
        /// Where members wait for each other; port 0 takes any free one. Without this, members on
        /// one home network meet through the router's public address instead of directly.
        /// </summary>
        public required string[] Listeners { get; init; }

        /// <summary>The relay accepts only networks whose name starts with this.</summary>
        public required string NetworkNamePrefix { get; init; }

        /// <summary>Carries LAN broadcasts into the room, so games list each other's servers.</summary>
        public bool ForwardBroadcasts { get; init; }

        /// <summary>Ports of this computer that members can never reach, such as file sharing.</summary>
        public required string[] BlockedPorts { get; init; }

        public required int StatusIntervalMs { get; init; }
        public required int ConnectTimeoutSeconds { get; init; }

        public static RoomOptions Parse(string json) =>
            JsonSerializer.Deserialize<RoomOptions>(json, JsonSerializerOptions.Web)
                ?? throw new InvalidDataException("The room settings are empty.");

        /// <summary>EasyTier settings that let members reach the games on this device but not its system services.</summary>
        public string Rules()
        {
            var ports = string.Join(", ", BlockedPorts.Select(p => $"\"{p}\""));
            var rules = new StringBuilder("""
                [[acl.acl_v1.chains]]
                name = "inbound"
                chain_type = 1
                enabled = true
                default_action = 1

                """);
            foreach (var (name, protocol) in new[] { ("tcp", 1), ("udp", 2) })
            {
                rules.Append($"""

                    [[acl.acl_v1.chains.rules]]
                    name = "block_{name}"
                    priority = 1000
                    action = 2
                    protocol = {protocol}
                    ports = [{ports}]
                    enabled = true

                    """);
            }
            return rules.ToString();
        }
    }
}

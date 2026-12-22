using GoodbyeAhmetWPF.Models;

namespace GoodbyeAhmetWPF.Services
{
    public static class PresetService
    {
        // Yandex DNS on a non-standard port, as shipped in GoodbyeDPI's own scripts.
        private static Preset Yandex(string name, string modeset, string ttl = "") => new()
        {
            Name = name, Modeset = modeset, TTL = ttl,
            DNSV4Address = "77.88.8.8", DNSV4Port = "1253",
            DNSV6Address = "2a02:6b8::feed:0ff", DNSV6Port = "1253",
        };

        // Quad9 on its alternate port.
        private static Preset Quad9(string name, string extraArgs) => new()
        {
            Name = name, ExtraArgs = extraArgs,
            DNSV4Address = "9.9.9.9", DNSV4Port = "9953",
            DNSV6Address = "2620:fe::fe", DNSV6Port = "9953",
        };

        /// <summary>
        /// The default for new installs. "DNS only" is gentler, but does nothing
        /// against providers that also filter by site name.
        /// </summary>
        public static Preset Recommended => Quad9("Compatible (Recommended)", "-f 2 -e 5 --native-frag --max-payload");

        /// <summary>
        /// Built-in profiles, gentlest first. The "Compatible" ones never cut inside
        /// the 5-byte TLS record header: several Turkish bank and government
        /// firewalls reset a connection whose first piece is 2 to 4 bytes long,
        /// which is what modesets -5 to -9 ("-e 2") produce.
        /// </summary>
        public static List<Preset> GetPresets() =>
        [
            Quad9("DNS only", ""),
            Recommended,
            Quad9("Compatible, split at site name", "-f 2 -e 5 --native-frag --frag-by-sni --max-payload"),
            Quad9("Compatible, with decoy packets", "-f 2 -e 5 --native-frag --wrong-chksum --max-payload"),
            new() { Name = "Turkey Superonline", TTL = "3" },
            new() { Name = "Any Country", Modeset = "-5" },
            Yandex("Any Country (DNS Redir)", "-5"),
            Yandex("Turkey (DNS Redir)", "-5", "5"),
        ];
    }
}

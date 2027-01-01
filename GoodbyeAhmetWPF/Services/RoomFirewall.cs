namespace GoodbyeAhmetWPF.Services
{
    /// <summary>
    /// Windows Firewall entries of the room connection. easytier-core opens the firewall
    /// for its own adapter, and the room rules then block the sensitive ports.
    /// </summary>
    internal static class RoomFirewall
    {
        private const int Inbound = 1, Outbound = 2, Allow = 1, AllProfiles = 7;

        /// <summary>
        /// Allows the program before it first runs; otherwise Windows interrupts the user
        /// with a question. easytier-core later replaces the entry with its own of the same name.
        /// </summary>
        public static void AllowProgram(string exePath) => Change(rules =>
        {
            foreach (var (direction, label) in new[] { (Inbound, "Inbound"), (Outbound, "Outbound") })
            {
                dynamic rule = Create("HNetCfg.FWRule");
                rule.Name = ProgramRule(exePath, label);
                rule.ApplicationName = exePath;
                rule.Direction = direction;
                rule.Action = Allow;
                rule.Profiles = AllProfiles;
                rule.Enabled = true;
                rules.Remove(rule.Name);
                rules.Add(rule);
            }
        });

        /// <summary>Removes everything. easytier-core cannot do it itself when it is ended from outside.</summary>
        public static void Clear(string exePath, string adapterName) => Change(rules =>
        {
            foreach (var label in new[] { "Inbound", "Outbound" })
            {
                rules.Remove(ProgramRule(exePath, label));
                foreach (var protocol in new[] { "TCP", "UDP", "ICMP", "ALL" })
                    rules.Remove($"EasyTier {adapterName} - {protocol} Protocol ({label})");
            }
        });

        private static string ProgramRule(string exePath, string label) => $"EasyTier {exePath} ({label})";

        private static dynamic Create(string programId) => Activator.CreateInstance(Type.GetTypeFromProgID(programId, throwOnError: true)!)!;

        private static void Change(Action<dynamic> change)
        {
            // The room works without this, apart from the question Windows then asks.
            try { change(Create("HNetCfg.FwPolicy2").Rules); }
            catch (Exception ex) { Logger.Warn("[Room] Firewall entries not changed.", ex); }
        }
    }
}

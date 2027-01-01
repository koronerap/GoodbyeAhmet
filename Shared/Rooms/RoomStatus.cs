using System.Globalization;

namespace GoodbyeAhmet.Rooms
{
    public enum RoomPhase
    {
        Off,
        Connecting,
        Connected,
        /// <summary>The server does not answer; attempts go on.</summary>
        Unreachable,
        /// <summary>The room was given up.</summary>
        Failed,
    }

    /// <param name="Direct">False while traffic to this member goes through the relay.</param>
    public sealed record RoomMember(string Name, string Address, double? LatencyMs, bool Direct)
    {
        public const int MaxNameLength = 24;
        /// <summary>EasyTier counts this much for each leg of a relayed path it has not measured yet.</summary>
        public const int UnmeasuredLegMs = 500;

        /// <summary>Throws when nothing is left of the name.</summary>
        public static string CleanName(string name)
        {
            var clean = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (clean.Length == 0) throw new ArgumentException("A member needs a name.", nameof(name));
            // Cut between whole characters, so an emoji is never halved.
            var info = new StringInfo(clean);
            return info.LengthInTextElements > MaxNameLength ? info.SubstringByTextElements(0, MaxNameLength) : clean;
        }
    }

    /// <param name="Address">This computer's address in the room.</param>
    /// <param name="Error">Technical reason, set only for <see cref="RoomPhase.Failed"/>.</param>
    public sealed record RoomStatus(
        RoomPhase Phase, RoomCode? Code, string? Address, IReadOnlyList<RoomMember> Members, string? Error = null)
    {
        public static RoomStatus Off { get; } = new(RoomPhase.Off, null, null, []);
    }
}

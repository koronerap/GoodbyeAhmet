using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace GoodbyeAhmet.Rooms
{
    /// <summary>
    /// The invitation to a room, such as 7KQ2-M9XF-4TRC-8WHJ. The network's name and
    /// its key both come from it, so the code is all a friend needs. The relay sees
    /// only the name, which does not reveal the code or the key.
    /// </summary>
    public sealed class RoomCode
    {
        // Crockford's alphabet: no I, L, O or U, which are easily misread.
        private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
        private const int Length = 16; // 15 random characters (75 bits) and a check character

        private readonly string _value;

        private RoomCode(string value) => _value = value;

        public static RoomCode Create()
        {
            var body = RandomNumberGenerator.GetString(Alphabet, Length - 1);
            return new RoomCode(body + CheckCharacter(body));
        }

        /// <summary>Accepts any case and spacing. Returns false for anything mistyped.</summary>
        public static bool TryParse(string? text, [NotNullWhen(true)] out RoomCode? code)
        {
            code = null;
            var value = new StringBuilder(Length);
            foreach (var c in (text ?? "").ToUpperInvariant())
            {
                if (char.IsWhiteSpace(c) || c == '-') continue;
                var fixedUp = c switch { 'O' => '0', 'I' or 'L' => '1', _ => c };
                if (!Alphabet.Contains(fixedUp) || value.Length == Length) return false;
                value.Append(fixedUp);
            }
            if (value.Length != Length) return false;

            var result = value.ToString();
            if (CheckCharacter(result[..^1]) != result[^1]) return false;
            code = new RoomCode(result);
            return true;
        }

        public string NetworkName(string prefix) => prefix + Derive("name", 16);
        public string NetworkKey() => Derive("key", 32);

        public override string ToString() => string.Join('-', _value.Chunk(4).Select(part => new string(part)));

        // Odd weights make every single wrong character change the result.
        private static char CheckCharacter(string body) =>
            Alphabet[body.Select((c, i) => (2 * i + 1) * Alphabet.IndexOf(c)).Sum() % Alphabet.Length];

        private string Derive(string purpose, int bytes) => Convert.ToHexStringLower(HKDF.DeriveKey(
            HashAlgorithmName.SHA256, Encoding.ASCII.GetBytes(_value), bytes,
            salt: "GoodbyeAhmet room"u8.ToArray(), info: Encoding.ASCII.GetBytes(purpose)));
    }
}

using System;
using System.Net;
using System.Text.RegularExpressions;

namespace GoodbyeAhmetWPF.Services
{
    /// <summary>
    /// Centralized validators for user-supplied network parameters.
    /// Used by both the UI (pre-save validation, numeric filters) and the
    /// process launcher (defense-in-depth against argument injection).
    /// </summary>
    public static class InputValidator
    {
        // Modeset is a goodbyedpi switch token like "-1", "-2", ..., "-9", "-10".
        private static readonly Regex _modeset = new("^-[0-9]{1,2}$", RegexOptions.Compiled);

        public static bool IsModeset(string? v) =>
            !string.IsNullOrWhiteSpace(v) && _modeset.IsMatch(v);

        public static bool IsTtl(string? v) =>
            !string.IsNullOrWhiteSpace(v) && byte.TryParse(v, out var b) && b > 0;

        public static bool IsPort(string? v) =>
            !string.IsNullOrWhiteSpace(v) && int.TryParse(v, out var p) && p > 0 && p <= 65535;

        public static bool IsIp(string? v) =>
            !string.IsNullOrWhiteSpace(v) && IPAddress.TryParse(v, out _);

        /// <summary>Used by UI PreviewTextInput on TTL/Port fields.</summary>
        public static bool IsDigitsOnly(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
                if (!char.IsDigit(s[i])) return false;
            return true;
        }

        private static readonly Regex _extraArgs = new(
            @"^(?:(?:-[pqrsmnwa]|-[fke] [0-9]{1,4}|--native-frag|--reverse-frag|--frag-by-sni|--wrong-chksum|--wrong-seq" +
            @"|--auto-ttl(?: [0-9]{1,3}-[0-9]{1,3}-[0-9]{1,3})?|--min-ttl [0-9]{1,3}|--max-payload(?: [0-9]{1,5})?" +
            @"|--fake-gen [0-9]{1,2}|--fake-resend [0-9]{1,2}|--fake-with-sni [A-Za-z0-9.-]{1,253}|--port [0-9]{1,5}|--ip-id [0-9]{1,5})(?: |$))*$",
            RegexOptions.Compiled);

        /// <summary>
        /// Accepts only known GoodbyeDPI switches, so a shared preset file cannot
        /// smuggle in anything that touches files.
        /// </summary>
        public static bool TryNormalizeExtraArgs(string? v, out string normalized)
        {
            normalized = string.Join(' ', (v ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return _extraArgs.IsMatch(normalized);
        }

        /// <summary>
        /// Reads host names from free text, one per line or separated by commas or
        /// spaces. Pasted URLs are reduced to their host, and "www." is dropped
        /// because GoodbyeDPI matches subdomains on its own.
        /// </summary>
        public static List<string> ParseHosts(string? text)
        {
            var hosts = new List<string>();
            foreach (var raw in (text ?? "").Split(['\n', '\r', ',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
            {
                var value = raw.Contains("://") ? raw : "http://" + raw;
                if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) continue;
                var host = uri.IdnHost.ToLowerInvariant().Trim('.');
                if (host.StartsWith("www.")) host = host[4..];
                if (host.Contains('.') && !hosts.Contains(host)) hosts.Add(host);
            }
            return hosts;
        }
    }
}

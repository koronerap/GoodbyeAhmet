using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using GoodbyeAhmet.Rooms;

namespace GoodbyeAhmet.Mobile.Platforms.Android;

/// <summary>The EasyTier library, which connects the members of a room. Built by native/build-easytier.ps1.</summary>
internal static unsafe partial class EasyTier
{
    private const string Library = "easytier_ffi";
    private const string Instance = "room";

    [StructLayout(LayoutKind.Sequential)]
    private struct Pair { public nint Key, Value; }

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)] private static partial int run_network_instance(string config);
    [LibraryImport(Library)] private static partial int retain_network_instance(nint names, nuint count);
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)] private static partial int set_tun_fd(string instance, int fd);
    [LibraryImport(Library)] private static partial int collect_network_infos(Pair* infos, nuint max);
    [LibraryImport(Library)] private static partial void get_error_msg(out nint message);
    [LibraryImport(Library)] private static partial void free_string(nint text);

    public static void Start(RoomCode code, string memberName, RoomOptions options)
    {
        var config = new StringBuilder($"""
            instance_name = {Quote(Instance)}
            hostname = {Quote(memberName)}
            dhcp = true
            listeners = [{string.Join(", ", options.Listeners.Select(Quote))}]

            [network_identity]
            network_name = {Quote(code.NetworkName(options.NetworkNamePrefix))}
            network_secret = {Quote(code.NetworkKey())}

            """);
        foreach (var server in options.Servers) config.Append($"\n[[peer]]\nuri = {Quote(server)}\n");
        config.Append('\n').Append(options.Rules());
        Check(run_network_instance(config.ToString()));
    }

    public static void Stop() => Check(retain_network_instance(0, 0));

    /// <summary>Gives EasyTier its end of the tunnel. It does not close it.</summary>
    public static void Attach(int descriptor) => Check(set_tun_fd(Instance, descriptor));

    public static RoomStatus ReadStatus(RoomCode code)
    {
        Pair info;
        var count = collect_network_infos(&info, 1);
        Check(count);
        if (count == 0) throw new InvalidOperationException("EasyTier stopped.");
        try { return Parse(Marshal.PtrToStringUTF8(info.Value)!, code); }
        finally
        {
            free_string(info.Key);
            free_string(info.Value);
        }
    }

    private static RoomStatus Parse(string json, RoomCode code)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (Child(root, "error_msg") is { ValueKind: JsonValueKind.String } error) throw new InvalidOperationException(error.GetString());

        var own = Child(root, "my_node_info") is { } me ? Address(Child(me, "virtual_ipv4")) : null;
        var members = new List<RoomMember>();
        var others = 0;
        if (Child(root, "peer_route_pairs") is { } pairs)
        {
            foreach (var pair in pairs.EnumerateArray())
            {
                if (Child(pair, "route") is not { } route) continue;
                others++;
                // The relay takes part in the network too, but has no address in it.
                if (Address(Child(route, "ipv4_addr")) is not { } address) continue;
                var direct = Child(route, "cost")?.GetInt32() == 1;
                members.Add(new RoomMember(Child(route, "hostname")?.GetString() ?? "", address, direct ? DirectLatency(pair) : RelayedLatency(route), direct));
            }
        }
        members.Sort((a, b) => string.Compare(a.Name + a.Address, b.Name + b.Address, StringComparison.CurrentCultureIgnoreCase));
        return new RoomStatus(own != null && others > 0 ? RoomPhase.Connected : RoomPhase.Connecting, code, own, members);
    }

    /// <summary>The fastest of the connections to this member.</summary>
    private static double? DirectLatency(JsonElement pair)
    {
        if (Child(pair, "peer") is not { } peer || Child(peer, "conns") is not { } connections) return null;
        double? best = null;
        foreach (var connection in connections.EnumerateArray())
            if (Child(connection, "stats") is { } stats && Number(Child(stats, "latency_us")) is > 0 and var us && !(best <= us / 1000))
                best = us / 1000;
        return best;
    }

    private static double? RelayedLatency(JsonElement route) =>
        (Child(route, "path_latency_latency_first") ?? Child(route, "path_latency"))?.GetInt32() is > 0 and < RoomMember.UnmeasuredLegMs and var ms ? ms : null;

    private static JsonElement? Child(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var child) && child.ValueKind != JsonValueKind.Null ? child : null;

    /// <summary>Protobuf writes 64-bit numbers as text.</summary>
    private static double? Number(JsonElement? value) => value switch
    {
        { ValueKind: JsonValueKind.Number } number => number.GetDouble(),
        { ValueKind: JsonValueKind.String } text when double.TryParse(text.GetString(), CultureInfo.InvariantCulture, out var number) => number,
        _ => null,
    };

    private static string? Address(JsonElement? inet)
    {
        if (inet is not { } value || Child(value, "address") is not { } address || Child(address, "addr")?.GetUInt32() is not { } number) return null;
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, number);
        return new IPAddress(bytes).ToString();
    }

    /// <summary>A TOML text. TOML reads JSON's escapes.</summary>
    private static string Quote(string text) => $"\"{JsonEncodedText.Encode(text, System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping)}\"";

    private static void Check(int result)
    {
        if (result >= 0) return;
        get_error_msg(out var message);
        var text = message == 0 ? null : Marshal.PtrToStringUTF8(message);
        if (message != 0) free_string(message);
        throw new InvalidOperationException(text ?? "EasyTier failed.");
    }
}

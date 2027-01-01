using System.Buffers.Binary;
using System.Net;

namespace GoodbyeAhmet.Mobile.Core;

/// <summary>Sends the packets meant for the room to the other members.</summary>
/// <param name="address">This phone's address in the room.</param>
public sealed class RoomRoute(IPAddress address, SendPacket send)
{
    public const int PrefixLength = 24; // what EasyTier hands out
    private const uint Mask = uint.MaxValue << (32 - PrefixLength);
    private readonly uint _own = Endpoint4.AddressOf(address);

    public string Address { get; } = address.ToString();
    public string Network { get; } = new Endpoint4(Endpoint4.AddressOf(address) & Mask, 0).ToIPEndPoint().Address.ToString();

    /// <summary>Returns false for packets that are not for the room.</summary>
    public bool TrySend(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < Packet.IpHeader || packet[0] >> 4 != 4) return false;
        var to = BinaryPrimitives.ReadUInt32BigEndian(packet[16..]);
        // Games look for others on the local network by calling everybody.
        if ((to & Mask) != (_own & Mask) && to != uint.MaxValue) return false;
        if (BinaryPrimitives.ReadUInt32BigEndian(packet[12..]) == _own) send(packet);
        return true;
    }
}

public delegate void SendPacket(ReadOnlySpan<byte> packet);

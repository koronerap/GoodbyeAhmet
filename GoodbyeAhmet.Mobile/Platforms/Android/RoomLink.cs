using System.Runtime.InteropServices;
using Android.OS;
using GoodbyeAhmet.Mobile.Core;

namespace GoodbyeAhmet.Mobile.Platforms.Android;

/// <summary>
/// Joins the VPN interface with EasyTier. Android allows one VPN interface, so EasyTier
/// does not get it directly but one end of a pair of sockets that carry whole packets.
/// </summary>
internal sealed unsafe partial class RoomLink : IDisposable
{
    private const int Unix = 1, SeqPacket = 5, NonBlocking = 0x800, CloseOnExec = 0x80000;

    [LibraryImport("libc", SetLastError = true)] private static partial int socketpair(int domain, int type, int protocol, int* pair);

    private readonly FdTun _ours;
    private readonly ParcelFileDescriptor _theirs;
    private readonly Thread _reader;

    /// <param name="toApps">Receives every packet that comes from the room.</param>
    public RoomLink(Action<byte[], int> toApps)
    {
        var pair = stackalloc int[2];
        if (socketpair(Unix, SeqPacket | NonBlocking | CloseOnExec, 0, pair) != 0) throw new IOException($"socketpair: {Marshal.GetLastPInvokeError()}");
        _ours = new FdTun(ParcelFileDescriptor.AdoptFd(pair[0])!);
        _theirs = ParcelFileDescriptor.AdoptFd(pair[1])!;
        _reader = new Thread(() =>
        {
            var buffer = new byte[Packet.MaxSize];
            int n;
            while ((n = _ours.Read(buffer)) > 0) toApps(buffer, n);
        }) { Name = "RoomLink", IsBackground = true };
        _reader.Start();
    }

    public int Descriptor => _theirs.Fd;

    public void Send(ReadOnlySpan<byte> packet) => _ours.Write(packet);

    /// <summary>Call only after EasyTier has stopped using its end.</summary>
    public void Dispose()
    {
        _ours.Stop();
        _reader.Join(3000);
        _ours.Dispose();
        _theirs.Close();
    }
}

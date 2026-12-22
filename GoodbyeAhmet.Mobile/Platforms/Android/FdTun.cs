using System.Runtime.InteropServices;
using Android.OS;
using GoodbyeAhmet.Mobile.Core;

namespace GoodbyeAhmet.Mobile.Platforms.Android;

/// <summary>Reads and writes the VPN interface through its file descriptor.</summary>
internal sealed unsafe partial class FdTun : ITun, IDisposable
{
    private const short PollIn = 1;
    private const int Interrupted = 4, TryAgain = 11;

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd { public int Fd; public short Events, Revents; }

    [LibraryImport("libc", SetLastError = true)] private static partial int poll(PollFd* fds, nuint count, int timeout);
    [LibraryImport("libc", SetLastError = true)] private static partial nint read(int fd, byte* buffer, nint count);
    [LibraryImport("libc", SetLastError = true)] private static partial nint write(int fd, byte* buffer, nint count);

    private readonly ParcelFileDescriptor _tun;
    private readonly ParcelFileDescriptor[] _wake;
    private readonly int _fd, _wakeRead, _wakeWrite;
    // Writers hold this shared, so the descriptor is never closed under them.
    private readonly ReaderWriterLockSlim _open = new();
    private bool _closed;

    public FdTun(ParcelFileDescriptor tun)
    {
        _tun = tun;
        _fd = tun.Fd;
        _wake = ParcelFileDescriptor.CreatePipe()!;
        (_wakeRead, _wakeWrite) = (_wake[0].Fd, _wake[1].Fd);
    }

    public int Read(byte[] buffer)
    {
        var fds = stackalloc PollFd[2];
        while (true)
        {
            fds[0] = new PollFd { Fd = _fd, Events = PollIn };
            fds[1] = new PollFd { Fd = _wakeRead, Events = PollIn };
            if (poll(fds, 2, -1) < 0 && Marshal.GetLastPInvokeError() != Interrupted) return 0;
            if (fds[1].Revents != 0) return 0;
            if (fds[0].Revents == 0) continue;
            fixed (byte* p = buffer)
            {
                var n = read(_fd, p, buffer.Length);
                if (n > 0) return (int)n;
                if (n == 0 || Marshal.GetLastPInvokeError() is not (Interrupted or TryAgain)) return 0;
            }
        }
    }

    public void Write(ReadOnlySpan<byte> packet)
    {
        _open.EnterReadLock();
        try
        {
            // A packet that cannot be written is lost; TCP and DNS try again.
            if (!_closed) fixed (byte* p = packet) write(_fd, p, packet.Length);
        }
        finally { _open.ExitReadLock(); }
    }

    /// <summary>Makes <see cref="Read"/> return 0.</summary>
    public void Stop()
    {
        byte b = 1;
        write(_wakeWrite, &b, 1);
    }

    public void Dispose()
    {
        _open.EnterWriteLock();
        try
        {
            if (_closed) return;
            _closed = true;
            _tun.Close();
            foreach (var end in _wake) end.Close();
        }
        finally { _open.ExitWriteLock(); }
    }
}

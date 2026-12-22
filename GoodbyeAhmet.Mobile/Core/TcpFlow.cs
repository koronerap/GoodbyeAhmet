using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace GoodbyeAhmet.Mobile.Core;

/// <summary>
/// One TCP connection made by an app. This end answers the app's packets as the
/// server would, and carries the data over a normal socket to the real server.
/// </summary>
internal sealed class TcpFlow
{
    private const int WindowShift = 4;
    private const int ReceiveBuffer = 256 * 1024;
    private const int MaxInFlight = 1024 * 1024;
    private const int MaxRetries = 8;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan HelloWait = TimeSpan.FromMilliseconds(400);

    private readonly record struct Segment(uint Seq, byte[] Data, int Length);

    private readonly TunEngine _engine;
    private readonly Endpoint4 _app, _server;
    private readonly IPEndPoint _target;
    private readonly bool _disguise;
    private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
    private readonly CancellationTokenSource _cts = new();
    private readonly object _lock = new();

    // App to server
    private readonly Queue<(byte[] Data, int Length)> _outgoing = new();
    private readonly SemaphoreSlim _outgoingReady = new(0);
    private uint _receiveNext;
    private int _queued;
    private int _lastWindow = ReceiveBuffer;
    private bool _appClosed;

    // Server to app
    private readonly Queue<Segment> _unacked = new();
    private readonly SemaphoreSlim _windowOpened = new(0, 1);
    private readonly int _mss;
    private readonly int _appShift;
    private readonly bool _scaling;
    private uint _sendNext, _sendAcked, _recoverUntil;
    private int _appWindow;
    private int _duplicateAcks, _retries;
    private bool _recovering, _finSent;

    private bool _established, _closed;
    private long _lastActivity = Environment.TickCount64, _lastProgress = Environment.TickCount64;

    public TcpFlow(TunEngine engine, Endpoint4 app, Endpoint4 server, IPEndPoint target, bool disguise, uint seq, int window, ReadOnlySpan<byte> options)
    {
        (_engine, _app, _server, _target, _disguise) = (engine, app, server, target, disguise);
        _receiveNext = seq + 1;
        _sendNext = _sendAcked = (uint)Random.Shared.NextInt64(uint.MaxValue);
        _appWindow = window; // never scaled in a SYN
        _mss = 536;
        while (options.Length > 1 && options[0] != 0)
        {
            if (options[0] == 1) { options = options[1..]; continue; }
            int size = options[1];
            if (size < 2 || size > options.Length) break;
            if (options[0] == 2 && size == 4) _mss = Math.Clamp((int)BinaryPrimitives.ReadUInt16BigEndian(options[2..]), 200, Packet.Mtu - 40);
            if (options[0] == 3 && size == 3) (_scaling, _appShift) = (true, Math.Min((int)options[2], 14));
            options = options[size..];
        }
    }

    public async Task RunAsync()
    {
        try
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
            {
                timeout.CancelAfter(ConnectTimeout);
                await _socket.ConnectAsync(_target, timeout.Token).ConfigureAwait(false);
            }
            // Only now is the app told that it is connected, so a dead server
            // looks dead and the app can try another address.
            lock (_lock)
            {
                if (_closed) return;
                _established = true;
                SendSynAck();
                _sendNext++;
                _lastProgress = Environment.TickCount64;
            }
            await Task.WhenAll(UploadAsync(), DownloadAsync()).ConfigureAwait(false);
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException)
        {
            Close(reset: true);
        }
    }

    // ---- From the app -------------------------------------------------------

    public void OnPacket(uint seq, uint ack, TcpFlags flags, int window, ReadOnlySpan<byte> payload)
    {
        lock (_lock)
        {
            if (_closed) return;
            _lastActivity = Environment.TickCount64;
            if (flags.HasFlag(TcpFlags.Rst)) { Close(reset: false); return; }
            if (flags.HasFlag(TcpFlags.Syn))
            {
                if (_established) SendSynAck();
                return;
            }
            if (!_established) return;
            if (flags.HasFlag(TcpFlags.Ack)) OnAck(ack, window << (_scaling ? _appShift : 0), payload.Length > 0 || flags.HasFlag(TcpFlags.Fin));

            var fin = flags.HasFlag(TcpFlags.Fin);
            if (payload.Length == 0 && !fin)
            {
                // A keep-alive probe repeats an old byte number and wants an answer.
                if (seq == _receiveNext - 1) SendAck();
                return;
            }

            var skip = (int)(_receiveNext - seq);
            if (skip < 0 || skip > payload.Length || (skip == payload.Length && !fin)) { SendAck(); return; }
            payload = payload[skip..];
            if (payload.Length > 0 && !_appClosed)
            {
                if (_queued + payload.Length > ReceiveBuffer + Packet.Mtu) { SendAck(); return; }
                var copy = ArrayPool<byte>.Shared.Rent(payload.Length);
                payload.CopyTo(copy);
                _outgoing.Enqueue((copy, payload.Length));
                _queued += payload.Length;
                _receiveNext += (uint)payload.Length;
                _outgoingReady.Release();
            }
            if (fin && !_appClosed)
            {
                _appClosed = true;
                _receiveNext++;
                _outgoingReady.Release();
            }
            SendAck();
            CloseIfFinished();
        }
    }

    private void OnAck(uint ack, int window, bool carriesData)
    {
        var advanced = (int)(ack - _sendAcked);
        if (advanced < 0 || (int)(_sendNext - ack) < 0) return;
        var windowChanged = window != _appWindow;
        _appWindow = window;

        if (advanced > 0)
        {
            _sendAcked = ack;
            _retries = _duplicateAcks = 0;
            _lastProgress = Environment.TickCount64;
            while (_unacked.TryPeek(out var s) && (int)(s.Seq + (uint)s.Length - ack) <= 0)
            {
                _unacked.Dequeue();
                ArrayPool<byte>.Shared.Return(s.Data);
            }
            if (_recovering)
            {
                if ((int)(ack - _recoverUntil) >= 0) _recovering = false;
                else ResendOldest();
            }
        }
        else if (!windowChanged && !carriesData && _unacked.Count > 0 && ++_duplicateAcks == 3 && !_recovering)
        {
            (_recovering, _recoverUntil) = (true, _sendNext);
            ResendOldest();
        }
        if (_windowOpened.CurrentCount == 0) _windowOpened.Release();
    }

    private async Task UploadAsync()
    {
        var first = _disguise;
        while (await _outgoingReady.WaitAsync(Timeout.Infinite, _cts.Token).ConfigureAwait(false))
        {
            if (!TryTake(out var data, out var length)) break; // the app closed its side
            try
            {
                if (first)
                {
                    first = false;
                    await SendHelloAsync(data, length).ConfigureAwait(false);
                }
                else await Hello.SendAllAsync(_socket, data.AsMemory(0, length), _cts.Token).ConfigureAwait(false);
            }
            finally { ArrayPool<byte>.Shared.Return(data); }
        }
        _socket.Shutdown(SocketShutdown.Send);
    }

    private async Task SendHelloAsync(byte[] data, int length)
    {
        var hello = new List<byte>(data.AsSpan(0, length).ToArray());
        while (Hello.NeedsMore(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(hello)))
        {
            if (!await _outgoingReady.WaitAsync(HelloWait, _cts.Token).ConfigureAwait(false)) break;
            if (!TryTake(out var more, out var size))
            {
                _outgoingReady.Release(); // leave the end marker for UploadAsync
                break;
            }
            hello.AddRange(more.AsSpan(0, size));
            ArrayPool<byte>.Shared.Return(more);
        }
        var bytes = hello.ToArray();
        await Hello.SendAsync(_socket, bytes, _engine.Options.TrickFor(Hello.HostOf(bytes)), _cts.Token).ConfigureAwait(false);
    }

    private bool TryTake(out byte[] data, out int length)
    {
        lock (_lock)
        {
            if (!_outgoing.TryDequeue(out var item)) { (data, length) = ([], 0); return false; }
            (data, length) = item;
            _queued -= length;
            // Tell an app that was held back that there is room again.
            if (!_closed && _lastWindow < ReceiveBuffer / 2 && ReceiveBuffer - _queued >= ReceiveBuffer / 2) SendAck();
            return true;
        }
    }

    // ---- To the app ---------------------------------------------------------

    private async Task DownloadAsync()
    {
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            while (true)
            {
                int room;
                while ((room = Room()) == 0) await _windowOpened.WaitAsync(_cts.Token).ConfigureAwait(false);
                var n = await _socket.ReceiveAsync(buffer.AsMemory(0, Math.Min(room, 64 * 1024)), SocketFlags.None, _cts.Token).ConfigureAwait(false);
                lock (_lock)
                {
                    if (_closed) return;
                    _lastActivity = Environment.TickCount64;
                    if (_unacked.Count == 0) _lastProgress = _lastActivity;
                    if (n == 0)
                    {
                        _finSent = true;
                        Send(TcpFlags.Fin | TcpFlags.Ack, _sendNext++);
                        CloseIfFinished();
                        return;
                    }
                    for (var i = 0; i < n; i += _mss)
                    {
                        var size = Math.Min(_mss, n - i);
                        var copy = ArrayPool<byte>.Shared.Rent(size);
                        buffer.AsSpan(i, size).CopyTo(copy);
                        _unacked.Enqueue(new Segment(_sendNext, copy, size));
                        Send(i + size >= n ? TcpFlags.Psh | TcpFlags.Ack : TcpFlags.Ack, _sendNext, copy.AsSpan(0, size));
                        _sendNext += (uint)size;
                    }
                }
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private int Room()
    {
        lock (_lock)
        {
            var room = Math.Min(_appWindow, MaxInFlight) - (int)(_sendNext - _sendAcked);
            return room >= Math.Min(_mss, Math.Max(1, _appWindow / 2)) ? room : 0;
        }
    }

    private void ResendOldest()
    {
        if (_unacked.TryPeek(out var s)) Send(TcpFlags.Psh | TcpFlags.Ack, s.Seq, s.Data.AsSpan(0, s.Length));
        else if (_finSent && _sendAcked != _sendNext) Send(TcpFlags.Fin | TcpFlags.Ack, _sendNext - 1);
    }

    /// <summary>Called a few times a second to repeat lost packets and drop dead flows.</summary>
    public void Tick(long now)
    {
        lock (_lock)
        {
            if (_closed || !_established) return;
            var idle = now - _lastActivity;
            if (idle > (_appClosed || _finSent ? 120_000 : 3_600_000)) { Close(reset: true); return; }

            if (now - _lastProgress < 400L << Math.Min(_retries, 6)) return;
            if (_sendAcked != _sendNext)
            {
                if (++_retries > MaxRetries) { Close(reset: true); return; }
                _lastProgress = now;
                (_recovering, _recoverUntil) = (_unacked.Count > 0, _sendNext);
                ResendOldest();
            }
            else if (_appWindow == 0)
            {
                // Ask again in case the packet reopening the window was lost.
                _retries = Math.Min(_retries + 1, 6);
                _lastProgress = now;
                Send(TcpFlags.Ack, _sendNext - 1);
            }
        }
    }

    // ---- Shared -------------------------------------------------------------

    private void SendSynAck()
    {
        ReadOnlySpan<byte> options = [2, 4, (Packet.Mtu - 40) >> 8, (Packet.Mtu - 40) & 255, 1, 3, 3, WindowShift];
        Packet.SendTcp(_engine.Tun, _server, _app, _sendAcked, _receiveNext, TcpFlags.Syn | TcpFlags.Ack, 65535,
            options: _scaling ? options : options[..4]);
    }

    private void SendAck() => Send(TcpFlags.Ack, _sendNext);

    private void Send(TcpFlags flags, uint seq, ReadOnlySpan<byte> payload = default)
    {
        _lastWindow = Math.Max(0, ReceiveBuffer - _queued);
        Packet.SendTcp(_engine.Tun, _server, _app, seq, _receiveNext, flags, _scaling ? _lastWindow >> WindowShift : _lastWindow, payload);
    }

    private void CloseIfFinished()
    {
        if (_appClosed && _finSent && _sendAcked == _sendNext) Close(reset: false);
    }

    public void Close(bool reset)
    {
        lock (_lock)
        {
            if (_closed) return;
            _closed = true;
            if (reset) Packet.SendTcp(_engine.Tun, _server, _app, _sendNext, _receiveNext, TcpFlags.Rst | TcpFlags.Ack, 0);
            while (_unacked.TryDequeue(out var s)) ArrayPool<byte>.Shared.Return(s.Data);
            while (_outgoing.TryDequeue(out var o)) ArrayPool<byte>.Shared.Return(o.Data);
        }
        _cts.Cancel();
        _socket.Dispose();
        _engine.Remove(_app, _server, this);
    }
}

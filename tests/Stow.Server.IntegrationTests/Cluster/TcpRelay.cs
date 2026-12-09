using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Stow.Server.IntegrationTests.Cluster;

/// <summary>
/// Spec 003 design § 14: a loopback relay in front of one node's port, so a test can take the node off the network as
/// a crash does (<see cref="Stop"/>: connections closed, new ones refused) or as a cut cable does
/// (<see cref="Silence"/>: connections left open, nothing passed either way).
/// </summary>
internal sealed class TcpRelay : IAsyncDisposable
{
    private readonly ConcurrentDictionary<Pipe, byte> _pipes = new();
    private TcpListener _listener;
    private CancellationTokenSource _accepting;
    private volatile bool _silent;

    public TcpRelay()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Accept();
    }

    public int Port { get; }

    /// <summary>The node's own port, known once it has started.</summary>
    public int Target { get; set; }

    public bool IsSilent => _silent;

    /// <summary>A crash: every connection is closed, and a new one is refused.</summary>
    public void Stop()
    {
        _accepting?.Cancel();
        _listener?.Stop();
        _listener = null;
        CloseAll();
    }

    /// <summary>A cut cable: connections stay open and pass nothing; new ones are accepted and pass nothing.</summary>
    public void Silence() => _silent = true;

    /// <summary>Back on the network: silenced connections are closed (as a reset would), and new ones pass again.</summary>
    public void Restore()
    {
        if (_silent)
        {
            _silent = false;
            CloseAll();
        }

        if (_listener is null)
        {
            _listener = new TcpListener(IPAddress.Loopback, Port);
            _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _listener.Start();
            Accept();
        }
    }

    public ValueTask DisposeAsync()
    {
        Stop();
        return ValueTask.CompletedTask;
    }

    private void Accept()
    {
        _accepting = new CancellationTokenSource();
        var listener = _listener;
        var token = _accepting.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(token);
                }
                catch (Exception) when (token.IsCancellationRequested || listener.Server is null)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (SocketException)
                {
                    return;
                }

                _ = Task.Run(() => ServeAsync(client));
            }
        });
    }

    private async Task ServeAsync(TcpClient client)
    {
        var pipe = new Pipe(client);
        _pipes[pipe] = 0;
        try
        {
            while (_silent)
            {
                // A connection made while the cable is cut reaches nothing, and is not refused either.
                await Task.Delay(50, pipe.Closing);
            }

            await pipe.Server.ConnectAsync(IPAddress.Loopback, Target, pipe.Closing);
            var down = Pump(client.GetStream(), pipe.Server.GetStream(), pipe.Closing);
            var up = Pump(pipe.Server.GetStream(), client.GetStream(), pipe.Closing);
            await Task.WhenAny(down, up);
        }
        catch (Exception)
        {
            // A closed or refused end ends the pipe.
        }
        finally
        {
            pipe.Dispose();
            _pipes.TryRemove(pipe, out _);
        }
    }

    private async Task Pump(NetworkStream from, NetworkStream to, CancellationToken token)
    {
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var read = await from.ReadAsync(buffer, token);
            if (read == 0)
            {
                return;
            }

            if (!_silent)
            {
                await to.WriteAsync(buffer.AsMemory(0, read), token);
            }
        }
    }

    private void CloseAll()
    {
        foreach (var pipe in _pipes.Keys)
        {
            pipe.Dispose();
        }
    }

    private sealed class Pipe(TcpClient client) : IDisposable
    {
        private readonly CancellationTokenSource _closing = new();
        private int _disposed;

        public TcpClient Client { get; } = client;

        public TcpClient Server { get; } = new();

        public CancellationToken Closing => _closing.Token;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _closing.Cancel();
            Client.Dispose();
            Server.Dispose();
        }
    }
}

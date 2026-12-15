using System.Buffers.Binary;
using BambuBar.Core.App;
using BambuBar.Core.Camera;
using BambuBar.Core.Camera.Decoding;
using BambuBar.Core.Protocol;

namespace BambuBar.Core.Tests.Camera;

/// <summary>The camera's TLS rules against an in-process server, as <see cref="TlsAndMqttTests"/> checks them for MQTT.
/// The Docker camera tests cover the same against the mock camera.</summary>
public class CameraTlsTests
{
    private const string Serial = "01P00CLOOPBACK1";

    /// <summary>Waits for the client's first event, or <paramref name="until"/>, then stops it.</summary>
    private static async Task<CameraEvent?> RunAsync(int port, CameraTransport transport, Action<string?>? onCertificate = null,
        Task? until = null)
    {
        var done = new TaskCompletionSource<CameraEvent?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = CameraClient.Create(new CameraConfig
        {
            Host = "127.0.0.1", Port = port, Serial = Serial, AccessCode = "12345678", Transport = transport,
            OnCertificate = leaf => onCertificate?.Invoke(BambuTrust.CommonName(leaf)),
        });
        client.OnEvent = e => done.TrySetResult(e);
        client.Start();
        var first = await Task.WhenAny(done.Task, until ?? Task.Delay(Timeout.Infinite, TestContext.Current.CancellationToken))
            .WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
        client.OnEvent = null;
        client.Stop();
        await client.Completion.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        return first == done.Task ? await done.Task : null;
    }

    /// <summary>Ledger §4.1: a resumed TLS session skips the certificate callback, and with it the serial check. Every
    /// RTSPS connection must do a full handshake and show the certificate.</summary>
    [Fact]
    public async Task EveryRtspsConnectionShowsTheCertificate()
    {
        var requests = 0;
        var describe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new LoopbackTlsServer(Serial, async (tls, token) =>
        {
            // Wait for the DESCRIBE, then read until the client hangs up, so the session ends cleanly and could be resumed.
            var buffer = new byte[1024];
            while (await tls.ReadAsync(buffer, token) is > 0 and var n)
            {
                if (System.Text.Encoding.ASCII.GetString(buffer, 0, n).StartsWith("DESCRIBE ", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref requests);
                    describe.TrySetResult();
                }
            }
        });
        var names = new List<string?>();
        for (var i = 0; i < 3; i++)
        {
            describe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var failure = await RunAsync(server.Port, CameraTransport.Rtsps, name => { lock (names) names.Add(name); },
                until: describe.Task);
            Assert.Null(failure);
        }
        Assert.Equal([Serial, Serial, Serial], names);
        Assert.Equal(3, server.Handshakes);
        Assert.Equal(3, requests);
    }

    /// <summary>The camera accepts a certificate that doesn't chain to a Bambu root, as Bambu Studio does (an H3C's
    /// camera presents one), on either port.</summary>
    [Theory]
    [InlineData(CameraTransport.Rtsps)]
    [InlineData(CameraTransport.Jpeg)]
    public async Task UnverifiedCertificateIsAccepted(CameraTransport transport)
    {
        var request = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new LoopbackTlsServer(Serial, async (tls, token) =>
        {
            var buffer = new byte[256];
            while (await tls.ReadAsync(buffer, token) > 0) request.TrySetResult();
        });
        Assert.Null(await RunAsync(server.Port, transport, until: request.Task));
    }

    private sealed class Viewer : ICameraViewer
    {
        public bool IsOnScreen => true;
    }

    [Fact]
    public async Task SilentJpegConnectionIsClosedAndTheNextConnectionShowsAPicture()
    {
        Assert.SkipUnless(FFmpeg.Status.IsAvailable, FFmpegStatus.Message);
        var token = TestContext.Current.CancellationToken;
        var jpeg = File.ReadAllBytes(AnnexBStream.Fixture("frame-720p.jpg"));
        var header = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(header, jpeg.Length);
        using var socketsClosed = new SemaphoreSlim(0);
        await using var server = new LoopbackTlsServer(Serial, async (tls, stop) =>
        {
            await tls.ReadExactlyAsync(new byte[80], stop);
            await tls.WriteAsync(header, stop);
            await tls.WriteAsync(jpeg, stop);
            try { while (await tls.ReadAsync(new byte[1], stop) != 0) { } }
            finally { socketsClosed.Release(); }
        });

        using var context = new SerialContext();
        using var pictures = new SemaphoreSlim(0);
        var viewer = new Viewer();
        var feed = context.Invoke(() =>
        {
            var feed = new CameraFeed(() => new CameraSituation
            {
                Host = "127.0.0.1", Serial = Serial, AccessCode = "12345678",
                Transport = CameraTransport.Jpeg, IsOnline = true, ShowsCamera = true,
            }, new CameraServices { Client = c => CameraClient.Create(c with { Port = server.Port }) });
            feed.FrameChanged += () => { if (feed.Frame is not null) pictures.Release(); };
            feed.Attach(viewer);
            return feed;
        });
        try
        {
            Assert.True(await pictures.WaitAsync(TimeSpan.FromSeconds(5), token));
            Assert.True(await socketsClosed.WaitAsync(TimeSpan.FromSeconds(20), token));
            Assert.True(await pictures.WaitAsync(TimeSpan.FromSeconds(5), token));
            Assert.Equal(2, server.Handshakes);
        }
        finally
        {
            context.Send(_ => feed.Dispose(), null);
            await feed.WhenStopped.WaitAsync(TimeSpan.FromSeconds(3), token);
        }
        Assert.True(await socketsClosed.WaitAsync(TimeSpan.FromSeconds(3), token));
        GC.KeepAlive(viewer);
    }

    [Fact]
    public async Task NothingListeningIsUnreachable()
    {
        using var probe = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
        probe.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        var port = ((System.Net.IPEndPoint)probe.LocalEndPoint!).Port;
        probe.Dispose();
        var failed = Assert.IsType<CameraEvent.Failed>(await RunAsync(port, CameraTransport.Rtsps));
        var unreachable = Assert.IsType<CameraFailure.Unreachable>(failed.Failure);
        Assert.False(unreachable.IsPermanent);
    }

    [Theory]
    [InlineData("X1C", CameraTransport.Rtsps)]
    [InlineData("P2S", CameraTransport.Rtsps)]
    [InlineData("P1S", CameraTransport.Jpeg)]
    [InlineData("A1 mini", CameraTransport.Jpeg)]
    public void TransportForModel(string model, CameraTransport transport)
    {
        Assert.Equal(transport, CameraTransports.ForModel(model));
        Assert.Equal(transport == CameraTransport.Rtsps ? 322 : 6000, transport.Port());
    }
}

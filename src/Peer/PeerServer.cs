using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FrameBridge;

internal sealed record PeerAddress(IPAddress Address, string Label)
{
    public override string ToString() => Label;
    public static bool Private(IPAddress address) => address.GetAddressBytes() switch
    {
        [10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _] => true,
        _ => false
    };

    public static PeerAddress[] List()
    {
        var result = new List<PeerAddress> { new(IPAddress.Loopback, "USB · 로컬") };
        try
        {
            foreach (var address in NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address).Where(Private).Distinct())
                result.Add(new PeerAddress(address, address.ToString()));
        }
        catch (NetworkInformationException) { }
        return result.ToArray();
    }
}

internal sealed class PeerServer
{
    public const int Port = 47258;
    public required Action<string, int> Listening { get; init; }
    public required Func<PeerSession, CancellationToken, Task<bool>> Approve { get; init; }
    public required Func<PeerSession, Task> Connected { get; init; }
    public required Func<Task> Disconnected { get; init; }

    public async Task Run(IPAddress address, CancellationToken stop, int port = Port)
    {
        if (!IPAddress.IsLoopback(address) && !PeerAddress.Private(address))
            throw new ArgumentException("Select a local IPv4 interface.");
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=FrameBridge", rsa, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        using var issued = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddHours(12));
        // Schannel must be able to open the private key. Do not persist or export a PFX file.
        using var cert = ImportForSchannel(issued);
        string pin = Convert.ToHexString(SHA256.HashData(cert.RawData))[..16];
        using var listener = new TcpListener(address, port);
        listener.Start(1);
        Listening(pin, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var done = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var discovery = IPAddress.IsLoopback(address) ? Task.CompletedTask : Discover(address, done.Token);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var client = await listener.AcceptTcpClientAsync(stop);
                using var life = CancellationTokenSource.CreateLinkedTokenSource(stop);
                using var close = life.Token.Register(client.Dispose);
                try
                {
                    client.NoDelay = true;
                    using var ssl = new SslStream(client.GetStream());
                    using var handshake = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
                    handshake.CancelAfter(TimeSpan.FromSeconds(10));
                    await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
                        ServerCertificate = cert, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                        AllowRenegotiation = false, AllowTlsResume = false
                    }, handshake.Token);
                    long id = BitConverter.ToInt64(RandomNumberGenerator.GetBytes(8)) & long.MaxValue;
                    var session = new PeerSession(ssl, Math.Max(1L, id), life.Token);
                    byte[] hello = PeerSession.Hello(session.Id);
                    await ssl.WriteAsync(hello, handshake.Token);
                    var echo = new byte[hello.Length];
                    await ssl.ReadExactlyAsync(echo, handshake.Token);
                    if (!echo.AsSpan().SequenceEqual(hello)) throw new InvalidDataException("Version mismatch");
                    handshake.CancelAfter(TimeSpan.FromSeconds(45));
                    bool accepted = await Approve(session, handshake.Token).WaitAsync(handshake.Token);
                    await ssl.WriteAsync(new byte[] { accepted ? (byte)1 : (byte)0 }, handshake.Token);
                    if (!accepted) continue;
                    await Connected(session);
                    await session.ReadLoop();
                }
                catch (Exception error) when (error is IOException or SocketException or AuthenticationException
                    or ObjectDisposedException or OperationCanceledException or InvalidDataException) { }
                finally
                {
                    life.Cancel();
                    await Disconnected();
                }
            }
        }
        finally { done.Cancel(); await discovery; }
    }

    private static X509Certificate2 ImportForSchannel(X509Certificate2 issued)
    {
        byte[] bytes = issued.Export(X509ContentType.Pfx);
        try { return new X509Certificate2(bytes, (string?)null, X509KeyStorageFlags.UserKeySet); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    // Discovery identifies a candidate only. The TLS pin never travels in UDP.
    private static async Task Discover(IPAddress address, CancellationToken stop)
    {
        try
        {
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, Port));
            while (true)
            {
                var request = await udp.ReceiveAsync(stop);
                if (!PeerAddress.Private(request.RemoteEndPoint.Address) ||
                    !request.Buffer.AsSpan().SequenceEqual("FB05?"u8)) continue;
                var reply = System.Text.Encoding.ASCII.GetBytes("FB05!" + address);
                await udp.SendAsync(reply, request.RemoteEndPoint, stop);
            }
        }
        catch (Exception error) when (error is SocketException or OperationCanceledException) { }
    }
}

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;

const string address = "47.98.138.24";
if (args.Length > 1 || (args.Length == 1 && Uri.CheckHostName(args[0]) != UriHostNameType.Dns))
{
    Console.Error.WriteLine("用法：CertificateCheck [可选的 SNI 域名]");
    return 1;
}

string? domain = args.Length == 0 ? null : new System.Globalization.IdnMapping().GetAscii(args[0]);
var sent = new List<X509Certificate2>();
try
{
    Console.WriteLine($"连接 {address}:443，SNI：{domain ?? "无"}");
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    using var socket = new TcpClient();
    await socket.ConnectAsync(IPAddress.Parse(address), 443, timeout.Token);
    using var registration = timeout.Token.Register(socket.Dispose);
    var tls = new TlsClientProtocol(socket.GetStream());
    tls.Connect(new CertificateClient(domain, sent));
    socket.Close();
    if (sent.Count == 0)
        throw new InvalidDataException("服务器未发送证书。");

    var folder = Directory.CreateDirectory(Path.Combine("certificates", $"{address}-{DateTime.Now:yyyyMMdd-HHmmss-fffffff}"));
    Console.WriteLine($"服务器发送了 {sent.Count} 张证书，保存目录：{folder.FullName}");
    for (int i = 0; i < sent.Count; i++)
    {
        var cert = sent[i];
        string name = $"{i + 1:D2}.pem";
        File.WriteAllText(Path.Combine(folder.FullName, name), cert.ExportCertificatePem());
        Console.WriteLine($"{name}：{cert.Subject}\n  签发者：{cert.Issuer}\n  到期时间：{cert.NotAfter:u}");
    }

    using var chain = new X509Chain();
    chain.ChainPolicy.DisableCertificateDownloads = true;
    chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
    chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
    foreach (var cert in sent.Skip(1))
        chain.ChainPolicy.ExtraStore.Add(cert);

    bool trusted = chain.Build(sent[0]);
    bool matches = sent[0].MatchesHostname(domain ?? address);
    Console.WriteLine($"名称匹配：{matches}；本机链验证（不检查吊销）：{trusted}");
    foreach (var status in chain.ChainStatus)
        Console.WriteLine($"{status.Status}：{status.StatusInformation.Trim()}");

    bool missing = false;
    if (chain.ChainStatus.Any(s => s.Status.HasFlag(X509ChainStatusFlags.PartialChain)))
    {
        var last = chain.ChainElements[^1].Certificate;
        Console.WriteLine($"链不完整，未找到签发者：{last.Issuer}。可能缺中间证书，或本机缺少根证书。");
        return 2;
    }

    // 系统可能从本机缓存补齐中间证书；信任根通常不由服务器发送。
    for (int i = 1; i < chain.ChainElements.Count - 1; i++)
    {
        var intermediate = chain.ChainElements[i].Certificate;
        if (!sent.Any(c => c.RawDataMemory.Span.SequenceEqual(intermediate.RawDataMemory.Span)))
        {
            missing = true;
            Console.WriteLine($"本机验证路径使用了服务器未发送的中间证书：{intermediate.Subject}");
        }
    }
    if (trusted && !missing)
        Console.WriteLine("本机验证路径未发现缺失的中间证书。");
    return trusted && matches && !missing ? 0 : 2;
}
catch (Exception ex) when (ex is IOException or SocketException or CryptographicException or UnauthorizedAccessException or OperationCanceledException or ObjectDisposedException)
{
    Console.Error.WriteLine($"拉取或检查失败：{ex.Message}");
    return 1;
}
finally
{
    foreach (var cert in sent)
        cert.Dispose();
}

// 仅采集 TLS 握手中的原始证书列表，不发送应用数据或客户端凭据。
file sealed class CertificateClient(string? domain, List<X509Certificate2> sent)
    : DefaultTlsClient(new BcTlsCrypto()), TlsAuthentication
{
    protected override IList<ServerName>? GetSniServerNames() => domain is null
        ? null : [new ServerName(NameType.host_name, Encoding.ASCII.GetBytes(domain))];

    public override TlsAuthentication GetAuthentication() => this;

    TlsCredentials? TlsAuthentication.GetClientCredentials(Org.BouncyCastle.Tls.CertificateRequest request) => null;

    void TlsAuthentication.NotifyServerCertificate(TlsServerCertificate serverCertificate)
    {
        foreach (var cert in serverCertificate.Certificate.GetCertificateList())
            sent.Add(new X509Certificate2(cert.GetEncoded()));
    }
}

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using TCFModManager.Core.Services;

namespace TCFModManager.Core.ServerMap.Hosting;

// SPT's own certificate, so a player who trusts the server has nothing more to trust. SPT 4.1 and
// later keep it as server.crt and server.key in user\certs, 4.0 as certificate.pfx.
public static class SptCertificate
{
    public static X509Certificate2? Load(string serverDirectory)
    {
        var certs = Path.Combine(serverDirectory, "user", "certs");
        var pem = Path.Combine(certs, "server.crt");
        var key = Path.Combine(certs, "server.key");
        var pfx = Path.Combine(certs, "certificate.pfx");

        try
        {
            if (File.Exists(pem) && File.Exists(key))
            {
                using var read = X509Certificate2.CreateFromPemFile(pem, key);
                return X509CertificateLoader.LoadPkcs12(read.Export(X509ContentType.Pfx), null);
            }

            return File.Exists(pfx) ? X509CertificateLoader.LoadPkcs12FromFile(pfx, null) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {
            AppLog.Warn("ServerMap", $"couldn't read SPT's certificate in {certs}: {ex.Message}");
            return null;
        }
    }
}

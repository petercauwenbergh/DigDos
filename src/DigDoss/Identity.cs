using System.DirectoryServices.Protocols;
using System.Net;
using System.Text.RegularExpressions;

namespace DigDoss;

public interface IIdentity
{
    Task<string?> Verify(string user, string password, CancellationToken ct);
}

public sealed class AdIdentity(Settings settings) : IIdentity
{
    public Task<string?> Verify(string user, string password, CancellationToken ct)
    {
        var directory = settings.Directory;
        if (!Regex.IsMatch(user, @"\A[a-zA-Z0-9._-]{1,64}\z") || password.Length is 0 or > 256)
            return Task.FromResult<string?>(null);

        return Task.Run(() =>
        {
            var upn = (user + "@" + directory.UpnSuffix).ToLowerInvariant();
            using var connection = new LdapConnection(new LdapDirectoryIdentifier(directory.Host, directory.Port))
            {
                AuthType = AuthType.Basic,
                Timeout = TimeSpan.FromSeconds(5)
            };
            connection.SessionOptions.ProtocolVersion = 3;
            connection.SessionOptions.SecureSocketLayer = true;
            connection.SessionOptions.ReferralChasing = ReferralChasingOptions.None;
            try { connection.Bind(new NetworkCredential(upn, password)); return upn; }
            catch (LdapException ex) when (ex.ErrorCode == 49) { return null; }
            catch (LdapException) { throw new UpstreamException(); }
        }, ct);
    }
}

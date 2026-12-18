using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

using Dapper;

using Kautuka.Security;

using Microsoft.Data.Sqlite;

namespace Kautuka.Gateway.Domain.Auth;

internal sealed record RemoteCleanup(string KeyId, string Marker, long? AbsentSince);

internal sealed class RemoteDeviceStore : IDisposable
{
    private readonly string connectionString;
    private readonly string devicePath;
    private readonly TimeProvider clock;
    private readonly Lock gate = new();
    private readonly Dictionary<string, (string UserId, CancellationTokenSource Source)> streams = new(StringComparer.Ordinal);
    internal X509Certificate2 ServerCertificate { get; }

    public RemoteDeviceStore(KautukaDatabase database, TimeProvider clock)
        : this(database.ConnectionString, database.DataDirectory, clock) { }

    internal RemoteDeviceStore(string connectionString, string directory, TimeProvider clock)
    {
        // The Gateway registry validates an exact schema on startup. Attach a private
        // device registry so enrollment can check current users in one SQL statement
        // without adding tables to the main schema or leaking attachments via pooling.
        this.connectionString = new SqliteConnectionStringBuilder(connectionString)
        {
            Pooling = false,
            Cache = SqliteCacheMode.Private,
        }.ToString();
        devicePath = Path.Combine(directory, "remote-devices.db");
        this.clock = clock;
        ServerCertificate = LoadIdentity(directory);
        using var db = Open();
        db.Execute("""
            CREATE TABLE IF NOT EXISTS devices.remote_devices(
                id TEXT PRIMARY KEY, user_id TEXT NOT NULL, issuer TEXT NOT NULL,
                secret_hash TEXT UNIQUE, expires INTEGER NOT NULL, label TEXT NOT NULL DEFAULT '',
                fingerprint TEXT UNIQUE, confirmation TEXT, approved INTEGER NOT NULL DEFAULT 0,
                generation INTEGER NOT NULL, issuer_generation INTEGER NOT NULL, issuer_device TEXT);
            CREATE TABLE IF NOT EXISTS devices.remote_access_state(
                singleton INTEGER PRIMARY KEY CHECK(singleton=1), paused INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS devices.managed_enrollments(
                invitation_id TEXT PRIMARY KEY, key_id TEXT UNIQUE NOT NULL, marker TEXT UNIQUE NOT NULL,
                revoked INTEGER NOT NULL DEFAULT 0, absent_since INTEGER);
            INSERT OR IGNORE INTO remote_access_state VALUES(1,0);
            """);
        SetupPossession.RestrictToOwner(devicePath);
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        try
        {
            db.Open();
            db.Execute("ATTACH DATABASE @devicePath AS devices", new { devicePath });
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    private static X509Certificate2 LoadIdentity(string directory)
    {
        string path = Path.Combine(directory, "remote-gateway.pfx");
        if (!File.Exists(path))
        {
            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=kautuka.internal", key, HashAlgorithmName.SHA256);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName("kautuka.internal");
            request.CertificateExtensions.Add(names.Build());
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            using X509Certificate2 cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(5));
            byte[] pfx = cert.Export(X509ContentType.Pkcs12);
            try { OwnerOnlySecretFile.WriteAllBytes(path, pfx); }
            finally { CryptographicOperations.ZeroMemory(pfx); }
        }
        SetupPossession.RestrictToOwner(path);
        // Schannel requires an imported key handle. DefaultKeySet releases it on disposal.
        return X509CertificateLoader.LoadPkcs12FromFile(path, null,
            OperatingSystem.IsWindows() ? X509KeyStorageFlags.DefaultKeySet : X509KeyStorageFlags.EphemeralKeySet);
    }

    private long Now => clock.GetUtcNow().ToUnixTimeSeconds();
    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    private static bool Paused(SqliteConnection db) => db.ExecuteScalar<bool>("SELECT paused FROM remote_access_state WHERE singleton=1");

    public JsonObject? Invite(string issuer, string userId, bool remote, string? issuerDevice = null)
    {
        using var db = Open();
        string secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        string id = Guid.NewGuid().ToString("N");
        DateTimeOffset expiry = clock.GetUtcNow().Add(remote ? TimeSpan.FromHours(24) : TimeSpan.FromMinutes(5));
        db.Execute("DELETE FROM remote_devices WHERE approved=0 AND expires<=@now", new { now = Now });
        // Check both live account roles and pause in the insert itself. An administrator
        // can sponsor a member's device, never another administrator's credentials.
        if (db.Execute("""
            INSERT INTO remote_devices(id,issuer,user_id,secret_hash,expires,generation,issuer_generation,issuer_device)
            SELECT @id,@issuer,@userId,@hash,@expires,
                COALESCE((SELECT generation FROM auth_user_session_generations WHERE user_id=@userId),0),
                COALESCE((SELECT generation FROM auth_user_session_generations WHERE user_id=@issuer),0),@issuerDevice
            FROM runtime_users i, runtime_users u
            WHERE i.user_id=@issuer AND u.user_id=@userId AND i.is_active AND u.is_active
                AND ((@issuer=@userId AND NOT @remote AND @issuerDevice IS NULL) OR i.role='admin')
                AND (@issuer=@userId OR u.role='user')
                AND (@issuerDevice IS NULL OR EXISTS (
                    SELECT 1 FROM remote_devices d WHERE d.fingerprint=@issuerDevice AND d.user_id=@issuer
                    AND d.approved=1 AND d.issuer=d.user_id AND d.generation=COALESCE(
                        (SELECT generation FROM auth_user_session_generations WHERE user_id=@issuer),0)))
                AND (SELECT paused FROM remote_access_state WHERE singleton=1)=0
            """, new { id, issuer, userId, hash = Hash(secret), expires = expiry.ToUnixTimeSeconds(), remote, issuerDevice }) != 1)
            return null;
        return new JsonObject
        {
            ["id"] = id,
            ["secret"] = secret,
            ["certificate"] = Convert.ToBase64String(ServerCertificate.RawData),
            ["expiresAt"] = expiry.ToString("O", CultureInfo.InvariantCulture),
        };
    }

    // Check authority in the same statement that consumes or confirms the invitation.
    // A revoked invitation must not reserve the phone's unique fingerprint.
    private const string PendingAuthority = """
        AND approved=0 AND expires>@now AND (SELECT paused FROM remote_access_state WHERE singleton=1)=0
        AND generation=COALESCE((SELECT generation FROM auth_user_session_generations WHERE user_id=remote_devices.user_id),0)
        AND issuer_generation=COALESCE((SELECT generation FROM auth_user_session_generations WHERE user_id=remote_devices.issuer),0)
        AND EXISTS (SELECT 1 FROM runtime_users i, runtime_users u
            WHERE i.user_id=remote_devices.issuer AND u.user_id=remote_devices.user_id AND i.is_active AND u.is_active
            AND (i.user_id=u.user_id OR (i.role='admin' AND u.role='user')))
        AND (issuer_device IS NULL OR EXISTS (SELECT 1 FROM remote_devices d
            WHERE d.fingerprint=remote_devices.issuer_device AND d.user_id=remote_devices.issuer AND d.approved=1))
        """;

    public string? Claim(string id, string secret, string fingerprint, string label)
    {
        using var db = Open();
        string code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        // Consume the invitation and bind its confirmation to exactly one TLS key.
        return db.Execute("""
            UPDATE remote_devices SET fingerprint=@fingerprint, label=@label, secret_hash=NULL,
                confirmation=@code, expires=MIN(expires,@now+300)
            WHERE id=@id AND secret_hash=@hash AND fingerprint IS NULL
              AND NOT EXISTS (SELECT 1 FROM remote_devices WHERE fingerprint=@fingerprint)
            """ + " " + PendingAuthority, new { id, hash = Hash(secret), fingerprint, label, code, now = Now }) == 1 ? code : null;
    }

    public bool Approve(string id, string recipient, string code, string? approvingDevice = null)
    {
        using var db = Open();
        return db.Execute("""
            UPDATE remote_devices SET approved=1,confirmation=NULL
            WHERE id=@id AND user_id=@recipient AND confirmation=@code AND fingerprint IS NOT NULL
              AND (@approvingDevice IS NULL OR EXISTS (
                  SELECT 1 FROM remote_devices a
                  WHERE a.fingerprint=@approvingDevice AND a.user_id=@recipient AND a.approved=1
                    AND a.generation=remote_devices.generation
                    AND (a.user_id=a.issuer OR EXISTS (
                        SELECT 1 FROM runtime_users u WHERE u.user_id=@recipient AND u.role='user'))))
            """ + " " + PendingAuthority, new { id, recipient, code, approvingDevice, now = Now }) == 1;
    }

    private const string Revoked = """
                d.generation<>COALESCE((SELECT generation FROM auth_user_session_generations WHERE user_id=d.user_id),0)
                OR NOT EXISTS (SELECT 1 FROM runtime_users u WHERE u.user_id=d.user_id AND u.is_active
                    AND (d.user_id=d.issuer OR u.role='user'))
                OR (d.approved=0 AND (
                    d.issuer_generation<>COALESCE((SELECT generation FROM auth_user_session_generations WHERE user_id=d.issuer),0)
                    OR NOT EXISTS (SELECT 1 FROM runtime_users i WHERE i.user_id=d.issuer AND i.is_active
                        AND (d.user_id=d.issuer OR i.role='admin'))
                    OR (d.issuer_device IS NOT NULL AND NOT EXISTS (SELECT 1 FROM remote_devices src
                        WHERE src.fingerprint=d.issuer_device AND src.user_id=d.issuer AND src.approved=1))))
        """;

    // Independent of remote_devices so expiry, account revocation and explicit removal
    // all survive restarts and a concurrent cancellation during key issuance.
    internal bool AttachAuthKey(string id, string keyId, string marker)
    {
        if (keyId.Length is < 1 or > 128 || !keyId.All(char.IsAsciiLetterOrDigit)
            || marker.Length != 64 || !marker.All(char.IsAsciiHexDigitLower)) return false;
        using var db = Open();
        return db.Execute("""
            INSERT OR IGNORE INTO managed_enrollments(invitation_id,key_id,marker)
            VALUES(@id,@keyId,@marker)
            """, new { id, keyId, marker }) == 1;
    }

    internal IReadOnlyList<RemoteCleanup> PendingCleanup()
    {
        using var db = Open();
        db.Execute($"""
            UPDATE managed_enrollments SET revoked=1
            WHERE revoked=0 AND NOT EXISTS (
                SELECT 1 FROM remote_devices d WHERE d.id=managed_enrollments.invitation_id
                AND (d.approved=1 OR d.expires>@now) AND NOT ({Revoked}))
            """, new { now = Now });
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT key_id,marker,absent_since FROM managed_enrollments WHERE revoked=1 ORDER BY rowid";
        using var reader = cmd.ExecuteReader();
        List<RemoteCleanup> rows = [];
        while (reader.Read())
            rows.Add(new(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetInt64(2)));
        return rows;
    }

    internal void CompleteCleanup(RemoteCleanup work, bool absent)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.Parameters.AddWithValue("@keyId", work.KeyId);
        cmd.Parameters.AddWithValue("@marker", work.Marker);
        // A key may have just been exchanged. Allow time for control-plane inventory
        // to converge, requiring a second successful scan before forgetting it.
        if (absent && (work.AbsentSince is null || work.AbsentSince > Now - 300))
        {
            cmd.Parameters.AddWithValue("@now", Now);
            cmd.CommandText = """
                UPDATE managed_enrollments SET absent_since=COALESCE(absent_since,@now)
                WHERE key_id=@keyId AND marker=@marker AND revoked=1
                """;
        }
        else cmd.CommandText = "DELETE FROM managed_enrollments WHERE key_id=@keyId AND marker=@marker AND revoked=1";
        cmd.ExecuteNonQuery();
    }

    public JsonObject List(string userId, bool admin)
    {
        using var db = Open();
        var rows = new JsonArray();
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"""
            SELECT d.id,d.user_id,d.label,d.approved,d.confirmation,d.expires,({Revoked})
            FROM remote_devices d
            WHERE (@admin OR d.user_id=@userId) AND (d.approved OR d.expires>@now) ORDER BY d.rowid DESC
            """;
        cmd.Parameters.AddWithValue("@admin", admin);
        cmd.Parameters.AddWithValue("@userId", userId);
        cmd.Parameters.AddWithValue("@now", Now);
        bool paused = Paused(db);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            bool approved = reader.GetBoolean(3);
            bool revoked = reader.GetBoolean(6);
            rows.Add((JsonNode)new JsonObject
            {
                ["id"] = reader.GetString(0),
                ["userId"] = reader.GetString(1),
                ["label"] = reader.GetString(2),
                ["status"] = revoked ? "revoked" : approved ? "active" : reader.IsDBNull(4) ? "invited" : "pending",
                ["code"] = revoked || reader.IsDBNull(4) || reader.GetString(1) != userId ? null : reader.GetString(4),
                ["expiresAt"] = approved ? null : DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(5)).ToString("O", CultureInfo.InvariantCulture),
            });
        }
        return new JsonObject { ["enabled"] = true, ["paused"] = paused, ["devices"] = rows };
    }

    public string? Authorize(string fingerprint, out CancellationToken revoke)
    {
        lock (gate)
        {
            revoke = default;
            using var db = Open();
            string? user = db.QuerySingleOrDefault<string>("""
                SELECT d.user_id FROM remote_devices d JOIN runtime_users u ON u.user_id=d.user_id
                WHERE fingerprint=@fingerprint AND approved=1 AND u.is_active
                  AND (d.user_id=d.issuer OR u.role='user')
                  AND (SELECT paused FROM remote_access_state)=0
                  AND generation=COALESCE((SELECT generation FROM auth_user_session_generations WHERE user_id=d.user_id),0)
                """, new { fingerprint });
            if (user is null) return null;
            if (!streams.TryGetValue(fingerprint, out var stream))
                streams[fingerprint] = stream = (user, new CancellationTokenSource());
            revoke = stream.Source.Token;
            return user;
        }
    }

    public bool Remove(string id, string actor, bool admin)
    {
        CancellationTokenSource? source = null;
        lock (gate)
        {
            using var db = Open();
            using var transaction = db.BeginTransaction();
            string? fingerprint = db.QuerySingleOrDefault<string>("""
                DELETE FROM remote_devices WHERE id=@id AND (user_id=@actor OR @admin)
                RETURNING COALESCE(fingerprint,'')
                """, new { id, actor, admin }, transaction);
            if (fingerprint is null) return false;
            // Re-enrolling this certificate must never revive its old invitations.
            // Independently confirmed recipients keep their own devices.
            if (fingerprint.Length != 0)
                db.Execute("DELETE FROM remote_devices WHERE issuer_device=@fingerprint AND approved=0",
                    new { fingerprint }, transaction);
            transaction.Commit();
            if (streams.Remove(fingerprint, out var stream)) source = stream.Source;
        }
        source?.Cancel();
        source?.Dispose();
        return true;
    }

    public void Pause(bool paused)
    {
        CancellationTokenSource[] cancel;
        lock (gate)
        {
            using var db = Open();
            db.Execute("UPDATE remote_access_state SET paused=@paused WHERE singleton=1", new { paused });
            if (!paused) return;
            cancel = [.. streams.Values.Select(static stream => stream.Source)];
            streams.Clear();
        }
        foreach (var source in cancel) { source.Cancel(); source.Dispose(); }
    }

    public void RevokeUser(string userId)
    {
        List<CancellationTokenSource> cancel = [];
        lock (gate)
        {
            foreach (var (fingerprint, stream) in streams.ToArray())
            {
                if (stream.UserId != userId) continue;
                streams.Remove(fingerprint);
                cancel.Add(stream.Source);
            }
        }
        foreach (var source in cancel) { source.Cancel(); source.Dispose(); }
    }

    public void Dispose()
    {
        ServerCertificate.Dispose();
        lock (gate)
        {
            foreach (var stream in streams.Values) stream.Source.Dispose();
            streams.Clear();
        }
    }
}

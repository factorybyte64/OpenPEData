using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>
/// The access control of a CPU since firmware V3.1: how it is checked, lock of an account, users and roles with their rights.
/// It is in the same store as the certificates. The credentials of the users are never requested.
/// </summary>
internal static class UserAccessSettings
{
    public const uint StoreClass = 8522, UserClass = 8521, RoleClass = 8516, AssociationClass = 8524;

    public const uint Mode = 8572, AccountLock = 8574, Name = 8564, Key = 8563, SessionTimeActive = 8559, UserSessionTime = 8560, Rights = 8550,
        RoleSessionTime = 8551, UserKey = 8565, RoleKeys = 8566, CentralServer = 8581;

    /// <summary>An attribute of the certificate store that only CPUs with an access control of this kind have.</summary>
    public const uint HasStore = 8567;

    /// <summary>Everything that is read here.</summary>
    public static readonly uint[] Attributes = [Mode, AccountLock, Name, Key, SessionTimeActive, UserSessionTime, Rights, RoleSessionTime, UserKey, RoleKeys, CentralServer, HasStore];

    const string Group = "Access control";

    // the only form of the account lock that is known: version 1.0, 16 bytes
    const uint LockVersion = 0x00010000;
    const int LockLength = 16;

    const long NanosecondsPerMinute = 60_000_000_000;

    // the modes in which users come from a server for the central user management (UMC)
    const int FirstCentralMode = 4, LastCentralMode = 7;

    /// <summary>The settings; empty for a CPU without this store.</summary>
    /// <param name="stores">The answer of the CPU.</param>
    /// <param name="compact">Whether it is an S7-1200: it does not lock accounts and so does not deliver a setting for it.</param>
    public static List<HardwareParameter> Read(IEnumerable<PObject> stores, bool compact = false)
    {
        var result = new List<HardwareParameter>();
        foreach (var store in stores.SelectMany(All).Where(o => o.ClassId == StoreClass))
        {
            if (store.Number(Mode) is not { } mode)
            {
                Add("PlcAccessControlConfiguration", "Access control", PlainTextGaps.Mark);
                continue;
            }
            result.Add(ParameterTexts.Create(Group, "PlcAccessControlConfiguration", mode.ToString(CultureInfo.InvariantCulture)));
            if (mode == 0) continue; // no users then
            if (mode is >= FirstCentralMode and <= LastCentralMode) result.AddRange(Central(store.Bytes(CentralServer), SyslogSettings.Names(stores)));
            if (!compact || store.Attributes.ContainsKey(AccountLock)) result.AddRange(Lock(store.Bytes(AccountLock)));
            var roles = store.Children.Where(c => c.ClassId == RoleClass).ToList();
            var names = roles.Where(r => r.Bytes(Key).Length > 0).ToLookup(r => Convert.ToHexString(r.Bytes(Key)), r => r.Text(Name));
            var given = store.Children.Where(c => c.ClassId == AssociationClass).ToLookup(a => Convert.ToHexString(a.Bytes(UserKey)), Keys);
            foreach (var user in store.Children.Where(c => c.ClassId == UserClass))
            {
                string own = string.Join(", ", given[Convert.ToHexString(user.Bytes(Key))].SelectMany(k => k).Select(k => names[k].FirstOrDefault() ?? "role " + PlainTextGaps.Mark));
                Add($"RuntimeUser[{user.Text(Name)}]", $"User {user.Text(Name)}", "roles: " + (own.Length > 0 ? own : "none"));
                Add($"RuntimeUser[{user.Text(Name)}].SessionTimeOut", $"User {user.Text(Name)}, session time",
                    user.Number(SessionTimeActive) == 0 || user.Number(UserSessionTime) == 0 ? "Unlimited" : Minutes(user.Number(UserSessionTime)));
            }
            foreach (var role in roles)
            {
                var rights = Numbers(role).Order().ToList();
                Add($"RuntimeRole[{role.Text(Name)}]", $"Role {role.Text(Name)}", !role.Attributes.ContainsKey(Rights) ? PlainTextGaps.Mark : rights.Count == 0 ? "no rights" : string.Join(", ", rights.Select(ParameterTexts.RuntimeRight)), string.Join(',', rights));
                Add($"RuntimeRole[{role.Text(Name)}].SessionTimeOut", $"Role {role.Text(Name)}, session time", Minutes(role.Number(RoleSessionTime)));
            }
        }
        // so after the first download with a password for the confidential configuration data; the next one brings users and certificates
        if (result.Count == 0 && stores.Any(o => o.Attributes.ContainsKey(HasStore)))
            Add("PlcAccessControlConfiguration", "Access control", "Not delivered by the CPU, nor are its certificates; " + PlainTextGaps.Mark);
        return result;

        void Add(string id, string name, string value, string? raw = null) => result.Add(new(Group, name, value, "", id, raw ?? value));
    }

    /// <summary>
    /// The CPU with its access level. With this store the level is the access without a login; a CPU whose access control is switched off
    /// still has the number for no access, although nothing is protected.
    /// </summary>
    public static HardwareModule WithLevel(HardwareModule m, IReadOnlyList<HardwareParameter> settings)
    {
        const string LevelId = "PlcProtectionAccessLevel";
        string? mode = settings.FirstOrDefault(p => p.Id == "PlcAccessControlConfiguration")?.RawValue;
        if (mode is not ("0" or "2" or "3" or "4" or "5" or "6" or "7")) return m;
        return m with
        {
            Parameters = [.. m.Parameters.Select(p => p.Id != LevelId || p.RawValue is not ("1" or "2" or "3" or "4" or "5") ? p
                : mode == "0" ? p with { Value = "Not used, the access control is switched off" } : ParameterTexts.Create(p.Group, LevelId, p.RawValue))],
            Submodules = [.. m.Submodules.Select(s => WithLevel(s, settings))],
        };
    }

    // version, failed logins, time in which they are counted and time of the lock, both in seconds
    static IEnumerable<HardwareParameter> Lock(byte[] data)
    {
        uint Number(int at) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));
        if (data.Length != LockLength || Number(0) != LockVersion)
        {
            yield return new(Group, "Lock of an account", PlainTextGaps.Mark, "", "AccountLock", Convert.ToHexString(data));
            yield break;
        }
        uint logins = Number(4);
        yield return ParameterTexts.Create(Group, "EnableLockUserAccountAtRunTime", logins != 0 ? "True" : "False");
        if (logins == 0) yield break;
        yield return ParameterTexts.Create(Group, "NumberOfFailedLoginAttempts", logins.ToString(CultureInfo.InvariantCulture));
        yield return ParameterTexts.Create(Group, "LoginRetryInterval", (Number(8) / 60.0).ToString(CultureInfo.InvariantCulture));
        yield return ParameterTexts.Create(Group, "LockAccountForDuration", (Number(12) / 60.0).ToString(CultureInfo.InvariantCulture));
    }

    // eight words: 1, 1, 1, port, number of trusted certificates, length of the host name, of the path and of the server ID; then the numbers of the
    // certificates with four bytes each, host name, path and server ID, filled up to a multiple of four bytes
    static IEnumerable<HardwareParameter> Central(byte[] data, Dictionary<long, string> certificates)
    {
        const int Header = 16, IdLength = 20;
        const string ByServerId = "1", ByCertificate = "2";
        int Word(int index) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(2 * index));
        if (data.Length < Header || Word(0) != 1 || Word(1) != 1 || Word(2) != 1 || (Word(4), Word(7)) is not ((0, IdLength) or ( > 0, 0))
            || (Header + 4 * Word(4) + Word(5) + Word(6) + Word(7) + 3) / 4 * 4 != data.Length)
        {
            yield return new(Group, "Server of the central user management", PlainTextGaps.Mark, "", "UmcServer", Convert.ToHexString(data));
            yield break;
        }
        int host = Header + 4 * Word(4), path = host + Word(5), id = path + Word(6);
        string port = Word(3) == 443 ? "" : ":" + Word(3).ToString(CultureInfo.InvariantCulture), address = $"https://{Encoding.UTF8.GetString(data, host, Word(5))}{port}{Encoding.UTF8.GetString(data, path, Word(6))}";
        yield return new(Group, ParameterTexts.Name("UmcServerAddress"), address, "", "UmcServerAddress", address);
        yield return ParameterTexts.Create(Group, "UmcConnectionState", Word(4) == 0 ? ByServerId : ByCertificate);
        if (Word(4) == 0)
        {
            string server = Convert.ToHexString(data, id, IdLength);
            yield return new(Group, ParameterTexts.Name("UmcServerId"), server, "", "UmcServerId", server);
            yield break;
        }
        var numbers = Enumerable.Range(0, Word(4)).Select(i => (long)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(Header + 4 * i))).ToList();
        yield return new(Group, ParameterTexts.Name("UmcTrustedCertificateIds"), string.Join(", ", numbers.Select(n => certificates.GetValueOrDefault(n, $"Certificate {n}"))), "", "UmcTrustedCertificateIds", string.Join(',', numbers));
    }

    static string Minutes(long? nanoseconds) => nanoseconds is { } n
        ? (n / (double)NanosecondsPerMinute).ToString("0.###", CultureInfo.InvariantCulture) + " min" : PlainTextGaps.Mark;

    static IEnumerable<string> Keys(PObject association) => Items(association, RoleKeys).OfType<byte[]>().Select(Convert.ToHexString);

    static IEnumerable<long> Numbers(PObject role) => Items(role, Rights).Select(i => Convert.ToInt64(i, CultureInfo.InvariantCulture));

    static IEnumerable<object> Items(PObject o, uint attribute) =>
        o.Attributes.TryGetValue(attribute, out var v) && v.Items is { } items ? items.OfType<object>() : [];

    static IEnumerable<PObject> All(PObject o) => o.Children.SelectMany(All).Prepend(o);
}

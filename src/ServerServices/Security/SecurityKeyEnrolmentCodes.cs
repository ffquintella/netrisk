using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using DAL.Entities;
using ServerServices.Interfaces;
using Tools;
using Tools.Security;
using ILogger = Serilog.ILogger;

namespace ServerServices.Security;

/// <summary>
/// The enrolment code (S60 "An enrolment code", T437): 20 base32 characters, a <c>links</c> row of its own type holding
/// only the SHA-256. The type is never in <c>SyncLinkTypes.Pushed</c>, so the code never reaches the website.
/// </summary>
public static class SecurityKeyEnrolmentCodes
{
    /// <summary>The <c>links.type</c> of an enrolment code. Not pushed to the website: <c>EnrolmentCodeTest</c> asserts it.</summary>
    public const string LinkType = "securityKeyEnrolmentCode";

    public const int Length = 20;

    /// <summary>A fresh code from <see cref="RandomGenerator.RandomBase32"/>.</summary>
    public static string Generate() => RandomGenerator.RandomBase32(Length);

    /// <summary>What a person may type: spaces and dashes dropped, lower case accepted. Null when it cannot be a code.</summary>
    public static string? Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 64) return null;

        var normalized = new string(code.Where(c => c is not (' ' or '-')).ToArray()).ToUpperInvariant();
        return normalized.Length == Length && normalized.All(c => RandomGenerator.Base32Alphabet.Contains(c))
            ? normalized
            : null;
    }

    /// <summary>The stored form: <c>HashTool.CreateSha256</c>, as <c>LinkKeyHash.Primary</c> stores every link key.</summary>
    public static string Hash(string normalizedCode) => HashTool.CreateSha256(normalizedCode);

    /// <summary>Compares two stored hashes in fixed time.</summary>
    public static bool HashesMatch(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));
}

/// <summary>
/// The sessions enrolment codes opened, by account, in memory: confirming the account's key revokes them by their jti
/// (S60 T437). A restart forgets them; <c>last_password_change_date</c>, set at that confirmation, still ends them.
/// </summary>
public sealed class SecurityKeyCodeSessions
{
    private readonly ConcurrentDictionary<int, ConcurrentDictionary<string, DateTime>> _sessions = new();

    public void Record(int userId, RequesterSession session) =>
        _sessions.GetOrAdd(userId, _ => new ConcurrentDictionary<string, DateTime>(StringComparer.Ordinal))[session.Jti] =
            session.ExpiresAtUtc;

    /// <summary>Whether <paramref name="jti"/> is a session an enrolment code opened for the account.</summary>
    public bool Contains(int userId, string jti) =>
        _sessions.TryGetValue(userId, out var sessions) && sessions.ContainsKey(jti);

    /// <summary>Removes and returns the account's recorded sessions that have not expired.</summary>
    public IReadOnlyList<RequesterSession> Take(int userId, DateTime nowUtc) =>
        _sessions.TryRemove(userId, out var sessions)
            ? sessions.Where(s => s.Value > nowUtc).Select(s => new RequesterSession(s.Key, s.Value)).ToList()
            : [];
}

/// <summary>The e-mails S60 sends to the account owner. Never throws: a notice that fails is logged, the change stands.</summary>
public enum SecurityKeyNotice
{
    Switched = 1,
    KeyRegisteredOnBehalf = 2,
    KeyRevoked = 3,
    ReturnedToPassword = 4,
    EnrolmentCodeIssued = 5,
    KeyRemoved = 6
}

/// <summary>Sends <see cref="SecurityKeyNotice"/>s in the account's language (pt, else en), every value HTML-encoded.</summary>
public sealed class SecurityKeyNotifier(IEmailService? email, ILogger logger)
{
    public async Task SendAsync(User user, SecurityKeyNotice notice, string? actorName = null, string? keyName = null,
        string? link = null)
    {
        if (email == null)
        {
            logger.Warning("No e-mail service in this host; security-key notice {Notice} for user {User} not sent",
                notice, user.Value);
            return;
        }

        if (string.IsNullOrWhiteSpace(user.Email))
        {
            logger.Warning("User {User} has no e-mail address; security-key notice {Notice} not sent", user.Value, notice);
            return;
        }

        var pt = (user.Lang ?? string.Empty).StartsWith("pt", StringComparison.OrdinalIgnoreCase);
        var (subject, text) = Compose(notice, pt, actorName ?? "-", keyName ?? "-");

        var html = new StringBuilder("<p>").Append(WebUtility.HtmlEncode(text)).Append("</p>");
        var plain = new StringBuilder(text);
        if (link != null)
        {
            html.Append("<p><a href=\"").Append(WebUtility.HtmlEncode(link)).Append("\">")
                .Append(WebUtility.HtmlEncode(link)).Append("</a></p>");
            plain.Append("\n\n").Append(link);
        }

        html.Append("<p>").Append(WebUtility.HtmlEncode(pt ? Unexpected.Pt : Unexpected.En)).Append("</p>");
        plain.Append("\n\n").Append(pt ? Unexpected.Pt : Unexpected.En);

        try
        {
            await email.SendNotificationAsync(user.Email, subject, html.ToString(), plain.ToString());
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Could not send security-key notice {Notice} to user {User}", notice, user.Value);
        }
    }

    private static readonly (string En, string Pt) Unexpected = (
        "If you did not expect this, contact your NetRisk administrator now.",
        "Se você não esperava por isso, procure agora o administrador do NetRisk.");

    internal static (string Subject, string Text) Compose(SecurityKeyNotice notice, bool pt, string actor, string key) =>
        (notice, pt) switch
        {
            (SecurityKeyNotice.Switched, false) => ("NetRisk: your account now signs in with a security key",
                $"Your NetRisk account now signs in with the security key '{key}'. Your password was destroyed and no longer works anywhere."),
            (SecurityKeyNotice.Switched, true) => ("NetRisk: sua conta agora entra com chave de segurança",
                $"Sua conta NetRisk agora entra com a chave de segurança '{key}'. Sua senha foi destruída e não funciona mais."),
            (SecurityKeyNotice.KeyRegisteredOnBehalf, false) => ("NetRisk: a security key was registered for you",
                $"{actor} registered the security key '{key}' on your NetRisk account."),
            (SecurityKeyNotice.KeyRegisteredOnBehalf, true) => ("NetRisk: uma chave de segurança foi registrada para você",
                $"{actor} registrou a chave de segurança '{key}' na sua conta NetRisk."),
            (SecurityKeyNotice.KeyRevoked, false) => ("NetRisk: a security key was revoked",
                $"{actor} revoked the security key '{key}' on your NetRisk account. It no longer signs in."),
            (SecurityKeyNotice.KeyRevoked, true) => ("NetRisk: uma chave de segurança foi revogada",
                $"{actor} revogou a chave de segurança '{key}' da sua conta NetRisk. Ela não entra mais."),
            (SecurityKeyNotice.ReturnedToPassword, false) => ("NetRisk: your account signs in with a password again",
                $"{actor} returned your NetRisk account to password sign-in and revoked its security keys. Set a new password with the link below."),
            (SecurityKeyNotice.ReturnedToPassword, true) => ("NetRisk: sua conta voltou a entrar com senha",
                $"{actor} retornou sua conta NetRisk ao acesso por senha e revogou suas chaves de segurança. Defina uma nova senha pelo link abaixo."),
            (SecurityKeyNotice.EnrolmentCodeIssued, false) => ("NetRisk: an enrolment code was issued for you",
                $"{actor} issued an enrolment code for your NetRisk account. It lets you register a security key, once."),
            (SecurityKeyNotice.EnrolmentCodeIssued, true) => ("NetRisk: um código de cadastro foi emitido para você",
                $"{actor} emitiu um código de cadastro para sua conta NetRisk. Ele permite registrar uma chave de segurança, uma vez."),
            (SecurityKeyNotice.KeyRemoved, false) => ("NetRisk: a security key was removed",
                $"The security key '{key}' was removed from your NetRisk account."),
            (SecurityKeyNotice.KeyRemoved, true) => ("NetRisk: uma chave de segurança foi removida",
                $"A chave de segurança '{key}' foi removida da sua conta NetRisk."),
            _ => ("NetRisk: security key", "Your NetRisk security keys changed.")
        };
}

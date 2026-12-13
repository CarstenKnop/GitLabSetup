using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace GitLabSetup.Core.Security;

/// <summary>
/// Removes secrets from text that is about to be logged or shown.
/// <para>
/// The patterns are deliberately broad. A masked identifier in a log line costs a moment
/// of puzzlement; a leaked token or secrets file costs everything GitLab holds.
/// </para>
/// </summary>
public static partial class Redactor
{
    public const string Mask = "[hidden]";

    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var result = text;

        // Key material first: a whole block when it arrives in one piece, the marker lines
        // and the base64 body when it arrives line by line.
        result = PrivateKeyBlock().Replace(result, Mask);
        result = PemMarker().Replace(result, Mask);

        result = JsonWebToken().Replace(result, Mask);
        result = GitLabToken().Replace(result, Mask);
        result = BearerHeader().Replace(result, "Bearer " + Mask);
        result = PasswordLine().Replace(result, "Password: " + Mask);
        result = TomlStyleSecret().Replace(result, "$1 = " + Mask);
        result = JsonStyleSecret().Replace(result, "\"$1\":\"" + Mask + "\"");
        result = AssignedSecret().Replace(result, "$1=" + Mask);

        // Bare secrets with no label: API tokens and session ids are long URL-safe runs,
        // key material is a long base64 run.
        result = LongOpaqueRun().Replace(result, Mask);
        result = LongBase64Run().Replace(result, Mask);

        return result;
    }

    /// <summary>
    /// A short, stable, non-reversible label for a secret - enough to tell two tokens apart
    /// in a log without revealing either.
    /// </summary>
    public static string Fingerprint(string secret)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
        return "#" + Convert.ToHexStringLower(hash.AsSpan(0, 4));
    }

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----.*?(?:-----END [A-Z0-9 ]*PRIVATE KEY-----|$)", RegexOptions.Singleline)]
    private static partial Regex PrivateKeyBlock();

    [GeneratedRegex(@"-----(?:BEGIN|END) [A-Z0-9 ]*PRIVATE KEY-----")]
    private static partial Regex PemMarker();

    [GeneratedRegex(@"eyJ[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}")]
    private static partial Regex JsonWebToken();

    /// <summary>
    /// The tokens GitLab hands out all start with "gl", a few letters and a hyphen:
    /// glrt- for a runner, glpat- for a person, gldt- for a deployment. They are shorter
    /// than what <see cref="LongOpaqueRun"/> catches.
    /// </summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9])gl[a-z]{2,8}-[A-Za-z0-9_.\-]{16,}")]
    private static partial Regex GitLabToken();

    [GeneratedRegex(@"\bBearer\s+[A-Za-z0-9._~+/=\-]{8,}", RegexOptions.IgnoreCase)]
    private static partial Regex BearerHeader();

    /// <summary>The line in which GitLab keeps the first password of "root".</summary>
    [GeneratedRegex(@"\bPassword: \S+")]
    private static partial Regex PasswordLine();

    /// <summary><c>token = "value"</c> as the runner's configuration file writes it.</summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9])((?:[A-Za-z0-9]+_)*(?:token|password|secret|key))\s+=\s+""[^""]*""", RegexOptions.IgnoreCase)]
    private static partial Regex TomlStyleSecret();

    /// <summary>
    /// <c>name=value</c> as it appears in a query string, a form body, a cookie, a shell
    /// assignment or a configuration file - for every name that ends in a word for a secret.
    /// The value may be quoted.
    /// </summary>
    [GeneratedRegex(
        @"(?<![A-Za-z0-9])((?:[A-Za-z0-9]+_)*(?:token|passwd|password|secret|key|sid|did|otp_code|code|synotoken|SynoConfirmPWToken))=(?:'[^']*'|""[^""]*""|[^&\s""';]+)",
        RegexOptions.IgnoreCase)]
    private static partial Regex AssignedSecret();

    [GeneratedRegex(
        @"""((?:[A-Za-z0-9]+_)*(?:token|passwd|password|secret|key|sid|did|otp_code|code|synotoken|SynoConfirmPWToken))""\s*:\s*""[^""]*""",
        RegexOptions.IgnoreCase)]
    private static partial Regex JsonStyleSecret();

    [GeneratedRegex(@"(?<![A-Za-z0-9_\-])[A-Za-z0-9_\-]{40,}(?![A-Za-z0-9_\-])")]
    private static partial Regex LongOpaqueRun();

    [GeneratedRegex(@"(?<![A-Za-z0-9+/])[A-Za-z0-9+/]{60,}={0,2}(?![A-Za-z0-9+/])")]
    private static partial Regex LongBase64Run();
}

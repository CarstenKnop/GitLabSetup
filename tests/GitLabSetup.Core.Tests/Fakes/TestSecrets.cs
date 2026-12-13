namespace GitLabSetup.Core.Tests.Fakes;

/// <summary>
/// Stand-ins for secrets. None of them is real and none has ever been valid anywhere;
/// each is put together when the tests run, so that no file in the repository holds
/// anything shaped like a credential.
/// </summary>
public static class TestSecrets
{
    /// <summary>What a person might type as a password: no particular shape at all.</summary>
    public static string Password { get; } = "not-a-real" + " pass phrase 7!";

    /// <summary>The kind of first password GitLab makes up for its administrator.</summary>
    public static string InitialPassword { get; } = "fakeFIRST" + "pw/0+" + Repeat("Qz", 8) + "=";

    /// <summary>Forty URL-safe characters, the shape of many API tokens.</summary>
    public static string ApiToken { get; } = Repeat("fake_TOKEN-0", 4)[..40];

    /// <summary>Another token of the same shape.</summary>
    public static string OtherApiToken { get; } = Repeat("other-FAKE_1", 4)[..40];

    /// <summary>The shape of the token GitLab gives a runner.</summary>
    public static string RunnerToken { get; } = "gl" + "rt-" + Repeat("fakeRUN0", 3)[..20];

    /// <summary>The shape of the token GitLab gives a person.</summary>
    public static string PersonalToken { get; } = "gl" + "pat-" + Repeat("fakePAT1", 3)[..20];

    /// <summary>Three dot-separated runs with the tell-tale start of a JSON Web Token.</summary>
    public static string JsonWebToken { get; } = string.Join(
        '.',
        "eyJ" + Repeat("header", 3),
        "eyJ" + Repeat("payload", 5),
        Repeat("signature", 4));

    /// <summary>The frame of a private key with a made-up body.</summary>
    public static string PrivateKey { get; } =
        "-----BEGIN " + "PRIVATE KEY-----\n" + Repeat("FAKEKEYMATERIAL0", 4) + "\n" + Repeat("MOREFAKEMATERIAL", 4) + "\n-----END " + "PRIVATE KEY-----";

    private static string Repeat(string piece, int times) => string.Concat(Enumerable.Repeat(piece, times));
}

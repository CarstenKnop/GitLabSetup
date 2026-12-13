using GitLabSetup.Core.Security;
using GitLabSetup.Core.Tests.Fakes;

namespace GitLabSetup.Core.Tests.Security;

public class RedactorTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Nothing_in_gives_nothing_out(string? text)
    {
        Assert.Equal(string.Empty, Redactor.Redact(text));
    }

    [Theory]
    [InlineData("Look at container gitlab: docker inspect --type container gitlab -> exit 0 in 12 ms")]
    [InlineData("Step 3 of 10 started: Backup location")]
    [InlineData("GitLab 19.6.1 will answer at http://workshop:8081.")]
    [InlineData("Backup 20261210-020000 started (1796868000_2026_12_10_19.6.1-ee).")]
    [InlineData("The task \"GitLab Setup nightly backup\" runs every day at 02:00.")]
    [InlineData("Copying gitlab-config.tar to the share (48 KB) …")]
    [InlineData("gitlab_rails['gitlab_shell_ssh_port'] = 2222")]
    [InlineData("The runner's token (#1a2b3c4d) was written to its configuration.")]
    [InlineData("Set a new one with gitlab-rake gitlab:password:reset[root] in a terminal.")]
    public void An_ordinary_line_passes_untouched(string line)
    {
        Assert.Equal(line, Redactor.Redact(line));
    }

    [Fact]
    public void A_json_web_token_is_masked()
    {
        Assert.Equal("auth failed for " + Redactor.Mask, Redactor.Redact("auth failed for " + TestSecrets.JsonWebToken));
    }

    [Fact]
    public void A_bearer_header_keeps_its_word_and_loses_its_token()
    {
        var line = Redactor.Redact("Authorization: Bearer " + TestSecrets.ApiToken);

        Assert.Equal("Authorization: Bearer " + Redactor.Mask, line);
    }

    [Fact]
    public void A_bare_api_token_is_masked_by_its_shape()
    {
        var line = Redactor.Redact("The server said: unknown token " + TestSecrets.ApiToken + " (code 1000)");

        Assert.Equal("The server said: unknown token " + Redactor.Mask + " (code 1000)", line);
    }

    [Fact]
    public void A_token_from_gitlab_is_masked_although_it_is_short()
    {
        Assert.Equal("@@token=" + Redactor.Mask, Redactor.Redact("@@token=" + TestSecrets.RunnerToken));
        Assert.Equal("Runner " + Redactor.Mask + " was rejected.", Redactor.Redact("Runner " + TestSecrets.RunnerToken + " was rejected."));
        Assert.Equal("git clone http://root:" + Redactor.Mask + "@workshop/group/project.git",
            Redactor.Redact("git clone http://root:" + TestSecrets.PersonalToken + "@workshop/group/project.git"));
    }

    [Fact]
    public void Words_that_merely_start_like_a_gitlab_token_are_left_alone()
    {
        Assert.Equal("gitlab-runner-windows-amd64.exe", Redactor.Redact("gitlab-runner-windows-amd64.exe"));
        Assert.Equal("the global-settings page", Redactor.Redact("the global-settings page"));
        Assert.Equal("glrt-short", Redactor.Redact("glrt-short"));
    }

    [Fact]
    public void The_line_gitlab_keeps_its_first_password_in_is_masked()
    {
        Assert.Equal("Password: " + Redactor.Mask, Redactor.Redact("Password: " + TestSecrets.InitialPassword));
    }

    [Fact]
    public void The_token_line_of_the_runner_configuration_is_masked()
    {
        Assert.Equal("  token = " + Redactor.Mask, Redactor.Redact("  token = \"an-odd-one\""));
        Assert.Equal("  url = \"http://workshop:8081\"", Redactor.Redact("  url = \"http://workshop:8081\""));
    }

    [Theory]
    [InlineData("user=alex&password=open sesame&next=1", "user=alex&password=[hidden] sesame&next=1")]
    [InlineData("user=alex&password=opensesame&next=1", "user=alex&password=[hidden]&next=1")]
    [InlineData("private_token=abcDEF123", "private_token=[hidden]")]
    [InlineData("otp_code=123456", "otp_code=[hidden]")]
    [InlineData("Cookie: id=1; sid=xyz789", "Cookie: id=1; sid=[hidden]")]
    [InlineData("RUNNER_TOKEN='abc-def_123'", "RUNNER_TOKEN=[hidden]")]
    [InlineData("export DEPLOY_KEY=abc123", "export DEPLOY_KEY=[hidden]")]
    [InlineData("GITLAB_ROOT_PASSWORD='two words'", "GITLAB_ROOT_PASSWORD=[hidden]")]
    public void A_value_assigned_to_a_name_that_means_secret_is_masked(string line, string expected)
    {
        Assert.Equal(expected, Redactor.Redact(line));
    }

    [Fact]
    public void A_secret_inside_a_json_reply_is_masked_and_the_rest_stays_readable()
    {
        var line = Redactor.Redact("{\"data\":{\"token\":\"abc123\",\"db_key\":\"def456\",\"account\":\"alex\"},\"success\":true}");

        Assert.Equal("{\"data\":{\"token\":\"[hidden]\",\"db_key\":\"[hidden]\",\"account\":\"alex\"},\"success\":true}", line);
    }

    [Fact]
    public void A_private_key_is_masked_as_a_whole()
    {
        var line = Redactor.Redact("the key file holds\n" + TestSecrets.PrivateKey + "\nand nothing else");

        Assert.Equal("the key file holds\n" + Redactor.Mask + "\nand nothing else", line);
    }

    [Fact]
    public void A_private_key_that_arrives_line_by_line_is_masked_line_by_line()
    {
        var lines = TestSecrets.PrivateKey.Split('\n').Select(Redactor.Redact).ToArray();

        Assert.All(lines, line => Assert.Equal(Redactor.Mask, line));
    }

    [Fact]
    public void A_long_base64_run_is_masked_whatever_it_is()
    {
        var body = string.Concat(Enumerable.Repeat("AAAA/BBBB+", 7));

        Assert.Equal("body: " + Redactor.Mask, Redactor.Redact("body: " + body + "=="));
    }

    [Fact]
    public void A_fingerprint_names_a_secret_without_giving_it_away()
    {
        var first = Redactor.Fingerprint(TestSecrets.ApiToken);
        var second = Redactor.Fingerprint(TestSecrets.OtherApiToken);

        Assert.Matches("^#[0-9a-f]{8}$", first);
        Assert.Equal(first, Redactor.Fingerprint(TestSecrets.ApiToken));
        Assert.NotEqual(first, second);
        Assert.DoesNotContain(first[1..], TestSecrets.ApiToken, StringComparison.OrdinalIgnoreCase);
    }
}

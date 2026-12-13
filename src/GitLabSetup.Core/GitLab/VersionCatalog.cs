using System.Text.Json;
using GitLabSetup.Core.Abstractions;

namespace GitLabSetup.Core.GitLab;

/// <summary>Which versions of GitLab can be installed.</summary>
public interface IVersionCatalog
{
    /// <summary>Released versions, newest first. Empty when the list could not be fetched.</summary>
    Task<IReadOnlyList<GitLabVersion>> AvailableAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Asks Docker Hub for the tags of the official image. Only exact release tags count;
/// "latest", nightly builds and release candidates are never offered.
/// </summary>
public sealed class DockerHubCatalog(HttpClient http, IAppLog log) : IVersionCatalog
{
    private const string Source = "Versions";

    public static readonly Uri Address =
        new("https://hub.docker.com/v2/repositories/" + GitLabVersion.Repository + "/tags?page_size=100&ordering=last_updated&name=-ee.0");

    public async Task<IReadOnlyList<GitLabVersion>> AvailableAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));

            using var response = await http.GetAsync(Address, timeout.Token).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                log.Warning(Source, "Docker Hub answered " + ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture) + " to the question for versions.");
                return [];
            }

            var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            var versions = Parse(body);

            log.Info(Source, "Docker Hub lists " + versions.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + " release versions" + (versions.Count > 0 ? "; the newest is " + versions[0] + "." : "."));

            return versions;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            log.Warning(Source, "The list of versions could not be fetched: " + ex.Message);
            return [];
        }
    }

    internal static IReadOnlyList<GitLabVersion> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);

        if (!document.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var versions = new List<GitLabVersion>();

        foreach (var entry in results.EnumerateArray())
        {
            if (entry.TryGetProperty("name", out var name) && GitLabVersion.FromTag(name.GetString()) is { } version && !versions.Contains(version))
            {
                versions.Add(version);
            }
        }

        versions.Sort((left, right) => right.CompareTo(left));

        return versions;
    }
}

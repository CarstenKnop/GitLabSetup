namespace GitLabSetup.Core.Docker;

/// <summary>
/// The Docker Desktop application itself, as opposed to the Docker engine it runs. Finding
/// it, starting it and having it start at sign-in are Windows matters, so the desktop
/// project implements this.
/// </summary>
public interface IDockerDesktop
{
    bool IsInstalled { get; }

    /// <summary>True when Windows starts Docker Desktop each time the person signs in.</summary>
    bool StartsAtSignIn { get; }

    /// <summary>Has Windows start Docker Desktop at sign-in from now on.</summary>
    void EnableStartAtSignIn();

    /// <returns>False when the program could not be started.</returns>
    bool Start();
}

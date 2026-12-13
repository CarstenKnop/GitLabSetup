using System.Reflection;

namespace Demo.Greeter;

/// <summary>Says hello, and says which version of the library is speaking.</summary>
public static class Greeting
{
    /// <summary>The version of this library, as the pipeline stamped it.</summary>
    public static string Version =>
        typeof(Greeting).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "unknown";

    public static string For(string? name)
    {
        var who = string.IsNullOrWhiteSpace(name) ? "there" : name.Trim();

        return "Hello, " + who + "!";
    }

    public static string Source => "This greeting comes from the library Demo.Greeter " + Version + ".";
}

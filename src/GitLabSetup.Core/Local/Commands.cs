using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using GitLabSetup.Core.Abstractions;

namespace GitLabSetup.Core.Local;

/// <summary>
/// One program to start on this computer.
/// <para>
/// The arguments are a list, never one string: nothing passes through a shell, so nothing
/// the person typed can be read as a second command. A secret never goes into the
/// arguments either - other programs on the computer can see a command line.
/// </para>
/// </summary>
public sealed record CommandSpec(string FileName, IReadOnlyList<string> Arguments)
{
    /// <summary>A few words for the log: why the command is run.</summary>
    public string Purpose { get; init; } = string.Empty;

    /// <summary>Text written to the program's input, which is then closed.</summary>
    public string? Input { get; init; }

    /// <summary>A file streamed to the program's input, byte for byte.</summary>
    public string? InputFile { get; init; }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>False when the output may carry a secret; it is then kept out of the log.</summary>
    public bool LogOutput { get; init; } = true;

    public static CommandSpec Of(string fileName, params string[] arguments) => new(fileName, arguments);
}

public sealed record CommandResult(int ExitCode, IReadOnlyList<string> Lines)
{
    public bool Ok => ExitCode == 0;

    public string Text => string.Join('\n', Lines);

    /// <summary>The last lines that say something; what a person needs to see of a failure.</summary>
    public string Tail(int count = 6) =>
        string.Join(" | ", Lines.Where(line => !string.IsNullOrWhiteSpace(line)).TakeLast(count).Select(line => line.Trim()));
}

/// <summary>The program is not on this computer, or not where Windows looks for programs.</summary>
public sealed class CommandNotFoundException(string fileName)
    : Exception("The program \"" + fileName + "\" was not found on this computer.")
{
    public string FileName { get; } = fileName;
}

/// <summary>
/// A program did not finish within the time it was given. Told apart from other waits
/// that ran out, because for a question that normally takes a moment it means "the
/// computer is too busy to answer", and asking again is the cure.
/// </summary>
public sealed class CommandTimeoutException(string program, string what, string limit)
    : TimeoutException(what + " did not finish within " + limit + ".")
{
    public string Program { get; } = program;
}

/// <summary>The seam between the steps and the programs they start. A test replaces it.</summary>
public interface IProcessRunner
{
    /// <param name="spec">What to start.</param>
    /// <param name="onLine">Called for every line of output as it arrives.</param>
    /// <param name="cancellationToken">Stops the program when cancelled.</param>
    /// <exception cref="CommandNotFoundException">The program does not exist.</exception>
    /// <exception cref="TimeoutException">The program ran longer than <see cref="CommandSpec.Timeout"/>.</exception>
    Task<CommandResult> RunAsync(CommandSpec spec, Action<string>? onLine, CancellationToken cancellationToken);
}

public sealed class ProcessRunner(IAppLog log) : IProcessRunner
{
    private const string Source = "Command";

    public async Task<CommandResult> RunAsync(CommandSpec spec, Action<string>? onLine, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(spec.FileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var argument in spec.Arguments)
        {
            start.ArgumentList.Add(argument);
        }

        var lines = new List<string>();
        var gate = new Lock();
        var watch = Stopwatch.StartNew();

        using var process = new Process { StartInfo = start };

        void Collect(string? line)
        {
            if (line is null)
            {
                return;
            }

            // Progress bars arrive as one line rewritten with carriage returns; the last
            // state is the one worth keeping.
            var cut = line.LastIndexOf('\r');
            var text = cut >= 0 ? line[(cut + 1)..] : line;

            lock (gate)
            {
                lines.Add(text);
            }

            if (spec.LogOutput)
            {
                log.Trace(Source, "  " + text);
            }

            onLine?.Invoke(text);
        }

        process.OutputDataReceived += (_, e) => Collect(e.Data);
        process.ErrorDataReceived += (_, e) => Collect(e.Data);

        try
        {
            process.Start();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3)
        {
            throw new CommandNotFoundException(spec.FileName);
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(spec.Timeout);

        try
        {
            await FeedAsync(process, spec, timeout.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Kill(process);

            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            log.Warning(Source, Describe(spec) + " was stopped after " + Format(spec.Timeout) + ".");
            throw new CommandTimeoutException(Path.GetFileNameWithoutExtension(spec.FileName), Name(spec), Format(spec.Timeout));
        }

        // The exit can be seen before the last output has been delivered.
        process.WaitForExit();

        log.Trace(Source, Describe(spec) + " -> exit " + process.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + " in " + watch.ElapsedMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + " ms");

        lock (gate)
        {
            return new CommandResult(process.ExitCode, [.. lines]);
        }
    }

    private static async Task FeedAsync(Process process, CommandSpec spec, CancellationToken cancellationToken)
    {
        try
        {
            if (spec.InputFile is not null)
            {
                await using var file = File.OpenRead(spec.InputFile);
                await file.CopyToAsync(process.StandardInput.BaseStream, cancellationToken).ConfigureAwait(false);
                await process.StandardInput.BaseStream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (spec.Input is not null)
            {
                await process.StandardInput.WriteAsync(spec.Input.AsMemory(), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
            // The program stopped reading; its exit code and output say why.
        }
        finally
        {
            try
            {
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // Already closed by the other side.
            }
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // It ended by itself in the meantime.
        }
    }

    private static string Name(CommandSpec spec) =>
        string.IsNullOrEmpty(spec.Purpose) ? Path.GetFileName(spec.FileName) : spec.Purpose;

    private static string Describe(CommandSpec spec) =>
        (string.IsNullOrEmpty(spec.Purpose) ? string.Empty : spec.Purpose + ": ")
        + Path.GetFileName(spec.FileName) + " " + string.Join(' ', spec.Arguments);

    private static string Format(TimeSpan time) =>
        time.TotalMinutes >= 2
            ? ((int)time.TotalMinutes).ToString(System.Globalization.CultureInfo.InvariantCulture) + " minutes"
            : ((int)time.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture) + " seconds";
}

/// <summary>The person answered "No" to the Windows prompt that asks for administrator rights.</summary>
public sealed class ElevationDeclinedException()
    : Exception("Windows asked for administrator rights and the answer was No. Nothing was changed.");

/// <summary>
/// Starts one program with administrator rights. Windows shows its own prompt first; the
/// application itself always runs as a normal user.
/// </summary>
public interface IElevatedRunner
{
    /// <returns>The program's exit code.</returns>
    /// <exception cref="ElevationDeclinedException">The person declined the prompt.</exception>
    Task<int> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken);
}

public sealed class ElevatedRunner(IAppLog log) : IElevatedRunner
{
    private const string Source = "Command";
    private const int CancelledByUser = 1223;

    public async Task<int> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        // "runas" needs the shell, and the shell takes one string. Every argument is
        // quoted the way the Windows C runtime reads it back.
        var start = new ProcessStartInfo(fileName)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
            Arguments = string.Join(' ', arguments.Select(Quote))
        };

        log.Info(Source, "Asking Windows for administrator rights to run: " + Path.GetFileName(fileName) + " " + start.Arguments);

        using var process = new Process { StartInfo = start };

        try
        {
            process.Start();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == CancelledByUser)
        {
            throw new ElevationDeclinedException();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3)
        {
            throw new CommandNotFoundException(fileName);
        }

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

        log.Trace(Source, Path.GetFileName(fileName) + " (as administrator) -> exit "
            + process.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture));

        return process.ExitCode;
    }

    internal static string Quote(string argument)
    {
        if (argument.Length > 0 && !argument.Any(c => char.IsWhiteSpace(c) || c == '"'))
        {
            return argument;
        }

        var quoted = new StringBuilder("\"");
        var backslashes = 0;

        foreach (var c in argument)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
            {
                quoted.Append('\\', (backslashes * 2) + 1).Append('"');
            }
            else
            {
                quoted.Append('\\', backslashes).Append(c);
            }

            backslashes = 0;
        }

        return quoted.Append('\\', backslashes * 2).Append('"').ToString();
    }
}

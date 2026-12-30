namespace SE2ML;

public static class ConsoleCommands
{
    /// <summary>Register one command root until disposed. Returns null if the name is taken.</summary>
    public static IDisposable? RegisterCommand(this ModContext context, string name, string description,
        Func<string[], CancellationToken, Task<string>> handler)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!char.IsAsciiLetter(name[0]) || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
            throw new ArgumentException("Start with a letter and use ASCII letters, digits, - or _.", nameof(name));

        return context.Host?.RegisterCommand(context, name, description, handler);
    }
}

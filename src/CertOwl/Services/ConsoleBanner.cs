namespace CertOwl.Services;

/// <summary>ASCII-art start-up banner: an owl glyph above the project wordmark,
/// printed once to the console before the host logs anything. Pure 7-bit ASCII so
/// it renders intact on any terminal code page.</summary>
public static class ConsoleBanner
{
    private const string Art = """
                        ,~~,
                       (O.O)
                       /) (\
                     /'---'\

              ___         _    ___         _
             / __|___ _ _| |_ / _ \__ __ _| |
            | (__/ -_) '_|  _| (_) \ V  V / |
             \___\___|_|  \__|\___/ \_/\_/|_|

                SSL certificate lifecycle manager
        """;

    /// <summary>Writes the banner followed by the assembly and runtime version line.</summary>
    public static void Print()
    {
        var version = typeof(ConsoleBanner).Assembly.GetName().Version;
        var label = version is null ? "v?" : $"v{version.Major}.{version.Minor}.{version.Build}";
        Console.WriteLine(Art);
        Console.WriteLine($"         {label}  |  .NET {Environment.Version.Major}");
        Console.WriteLine();
    }
}

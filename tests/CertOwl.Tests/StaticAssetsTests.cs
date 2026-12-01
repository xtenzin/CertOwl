using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace CertOwl.Tests;

/// <summary>Static asset constraint: pages must not reference third-party static assets; required assets live under wwwroot.</summary>
public class StaticAssetsTests
{
    private static readonly Regex ExternalAsset = new(
        @"<(link|script|img|source|iframe)\b[^>]*\b(href|src)\s*=\s*[""']?(https?:)?//|url\(\s*[""']?(https?:)?//|@import\s+[""'](https?:)?//",
        RegexOptions.IgnoreCase);

    private static string WebProjectDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CertOwl.slnx")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return Path.Combine(dir.FullName, "src", "CertOwl");
    }

    /// <summary>No off-site link/script/img/url()/@import in any Razor view or first-party CSS.</summary>
    [Fact]
    public void Views_DoNotReferenceExternalStaticAssets()
    {
        var root = WebProjectDir();
        var files = Directory.EnumerateFiles(root, "*.cshtml", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(root, "*.css", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .ToList();
        Assert.NotEmpty(files);

        var offenders = files
            .Where(f => ExternalAsset.IsMatch(File.ReadAllText(f)))
            .Select(f => Path.GetRelativePath(root, f))
            .ToList();
        Assert.True(offenders.Count == 0, "引用了站外静态资源: " + string.Join(", ", offenders));
    }

    /// <summary>The Bootstrap files referenced by the pages and their license exist under wwwroot.</summary>
    [Theory]
    [InlineData("lib/bootstrap/css/bootstrap.min.css")]
    [InlineData("lib/bootstrap/js/bootstrap.bundle.min.js")]
    [InlineData("lib/bootstrap/LICENSE")]
    public void Wwwroot_ContainsVendoredBootstrap(string relativePath)
    {
        var path = Path.Combine(WebProjectDir(), "wwwroot", relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), $"缺少 {relativePath}");
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TKMAppsUninstaller.Core.Models;

namespace TKMAppsUninstaller.Core.Scanning;

public class CompositeAppScanner : IAppScanner
{
    private readonly List<IAppScanner> _scanners;

    public sealed record ScanProgress(string Engine, string Status, int Completed, int Total);

    public CompositeAppScanner(IEnumerable<IAppScanner>? scanners = null)
    {
        _scanners = scanners?.ToList() ?? new List<IAppScanner>
        {
            new RegistryScanner(),
            new AppxPackageScanner(),
            new BrowserExtensionScanner()
        };
    }

    public async Task<IReadOnlyList<InstalledApp>> ScanAsync(CancellationToken cancellationToken = default)
        => await ScanAsync(cancellationToken, progress: null);

    public async Task<IReadOnlyList<InstalledApp>> ScanAsync(
        CancellationToken cancellationToken,
        IProgress<ScanProgress>? progress)
    {
        var completed = 0;
        var failed = 0;
        var total = _scanners.Count;
        var tasks = _scanners.Select(scanner => ScanSafelyAsync(
            scanner,
            cancellationToken,
            progress,
            () => Interlocked.Increment(ref completed),
            () => Interlocked.Increment(ref failed),
            total));
        var results = await Task.WhenAll(tasks);

        if (failed == total)
        {
            throw new InvalidOperationException("Todos os motores de varredura falharam.");
        }

        var allApps = new List<InstalledApp>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var list in results)
        {
            foreach (var app in list)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (seen.Add(GetStableIdentity(app)))
                {
                    allApps.Add(app);
                }
            }
        }

        return allApps.OrderBy(a => a.DisplayName).ToList();
    }

    private static async Task<IReadOnlyList<InstalledApp>> ScanSafelyAsync(
        IAppScanner scanner,
        CancellationToken cancellationToken,
        IProgress<ScanProgress>? progress,
        Func<int> markCompleted,
        Action markFailed,
        int total)
    {
        var engine = GetEngineName(scanner);
        progress?.Report(new ScanProgress(engine, "Carregando", 0, total));
        try
        {
            var result = await scanner.ScanAsync(cancellationToken);
            progress?.Report(new ScanProgress(engine, "Concluído", markCompleted(), total));
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Um scanner indisponível não deve esconder os resultados dos demais.
            markFailed();
            progress?.Report(new ScanProgress(engine, "Indisponível", markCompleted(), total));
            return Array.Empty<InstalledApp>();
        }
    }

    private static string GetEngineName(IAppScanner scanner) => scanner switch
    {
        RegistryScanner => "Registro",
        AppxPackageScanner => "Apps da Loja",
        BrowserExtensionScanner => "Extensões",
        _ => scanner.GetType().Name
    };

    private static string GetStableIdentity(InstalledApp app)
    {
        if (!string.IsNullOrWhiteSpace(app.PackageFullName))
        {
            return $"appx:{app.PackageFullName}";
        }

        if (!string.IsNullOrWhiteSpace(app.UninstallString))
        {
            return $"uninstall:{app.UninstallString.Trim()}";
        }

        return $"app:{app.DisplayName.Trim()}|{app.Publisher.Trim()}|{app.DisplayVersion.Trim()}";
    }
}

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TKMAppsUninstaller.Core.Models;

namespace TKMAppsUninstaller.Core.Scanning;

public interface IAppScanner
{
    Task<IReadOnlyList<InstalledApp>> ScanAsync(CancellationToken cancellationToken = default);
}

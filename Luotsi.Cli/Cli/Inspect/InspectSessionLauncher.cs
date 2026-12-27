using Luotsi.Cli.Artifacts;
using Luotsi.Cli.Cli.Hosting;
using Luotsi.Cli.Cli.Permissions;
using Luotsi.Cli.Infrastructure.Contracts;

namespace Luotsi.Cli.Cli.Inspect;

internal sealed class InspectSessionLauncher(
    DeviceHostLauncher deviceHostLauncher,
    IConsoleIo console,
    TimeProvider timeProvider,
    IFileSystem? fileSystem = null)
{
    private readonly DeviceHostLauncher _deviceHostLauncher = deviceHostLauncher ?? throw new ArgumentNullException(nameof(deviceHostLauncher));
    private readonly IConsoleIo _console = console ?? throw new ArgumentNullException(nameof(console));
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    private readonly IFileSystem? _fileSystem = fileSystem;

    public async Task<int> RunAsync(CliOptions options, string adbExecutable, ArtifactSession artifacts)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(artifacts);

        var policy = ActionPermissionPolicy.FromOptions(options, _fileSystem);
        var runner = _deviceHostLauncher.Create(options, adbExecutable, artifacts);
        var inspectSession = new InspectSession(runner, artifacts, _console, _timeProvider, options.Get("device") ?? options.Get("device-query"), policy);
        return await inspectSession.RunAsync().ConfigureAwait(false);
    }
}
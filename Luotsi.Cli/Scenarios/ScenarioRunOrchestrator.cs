using Luotsi.Cli.Artifacts;
using Luotsi.Cli.Cli.Permissions;
using Luotsi.Cli.Errors;
using Luotsi.Cli.Infrastructure.Contracts;

namespace Luotsi.Cli.Scenarios;

internal sealed class ScenarioRunOrchestrator(
    ScenarioRunPlanner runPlanner,
    ScenarioExecutorFactory scenarioExecutorFactory,
    ScenarioBatchExecutorFactory scenarioBatchExecutorFactory,
    ScenarioValidationExecutorFactory scenarioValidationExecutorFactory,
    ScenarioRunEventCoordinatorFactory scenarioRunEventCoordinatorFactory,
    ScenarioRunReportCoordinatorFactory scenarioRunReportCoordinatorFactory,
    IScenarioDeviceAllocator deviceAllocator,
    ScenarioGovernancePolicyCoordinator governancePolicyCoordinator)
{
    private readonly ScenarioRunPlanner _runPlanner = runPlanner ?? throw new ArgumentNullException(nameof(runPlanner));
    private readonly ScenarioExecutorFactory _scenarioExecutorFactory = scenarioExecutorFactory ?? throw new ArgumentNullException(nameof(scenarioExecutorFactory));
    private readonly ScenarioBatchExecutorFactory _scenarioBatchExecutorFactory = scenarioBatchExecutorFactory ?? throw new ArgumentNullException(nameof(scenarioBatchExecutorFactory));
    private readonly ScenarioValidationExecutorFactory _scenarioValidationExecutorFactory = scenarioValidationExecutorFactory ?? throw new ArgumentNullException(nameof(scenarioValidationExecutorFactory));
    private readonly ScenarioRunEventCoordinatorFactory _scenarioRunEventCoordinatorFactory = scenarioRunEventCoordinatorFactory ?? throw new ArgumentNullException(nameof(scenarioRunEventCoordinatorFactory));
    private readonly ScenarioRunReportCoordinatorFactory _scenarioRunReportCoordinatorFactory = scenarioRunReportCoordinatorFactory ?? throw new ArgumentNullException(nameof(scenarioRunReportCoordinatorFactory));
    private readonly IScenarioDeviceAllocator _deviceAllocator = deviceAllocator ?? throw new ArgumentNullException(nameof(deviceAllocator));
    private readonly ScenarioGovernancePolicyCoordinator _governancePolicyCoordinator = governancePolicyCoordinator ?? throw new ArgumentNullException(nameof(governancePolicyCoordinator));

    public async Task<ScenarioRunResult> RunFileAsync(string file, IDeviceHost runner, ScenarioRunConfiguration configuration, ArtifactSession artifacts)
    {
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(configuration);

        _ = ResolvePermissionPolicy(configuration);
        await using var runEvents = _scenarioRunEventCoordinatorFactory.Create(configuration.EventsJsonlPath, artifacts, file, configuration.ProgressMode);
        var runReports = _scenarioRunReportCoordinatorFactory.Create(configuration, artifacts);
        return await RunFileCoreAsync(
            file,
            runner,
            configuration,
            runEvents,
            runReports,
            artifacts).ConfigureAwait(false);
    }

    public async Task<ScenarioRunBatchResult> RunPathAsync(ScenarioQuery query, IDeviceHost runner, ScenarioRunConfiguration configuration, ArtifactSession artifacts)
    {
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(configuration);

        _ = ResolvePermissionPolicy(configuration);
        await using var runEvents = _scenarioRunEventCoordinatorFactory.Create(configuration.EventsJsonlPath, artifacts, query.Path, configuration.ProgressMode);
        var runReports = _scenarioRunReportCoordinatorFactory.Create(configuration, artifacts);
        return await RunPathCoreAsync(
            query,
            runner,
            configuration,
            runEvents,
            runReports,
            artifacts).ConfigureAwait(false);
    }

    public async Task<ScenarioRunResult> ValidateFileAsync(string file, ScenarioRunConfiguration configuration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        ArgumentNullException.ThrowIfNull(configuration);

        _ = ResolvePermissionPolicy(configuration);
        await using var runEvents = _scenarioRunEventCoordinatorFactory.Create(configuration.EventsJsonlPath, progressMode: configuration.ProgressMode);
        var runReports = _scenarioRunReportCoordinatorFactory.Create(configuration);
        return await ExecuteFileAsync(
            file,
            runEvents,
            runReports,
            async sink =>
            {
                var result = await CreateValidationExecutor(sink).ValidateFileAsync(file).ConfigureAwait(false);
                return await _governancePolicyCoordinator.ApplyAsync(
                    AttachProgressMode(result, configuration),
                    configuration).ConfigureAwait(false);
            }).ConfigureAwait(false);
    }

    public async Task<ScenarioRunBatchResult> ValidatePathAsync(ScenarioQuery query, ScenarioRunConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(configuration);

        _ = ResolvePermissionPolicy(configuration);
        await using var runEvents = _scenarioRunEventCoordinatorFactory.Create(configuration.EventsJsonlPath, progressMode: configuration.ProgressMode);
        var runReports = _scenarioRunReportCoordinatorFactory.Create(configuration);
        var preparedPlan = await PlanPathAsync(query, runEvents, runReports, () => _runPlanner.CreateAsync(query)).ConfigureAwait(false);
        return await ExecuteBatchAsync(
            preparedPlan,
            runEvents,
            runReports,
            async sink =>
            {
                var result = await CreateValidationExecutor(sink).ValidatePlanAsync(preparedPlan).ConfigureAwait(false);
                return await _governancePolicyCoordinator.ApplyAsync(
                    AttachProgressMode(result, configuration),
                    configuration).ConfigureAwait(false);
            }).ConfigureAwait(false);
    }

    internal ActionPermissionPolicy ResolvePermissionPolicy(ScenarioRunConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration.ResolvePermissionPolicy(_scenarioExecutorFactory.FileSystem);
    }

    private async Task<ScenarioRunResult> RunFileCoreAsync(
        string file,
        IDeviceHost runner,
        ScenarioRunConfiguration configuration,
        ScenarioRunEventCoordinator runEvents,
        ScenarioRunReportCoordinator runReports,
        ArtifactSession artifacts)
    {
        return await ExecuteFileAsync(
            file,
            runEvents,
            runReports,
            async sink =>
            {
                var permissionPolicy = configuration.ResolvePermissionPolicy(_scenarioExecutorFactory.FileSystem);
                var permissionEvaluator = new ActionPermissionEvaluator(permissionPolicy, _scenarioExecutorFactory.TimeProvider);
                var executor = _scenarioExecutorFactory.Create(
                    runner,
                    sink,
                    configuration.FailureArtifactCapturePolicy,
                    permissionEvaluator);
                try
                {
                    if (permissionPolicy.IsEnforced)
                    {
                        await executor.ValidatePermissionsPreRunAsync(file).ConfigureAwait(false);
                    }

                    var allocation = await _deviceAllocator.AllocateAsync(runner, configuration).ConfigureAwait(false);
                    try
                    {
                        var result = await executor.RunAsync(file).ConfigureAwait(false);
                        return await _governancePolicyCoordinator.ApplyAsync(
                            AttachArtifactCommands(AttachProgressMode(ScenarioMetadataCompatibility.Attach(result, allocation), configuration), artifacts),
                            configuration,
                            artifacts).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!IsFatalException(ex) && ex is not UsageException)
                    {
                        throw await _governancePolicyCoordinator.ApplyAsync(
                            ScenarioFailureDetails.AttachDeviceAllocation(ex, allocation),
                            configuration,
                            artifacts).ConfigureAwait(false);
                    }
                }
                catch (ActionPermissionDeniedException ex)
                {
                    throw await _governancePolicyCoordinator.ApplyAsync(
                        ex,
                        configuration,
                        artifacts).ConfigureAwait(false);
                }
                finally
                {
                    await permissionEvaluator.PersistAuditAsync(artifacts, "run").ConfigureAwait(false);
                }
            }).ConfigureAwait(false);
    }

    private async Task<ScenarioRunBatchResult> RunPathCoreAsync(
        ScenarioQuery query,
        IDeviceHost runner,
        ScenarioRunConfiguration configuration,
        ScenarioRunEventCoordinator runEvents,
        ScenarioRunReportCoordinator runReports,
        ArtifactSession artifacts)
    {
        var preparedPlan = await PlanPathAsync(query, runEvents, runReports, () => _runPlanner.CreateAsync(query)).ConfigureAwait(false);
        return await ExecuteBatchAsync(
            preparedPlan,
            runEvents,
            runReports,
            async sink =>
            {
                var permissionPolicy = configuration.ResolvePermissionPolicy(_scenarioExecutorFactory.FileSystem);
                var permissionEvaluator = new ActionPermissionEvaluator(permissionPolicy, _scenarioExecutorFactory.TimeProvider);
                var batchExecutor = _scenarioBatchExecutorFactory.Create(
                    runner,
                    sink,
                    configuration.FailureArtifactCapturePolicy,
                    permissionEvaluator);
                try
                {
                    var shouldAllocate = true;
                    if (permissionPolicy.IsEnforced && preparedPlan.SelectedScenarios.Count > 0)
                    {
                        var preCheckEvaluator = new ActionPermissionEvaluator(permissionPolicy, _scenarioExecutorFactory.TimeProvider);
                        var preCheckExecutor = _scenarioExecutorFactory.Create(
                            runner,
                            sink,
                            configuration.FailureArtifactCapturePolicy,
                            preCheckEvaluator);
                        shouldAllocate = await HasAnyPermittedScenarioAsync(preCheckExecutor, preparedPlan.SelectedScenarios).ConfigureAwait(false);
                    }

                    var allocation = shouldAllocate
                        ? await _deviceAllocator.AllocateAsync(runner, configuration).ConfigureAwait(false)
                        : null;
                    try
                    {
                        var result = await batchExecutor.RunAsync(preparedPlan).ConfigureAwait(false);
                        var updated = allocation is null ? result : ScenarioMetadataCompatibility.Attach(result, allocation);
                        return await _governancePolicyCoordinator.ApplyAsync(
                            AttachArtifactCommands(AttachProgressMode(updated, configuration), artifacts),
                            configuration,
                            artifacts).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!IsFatalException(ex) && ex is not UsageException)
                    {
                        var failureException = allocation is null ? ex : ScenarioFailureDetails.AttachDeviceAllocation(ex, allocation);
                        throw await _governancePolicyCoordinator.ApplyAsync(
                            failureException,
                            configuration,
                            artifacts).ConfigureAwait(false);
                    }
                }
                finally
                {
                    await permissionEvaluator.PersistAuditAsync(artifacts, "run").ConfigureAwait(false);
                }
            }).ConfigureAwait(false);
    }

    private static async Task<bool> HasAnyPermittedScenarioAsync(
        ScenarioExecutor preCheckExecutor,
        IReadOnlyList<ScenarioCatalogEntry> scenarios)
    {
        foreach (var entry in scenarios)
        {
            try
            {
                await preCheckExecutor.ValidatePermissionsPreRunAsync(entry.File).ConfigureAwait(false);
                return true;
            }
            catch (ActionPermissionDeniedException)
            {
                // Continue checking whether any scenario passes static pre-run policy checks.
            }
            catch (Exception ex) when (!IsFatalException(ex))
            {
                return true;
            }
        }

        return false;
    }

    private Task<ScenarioRunResult> ExecuteFileAsync(
        string file,
        ScenarioRunEventCoordinator runEvents,
        ScenarioRunReportCoordinator runReports,
        Func<IScenarioEventSink, Task<ScenarioRunResult>> runAsync)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        ArgumentNullException.ThrowIfNull(runEvents);
        ArgumentNullException.ThrowIfNull(runReports);
        ArgumentNullException.ThrowIfNull(runAsync);

        return ExecuteFileCoreAsync(file, runEvents, runReports, runAsync);
    }

    private static async Task<ScenarioRunResult> ExecuteFileCoreAsync(
        string file,
        ScenarioRunEventCoordinator runEvents,
        ScenarioRunReportCoordinator runReports,
        Func<IScenarioEventSink, Task<ScenarioRunResult>> runAsync)
    {
        var reportScope = runReports.BeginScope();
        try
        {
            var result = await runEvents.RunFileAsync(file, runAsync).ConfigureAwait(false);
            await runReports.WriteFileAsync(file, result, reportScope).ConfigureAwait(false);
            return result;
        }
        catch (Exception ex)
        {
            await runReports.WriteFileFailureAsync(file, ex, reportScope).ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<ScenarioRunBatchResult> ExecuteBatchAsync(
        ScenarioRunPlan plan,
        ScenarioRunEventCoordinator runEvents,
        ScenarioRunReportCoordinator runReports,
        Func<IScenarioEventSink, Task<ScenarioRunBatchResult>> runAsync)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(runEvents);
        ArgumentNullException.ThrowIfNull(runReports);
        ArgumentNullException.ThrowIfNull(runAsync);

        var reportScope = runReports.BeginScope();
        try
        {
            var result = await runEvents.RunBatchAsync(plan, runAsync).ConfigureAwait(false);
            await runReports.WriteBatchAsync(result, reportScope).ConfigureAwait(false);
            return result;
        }
        catch (Exception ex)
        {
            await runReports.WriteBatchFailureAsync(plan, ex, reportScope).ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<ScenarioRunPlan> PlanPathAsync(
        ScenarioQuery query,
        ScenarioRunEventCoordinator runEvents,
        ScenarioRunReportCoordinator runReports,
        Func<Task<ScenarioRunPlan>> planAsync)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(runEvents);
        ArgumentNullException.ThrowIfNull(runReports);
        ArgumentNullException.ThrowIfNull(planAsync);

        var reportScope = runReports.BeginScope();
        try
        {
            return await runEvents.PlanPathAsync(query, planAsync).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await runReports.WriteQueryFailureAsync(query, ex, reportScope).ConfigureAwait(false);
            throw;
        }
    }

    private ScenarioValidationExecutor CreateValidationExecutor(IScenarioEventSink sink) =>
        _scenarioValidationExecutorFactory.Create(sink);

    private static ScenarioRunResult AttachProgressMode(ScenarioRunResult result, ScenarioRunConfiguration configuration) =>
        result with { ProgressMode = FormatProgressMode(configuration.ProgressMode) };

    private static ScenarioRunBatchResult AttachProgressMode(ScenarioRunBatchResult result, ScenarioRunConfiguration configuration) =>
        result with { ProgressMode = FormatProgressMode(configuration.ProgressMode) };

    private static ScenarioRunResult AttachArtifactCommands(ScenarioRunResult result, ArtifactSession artifacts) =>
        result with { ArtifactCommands = CreateArtifactCommands(artifacts.Root) };

    private static ScenarioRunBatchResult AttachArtifactCommands(ScenarioRunBatchResult result, ArtifactSession artifacts) =>
        result with { ArtifactCommands = CreateArtifactCommands(artifacts.Root) };

    private static IReadOnlyList<ScenarioArtifactCommandHint> CreateArtifactCommands(string artifactRoot) =>
    [
        new("replay_packet", "Write the durable run-summary packet for this run.", $"luotsi replay packet --artifacts {Quote(artifactRoot)}"),
        new("replay_packet_check", "Validate the durable run-summary packet before handoff.", $"luotsi replay packet --artifacts {Quote(artifactRoot)} --check"),
        new("replay_open", "Open the replay workbench for this run.", $"luotsi replay open --artifacts {Quote(artifactRoot)}"),
        new("open_artifacts", "Open the artifact browser for this run.", $"luotsi artifacts open {Quote(artifactRoot)}"),
        new("pack_artifacts", "Pack this run into a portable zip for CI upload or handoff.", $"luotsi artifacts pack {Quote(artifactRoot)}")
    ];

    private static string FormatProgressMode(ScenarioProgressMode progressMode) =>
        progressMode.ToString().ToLowerInvariant();

    private static string Quote(string value) =>
        value.Any(static ch => char.IsWhiteSpace(ch) || ch == '"')
            ? $"\"{value.Replace("\"", "\\\"", StringComparison.Ordinal)}\""
            : value;

    private static bool IsFatalException(Exception exception) =>
        exception is OutOfMemoryException
            or StackOverflowException
            or AccessViolationException
            or AppDomainUnloadedException
            or BadImageFormatException
            or CannotUnloadAppDomainException
            or InvalidProgramException;
}

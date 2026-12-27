using System.Collections.Frozen;
using Luotsi.Cli.Artifacts;
using Luotsi.Cli.Models;
using Luotsi.Cli.Scenarios;

namespace Luotsi.Cli.Cli.Permissions;

public static class ActionPolicySchemas
{
    public const string Denial = "luotsi-action-policy-denial.v1";
    public const string Audit = "luotsi-action-policy-audit.v1";
    public const string AuditFileName = "action-policy-audit.json";
}

public sealed record ActionPermissionRequest(
    string Action,
    ActionEffectClass? EffectClass,
    bool TargetsDevice,
    string Boundary,
    string? TargetPackage = null,
    string? RedactedSummary = null,
    bool IsKnownAction = true,
    bool SkipForegroundProbe = false,
    bool RequiresExplicitTargetPackage = false,
    bool RequiresLiveForegroundPackage = false);

public sealed record ActionPolicyDenialResult(
    string Schema,
    string Status,
    string Mode,
    string Boundary,
    string Action,
    string? EffectClass,
    bool TargetsDevice,
    string ReasonCode,
    string Reason,
    string? TargetPackage,
    string? ObservedForegroundPackage,
    IReadOnlyList<string> RequiredConsent,
    IReadOnlyList<string> Prerequisites,
    string? RedactedSummary,
    DateTimeOffset DeniedAt);

public sealed record ActionPolicyAuditEntry(
    int Sequence,
    DateTimeOffset Timestamp,
    string Boundary,
    string Action,
    string? EffectClass,
    bool TargetsDevice,
    string Decision,
    string ReasonCode,
    string Reason,
    string? TargetPackage,
    string? ObservedForegroundPackage,
    string? RedactedSummary);

public sealed record ActionPolicyAuditReport(
    string Schema,
    string Boundary,
    string Mode,
    bool Enforced,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    int ExecutedMutatingActionCount,
    int AllowedCount,
    int DeniedCount,
    int? MaxActions,
    int? MaxDurationSec,
    bool AllowHighImpact,
    IReadOnlyList<string> AllowedPackages,
    IReadOnlyList<string> AllowedActions,
    IReadOnlyList<string> DeniedActions,
    string? ExpectedTargetPackage,
    IReadOnlyList<ActionPolicyAuditEntry> Entries);

public sealed class ActionPermissionDeniedException(string message, ActionPolicyDenialResult denialResult)
    : Exception(message), ICommandFailureDetails
{
    public ActionPolicyDenialResult DenialResult { get; } = denialResult ?? throw new ArgumentNullException(nameof(denialResult));

    public string CategoryOverride => "policy_denied";

    public object? DataPayload => DenialResult;
}

internal sealed class ActionPermissionEvaluator
{
    private static readonly FrozenDictionary<string, string[]> ActionSynonymGroups = BuildActionSynonymGroups();

    private readonly ActionPermissionPolicy _policy;
    private readonly TimeProvider _timeProvider;
    private readonly DateTimeOffset _startedAt;
    private readonly List<ActionPolicyAuditEntry> _entries = [];
    private int _executedMutatingActionCount;

    public ActionPermissionEvaluator(ActionPermissionPolicy? policy = null, TimeProvider? timeProvider = null)
    {
        _policy = policy ?? ActionPermissionPolicy.Permissive;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _startedAt = _timeProvider.GetUtcNow();
    }

    public ActionPermissionPolicy Policy => _policy;

    public int ExecutedMutatingActionCount => _executedMutatingActionCount;

    public IReadOnlyList<ActionPolicyAuditEntry> AuditEntries => _entries;

    public static string? RedactSensitiveValue(string? value) =>
        value is null ? null : $"[REDACTED len={value.Length}]";

    public void CheckTargetPackagePreRun(string boundary, string action, ActionEffectClass effectClass, string? targetPackage)
    {
        if (!_policy.IsEnforced || string.IsNullOrWhiteSpace(targetPackage) || !HasPackageConstraint())
        {
            return;
        }

        if (!IsPackageAllowed(targetPackage))
        {
            throw CreateAndRecordDenial(
                new ActionPermissionRequest(action, effectClass, TargetsDevice: true, boundary, targetPackage),
                observedForegroundPackage: null,
                "target_package_mismatch",
                $"Target package '{targetPackage}' is not permitted by the active action policy.",
                BuildTargetPackageConsent(targetPackage));
        }
    }

    public Task EvaluateAsync(
        ActionPermissionRequest request,
        Func<Task<string?>>? probeForegroundPackageAsync = null,
        bool dryCheck = false,
        bool consumeBudget = true,
        bool recordAudit = true)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_policy.IsEnforced)
        {
            return Task.CompletedTask;
        }

        return EvaluateEnforcedAsync(request, probeForegroundPackageAsync, dryCheck, consumeBudget, recordAudit);
    }

    public async Task EnsureForegroundPackageAllowedAsync(
        string boundary,
        string action,
        ActionEffectClass effectClass,
        string? targetPackage,
        Func<Task<string?>> probeForegroundPackageAsync)
    {
        ArgumentNullException.ThrowIfNull(probeForegroundPackageAsync);

        if (!_policy.IsEnforced || !HasPackageConstraint())
        {
            return;
        }

        var observedForeground = await probeForegroundPackageAsync().ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(observedForeground))
        {
            throw CreateAndRecordDenial(
                new ActionPermissionRequest(action, effectClass, TargetsDevice: true, boundary, targetPackage),
                observedForegroundPackage: null,
                "target_package_unknown",
                $"Cannot verify foreground package after '{action}' while package constraints are active.",
                BuildUnknownTargetConsent());
        }

        if (!IsPackageAllowed(observedForeground))
        {
            throw CreateAndRecordDenial(
                new ActionPermissionRequest(action, effectClass, TargetsDevice: true, boundary, targetPackage),
                observedForeground,
                "stale_target",
                $"Foreground package '{observedForeground}' drifted outside the permitted target package scope.",
                BuildTargetPackageConsent(observedForeground));
        }
    }

    public async Task PersistAuditAsync(ArtifactSession artifacts, string boundary)
    {
        ArgumentNullException.ThrowIfNull(artifacts);
        if (!_policy.IsEnforced && _entries.Count == 0)
        {
            return;
        }

        var report = CreateAuditReport(boundary);
        await artifacts.WriteJsonAsync(ActionPolicySchemas.AuditFileName, report).ConfigureAwait(false);
    }

    public ActionPolicyAuditReport CreateAuditReport(string boundary)
    {
        var allowedCount = _entries.Count(static entry => string.Equals(entry.Decision, "allowed", StringComparison.Ordinal));
        var deniedCount = _entries.Count(static entry => string.Equals(entry.Decision, "denied", StringComparison.Ordinal));
        return new ActionPolicyAuditReport(
            ActionPolicySchemas.Audit,
            boundary,
            FormatMode(_policy.Mode),
            _policy.IsEnforced,
            _startedAt,
            _timeProvider.GetUtcNow(),
            _executedMutatingActionCount,
            allowedCount,
            deniedCount,
            _policy.MaxActions,
            _policy.MaxDurationSec,
            _policy.AllowHighImpact,
            _policy.AllowedPackages.OrderBy(static item => item, StringComparer.OrdinalIgnoreCase).ToArray(),
            _policy.AllowedActions.OrderBy(static item => item, StringComparer.OrdinalIgnoreCase).ToArray(),
            _policy.DeniedActions.OrderBy(static item => item, StringComparer.OrdinalIgnoreCase).ToArray(),
            _policy.ExpectedTargetPackage,
            _entries.ToArray());
    }

    private async Task EvaluateEnforcedAsync(
        ActionPermissionRequest request,
        Func<Task<string?>>? probeForegroundPackageAsync,
        bool dryCheck,
        bool consumeBudget,
        bool recordAudit)
    {
        if (!request.IsKnownAction || request.EffectClass is null)
        {
            throw CreateAndRecordDenial(
                request,
                observedForegroundPackage: null,
                "unknown_action",
                $"Action '{request.Action}' is not recognized by the active '{FormatMode(_policy.Mode)}' policy.",
                ["Use a registered action name supported by this execution boundary."]);
        }

        var effectClass = request.EffectClass.Value;

        if (MatchesActionSet(_policy.DeniedActions, request.Action))
        {
            throw CreateAndRecordDenial(
                request,
                observedForegroundPackage: null,
                "action_denied",
                $"Action '{request.Action}' is explicitly denied by the active action policy.",
                [$"Remove '{request.Action}' from --deny-actions if this action is intended."]);
        }

        string? observedForeground = null;
        if (request.TargetsDevice && HasPackageConstraint())
        {
            if (request.RequiresExplicitTargetPackage && string.IsNullOrWhiteSpace(request.TargetPackage))
            {
                throw CreateAndRecordDenial(
                    request,
                    observedForegroundPackage: null,
                    "missing_target_package",
                    $"Action '{request.Action}' requires an explicit target package when package constraints are active.",
                    BuildMissingTargetPackageConsent());
            }

            if (!string.IsNullOrWhiteSpace(request.TargetPackage) && !IsPackageAllowed(request.TargetPackage))
            {
                throw CreateAndRecordDenial(
                    request,
                    observedForegroundPackage: null,
                    "target_package_mismatch",
                    $"Target package '{request.TargetPackage}' is not permitted by the active action policy.",
                    BuildTargetPackageConsent(request.TargetPackage));
            }

            if (!dryCheck &&
                effectClass != ActionEffectClass.ReadOnly &&
                !request.SkipForegroundProbe)
            {
                observedForeground = probeForegroundPackageAsync is not null
                    ? await probeForegroundPackageAsync().ConfigureAwait(false)
                    : null;

                if (string.IsNullOrWhiteSpace(observedForeground))
                {
                    if (request.RequiresLiveForegroundPackage || string.IsNullOrWhiteSpace(request.TargetPackage))
                    {
                        throw CreateAndRecordDenial(
                            request,
                            observedForegroundPackage: null,
                            "target_package_unknown",
                            $"Cannot verify foreground package for '{request.Action}' while package constraints are active.",
                            BuildUnknownTargetConsent());
                    }
                }
                else if (!IsPackageAllowed(observedForeground))
                {
                    throw CreateAndRecordDenial(
                        request,
                        observedForeground,
                        "stale_target",
                        $"Foreground package '{observedForeground}' does not match the permitted target package.",
                        BuildTargetPackageConsent(observedForeground));
                }
            }
        }

        switch (effectClass)
        {
            case ActionEffectClass.ReadOnly:
                break;

            case ActionEffectClass.AppOrDeviceChange:
                if (_policy.Mode == ActionPolicyMode.Restricted && !MatchesActionSet(_policy.AllowedActions, request.Action))
                {
                    throw CreateAndRecordDenial(
                        request,
                        observedForeground,
                        "action_not_allowlisted",
                        $"Mutating action '{request.Action}' ({ActionEffectNames.AppOrDeviceChange}) requires explicit allowlisting in restricted mode.",
                        [$"--allow-actions {request.Action}"]);
                }

                if (_policy.Mode != ActionPolicyMode.Restricted &&
                    _policy.AllowedActions.Count > 0 &&
                    !MatchesActionSet(_policy.AllowedActions, request.Action))
                {
                    throw CreateAndRecordDenial(
                        request,
                        observedForeground,
                        "action_not_allowlisted",
                        $"Action '{request.Action}' is not included in --allow-actions.",
                        [$"--allow-actions {request.Action}"]);
                }

                break;

            case ActionEffectClass.HighImpact:
                if (_policy.Mode is ActionPolicyMode.Restricted or ActionPolicyMode.Unattended)
                {
                    if (!_policy.AllowHighImpact)
                    {
                        var consent = new List<string> { "--allow-high-impact" };
                        if (_policy.Mode == ActionPolicyMode.Restricted || _policy.AllowedActions.Count > 0)
                        {
                            consent.Add($"--allow-actions {request.Action}");
                        }

                        throw CreateAndRecordDenial(
                            request,
                            observedForeground,
                            "insufficient_consent",
                            $"High-impact action '{request.Action}' requires explicit --allow-high-impact consent in {FormatMode(_policy.Mode)} mode.",
                            consent);
                    }

                    if ((_policy.Mode == ActionPolicyMode.Restricted || _policy.AllowedActions.Count > 0) &&
                        !MatchesActionSet(_policy.AllowedActions, request.Action))
                    {
                        throw CreateAndRecordDenial(
                            request,
                            observedForeground,
                            "action_not_allowlisted",
                            $"High-impact action '{request.Action}' is not included in --allow-actions.",
                            [$"--allow-actions {request.Action}"]);
                    }
                }
                else if (_policy.AllowedActions.Count > 0 && !MatchesActionSet(_policy.AllowedActions, request.Action))
                {
                    throw CreateAndRecordDenial(
                        request,
                        observedForeground,
                        "action_not_allowlisted",
                        $"Action '{request.Action}' is not included in --allow-actions.",
                        [$"--allow-actions {request.Action}"]);
                }

                break;
        }

        if (!dryCheck)
        {
            if (_policy.MaxActions is int maxActions &&
                effectClass != ActionEffectClass.ReadOnly &&
                _executedMutatingActionCount >= maxActions)
            {
                throw CreateAndRecordDenial(
                    request,
                    observedForeground,
                    "action_budget_exceeded",
                    $"Mutating action budget ({maxActions}) has been exhausted before executing '{request.Action}'.",
                    [$"Increase --max-policy-actions above {maxActions} or reduce mutating actions."]);
            }

            if (_policy.MaxDurationSec is int maxDurationSec &&
                (_timeProvider.GetUtcNow() - _startedAt) >= TimeSpan.FromSeconds(maxDurationSec))
            {
                throw CreateAndRecordDenial(
                    request,
                    observedForeground,
                    "duration_budget_exceeded",
                    $"Policy duration budget ({maxDurationSec}s) expired before executing '{request.Action}'.",
                    [$"Increase --max-policy-duration-sec above {maxDurationSec} before retrying."]);
            }

            if (recordAudit)
            {
                RecordAudit(
                    request,
                    observedForeground,
                    decision: "allowed",
                    reasonCode: "permitted",
                    reason: $"Permitted under {FormatMode(_policy.Mode)} policy.");
            }

            if (consumeBudget && effectClass != ActionEffectClass.ReadOnly)
            {
                _executedMutatingActionCount++;
            }
        }
    }

    private ActionPermissionDeniedException CreateAndRecordDenial(
        ActionPermissionRequest request,
        string? observedForegroundPackage,
        string reasonCode,
        string reason,
        IReadOnlyList<string> requiredConsent)
    {
        var now = _timeProvider.GetUtcNow();
        var effectName = request.EffectClass is { } effect ? ActionEffectNames.ToCanonicalName(effect) : null;
        RecordAudit(request, observedForegroundPackage, "denied", reasonCode, reason, now);

        var prerequisites = BuildPrerequisites(reasonCode, request, requiredConsent);
        var denial = new ActionPolicyDenialResult(
            ActionPolicySchemas.Denial,
            "policy_denied",
            FormatMode(_policy.Mode),
            request.Boundary,
            request.Action,
            effectName,
            request.TargetsDevice,
            reasonCode,
            reason,
            request.TargetPackage,
            observedForegroundPackage,
            requiredConsent,
            prerequisites,
            request.RedactedSummary,
            now);

        return new ActionPermissionDeniedException(reason, denial);
    }

    private void RecordAudit(
        ActionPermissionRequest request,
        string? observedForegroundPackage,
        string decision,
        string reasonCode,
        string reason,
        DateTimeOffset? timestamp = null)
    {
        var effectName = request.EffectClass is { } effect ? ActionEffectNames.ToCanonicalName(effect) : null;
        _entries.Add(new ActionPolicyAuditEntry(
            _entries.Count + 1,
            timestamp ?? _timeProvider.GetUtcNow(),
            request.Boundary,
            request.Action,
            effectName,
            request.TargetsDevice,
            decision,
            reasonCode,
            reason,
            request.TargetPackage,
            observedForegroundPackage,
            request.RedactedSummary));
    }

    private bool HasPackageConstraint() =>
        !string.IsNullOrWhiteSpace(_policy.ExpectedTargetPackage) || _policy.AllowedPackages.Count > 0;

    private bool IsPackageAllowed(string packageName)
    {
        var trimmed = packageName.Trim();
        if (_policy.AllowedPackages.Count > 0 && !_policy.AllowedPackages.Contains(trimmed))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(_policy.ExpectedTargetPackage) &&
            !string.Equals(_policy.ExpectedTargetPackage, trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private IReadOnlyList<string> BuildTargetPackageConsent(string observedOrRequestedPackage)
    {
        var list = new List<string>();
        if (_policy.AllowedPackages.Count > 0)
        {
            list.Add($"--allow-packages {string.Join(",", _policy.AllowedPackages.Append(observedOrRequestedPackage).Distinct(StringComparer.OrdinalIgnoreCase))}");
        }
        else
        {
            list.Add($"--allow-packages {observedOrRequestedPackage}");
        }

        return list;
    }

    private IReadOnlyList<string> BuildMissingTargetPackageConsent()
    {
        if (!string.IsNullOrWhiteSpace(_policy.ExpectedTargetPackage))
        {
            return [$"Specify an explicit allowed target package (for example '{_policy.ExpectedTargetPackage}')."];
        }

        return _policy.AllowedPackages.Count > 0
            ? [$"Specify an explicit allowed target package from [{string.Join(", ", _policy.AllowedPackages.OrderBy(static p => p, StringComparer.OrdinalIgnoreCase))}]."]
            : ["Specify an explicit allowed target package."];
    }

    private IReadOnlyList<string> BuildUnknownTargetConsent()
    {
        if (!string.IsNullOrWhiteSpace(_policy.ExpectedTargetPackage))
        {
            return [$"Ensure '{_policy.ExpectedTargetPackage}' is in the foreground or start it explicitly before retrying."];
        }

        return _policy.AllowedPackages.Count > 0
            ? [$"Ensure one of [{string.Join(", ", _policy.AllowedPackages.OrderBy(static p => p, StringComparer.OrdinalIgnoreCase))}] is in the foreground before retrying."]
            : ["Ensure the target app is in the foreground before retrying."];
    }

    private static IReadOnlyList<string> BuildPrerequisites(
        string reasonCode,
        ActionPermissionRequest request,
        IReadOnlyList<string> requiredConsent)
    {
        var prerequisites = new List<string>();
        foreach (var item in requiredConsent)
        {
            prerequisites.Add($"Operator consent or policy update: {item}");
        }

        if (reasonCode is "stale_target" or "target_package_mismatch" or "target_package_unknown" or "missing_target_package")
        {
            prerequisites.Add($"Return device foreground to the expected target package before retrying '{request.Action}'.");
        }

        if (prerequisites.Count == 0)
        {
            prerequisites.Add("Operator policy decision");
        }

        return prerequisites;
    }

    private static bool MatchesActionSet(IReadOnlySet<string> configuredActions, string action)
    {
        if (configuredActions.Count == 0 || string.IsNullOrWhiteSpace(action))
        {
            return false;
        }

        var normalizedAction = ActionPermissionPolicy.NormalizeActionToken(action);
        var normalizedSet = configuredActions.Select(ActionPermissionPolicy.NormalizeActionToken).ToHashSet(StringComparer.Ordinal);
        if (normalizedSet.Contains(normalizedAction))
        {
            return true;
        }

        if (ActionSynonymGroups.TryGetValue(normalizedAction, out var synonyms))
        {
            return synonyms.Any(normalizedSet.Contains);
        }

        return false;
    }

    private static FrozenDictionary<string, string[]> BuildActionSynonymGroups()
    {
        string[][] groups =
        [
            ["clear", "clearapp"],
            ["doubletap", "doubletapheaderlogo"],
            ["tapselector", "tapelement"],
            ["waitselector", "waitelement"],
            ["screenshot", "takescreenshot"],
            ["refresh", "screenstate", "snapshot"]
        ];

        var map = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var group in groups)
        {
            foreach (var item in group)
            {
                map[item] = group;
            }
        }

        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static string FormatMode(ActionPolicyMode mode) =>
        mode.ToString().ToLowerInvariant();
}

using Luotsi.Cli.Cli;
using Luotsi.Cli.Cli.Permissions;
using Luotsi.Cli.Errors;
using Luotsi.Cli.Infrastructure.Contracts;
using Luotsi.Cli.Infrastructure.Devices;
using Luotsi.Cli.Models;

namespace Luotsi.Cli.Scenarios;

internal enum ScenarioArtifactAttachmentPolicy
{
    Never,
    OnFailure,
    Always
}

internal enum ScenarioProgressMode
{
    Plain,
    Line,
    Quiet,
    Jsonl
}

internal enum ScenarioCiPolicyMode
{
    Off,
    Advisory,
    Enforced
}

internal sealed record ScenarioRunConfiguration(
    string? EventsJsonlPath,
    string? JsonReportPath,
    string? JUnitReportPath,
    ScenarioFailureArtifactCapturePolicy FailureArtifactCapturePolicy,
    ScenarioArtifactAttachmentPolicy ArtifactAttachmentPolicy,
    bool ValidateOnly,
    bool RequireDeviceReady,
    int DeviceWaitTimeoutSec,
    string? DeviceReadinessPackage,
    ScenarioProgressMode ProgressMode = ScenarioProgressMode.Plain,
    LabLeaseResult? LabLease = null,
    ScenarioCiPolicyMode CiPolicyMode = ScenarioCiPolicyMode.Advisory,
    int DeviceHealthWindowDays = 30,
    int RetryBudget = 2,
    int PassThreshold = 2,
    DeviceAdmissionRequirements? DeviceRequirements = null,
    ActionPermissionPolicy? PermissionPolicy = null)
{
    private const int MaxDeviceHealthWindowDays = 365000;

    internal CliOptions? DeferredPolicyOptions { get; init; }

    public static ScenarioRunConfiguration Create(
        CliOptions options,
        IEnvironmentVariables? environment = null,
        IFileSystem? fileSystem = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        ActionPermissionPolicy? permissionPolicy = null;
        CliOptions? deferredPolicyOptions = null;
        if (fileSystem is null &&
            options.HasFlag("action-policy") &&
            options.Get("action-policy") is { } rawPolicyPath &&
            !string.IsNullOrWhiteSpace(rawPolicyPath) &&
            !string.Equals(rawPolicyPath, "true", StringComparison.Ordinal) &&
            !File.Exists(rawPolicyPath.Trim()))
        {
            // Defer file loading until ScenarioRunOrchestrator can probe the injected IFileSystem (e.g. FakeFileSystem),
            // while still validating CLI-only policy flags immediately.
            deferredPolicyOptions = options;
            _ = ActionPermissionPolicy.FromOptions(CliOptions.Parse(BuildCliOnlyPolicyArgs(options)));
        }
        else
        {
            permissionPolicy = ActionPermissionPolicy.FromOptions(options, fileSystem);
        }

        return new ScenarioRunConfiguration(
            NormalizePath(options.Get("events-jsonl")),
            NormalizePath(options.Get("report-json")),
            NormalizePath(options.Get("report-junit")),
            ParseFailureArtifactCapturePolicy(options.Get("capture-on")),
            ParseArtifactAttachmentPolicy(options.Get("attach-artifacts")),
            options.HasFlag("validate-only"),
            !options.HasFlag("no-require-device-ready"),
            options.Int("device-ready-timeout-sec", CliDefaults.DefaultTimeoutSeconds),
            NormalizePackage(options.Get("package")),
            ParseProgressMode(options.Get("progress"), options.HasFlag("quiet"), environment),
            CiPolicyMode: ParseCiPolicyMode(options.Get("ci-policy")),
            DeviceHealthWindowDays: ParsePositiveInt(options.Get("device-health-window-days"), 30, "--device-health-window-days", MaxDeviceHealthWindowDays),
            RetryBudget: ParseNonNegativeInt(options.Get("retry-budget"), 2, "--retry-budget"),
            PassThreshold: ParsePositiveInt(options.Get("pass-threshold"), 2, "--pass-threshold"),
            DeviceRequirements: DeviceAdmissionRequirementsParser.Parse(
                options.Get("device-pool"),
                options.Get("require-capabilities"),
                "--device-pool",
                "--require-capabilities"),
            PermissionPolicy: permissionPolicy)
        {
            DeferredPolicyOptions = deferredPolicyOptions
        };
    }

    internal ActionPermissionPolicy ResolvePermissionPolicy(IFileSystem? fileSystem)
    {
        if (DeferredPolicyOptions is not null)
        {
            return ActionPermissionPolicy.FromOptions(DeferredPolicyOptions, fileSystem);
        }

        return PermissionPolicy ?? ActionPermissionPolicy.Permissive;
    }

    private static string[] BuildCliOnlyPolicyArgs(CliOptions options)
    {
        var args = new List<string>();
        if (options.HasFlag("restricted")) args.Add("--restricted");
        if (options.HasFlag("allow-high-impact")) args.Add("--allow-high-impact");
        foreach (var key in new[] { "policy-mode", "allow-packages", "allow-actions", "deny-actions", "max-policy-actions", "max-policy-duration-sec" })
        {
            if (options.HasFlag(key))
            {
                args.Add($"--{key}");
                var value = options.Get(key);
                if (!string.IsNullOrEmpty(value))
                {
                    args.Add(value);
                }
            }
        }

        return args.ToArray();
    }

    private static string? NormalizePath(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private static string? NormalizePackage(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static ScenarioFailureArtifactCapturePolicy ParseFailureArtifactCapturePolicy(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return ScenarioFailureArtifactCapturePolicy.Failure;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "failure" or "on-failure" or "onfailure" => ScenarioFailureArtifactCapturePolicy.Failure,
            "never" => ScenarioFailureArtifactCapturePolicy.Never,
            _ => throw new UsageException("--capture-on must be one of: failure, never.")
        };
    }

    private static ScenarioArtifactAttachmentPolicy ParseArtifactAttachmentPolicy(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return ScenarioArtifactAttachmentPolicy.OnFailure;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "never" => ScenarioArtifactAttachmentPolicy.Never,
            "on-failure" or "onfailure" => ScenarioArtifactAttachmentPolicy.OnFailure,
            "always" => ScenarioArtifactAttachmentPolicy.Always,
            _ => throw new UsageException("--attach-artifacts must be one of: never, on-failure, always.")
        };
    }

    private static ScenarioProgressMode ParseProgressMode(string? value, bool quiet, IEnvironmentVariables? environment)
    {
        if (quiet && !string.IsNullOrWhiteSpace(value) && !string.Equals(value.Trim(), "quiet", StringComparison.OrdinalIgnoreCase))
        {
            throw new UsageException("Use either --quiet or --progress auto/plain/line/jsonl; use --progress quiet for explicit quiet progress.");
        }

        if (quiet)
        {
            return ScenarioProgressMode.Quiet;
        }

        if (string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
        {
            return IsCi(environment) ? ScenarioProgressMode.Line : ScenarioProgressMode.Plain;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "plain" => ScenarioProgressMode.Plain,
            "line" => ScenarioProgressMode.Line,
            "quiet" => ScenarioProgressMode.Quiet,
            "jsonl" => ScenarioProgressMode.Jsonl,
            _ => throw new UsageException("--progress must be one of: auto, line, plain, quiet, jsonl.")
        };
    }

    private static bool IsCi(IEnvironmentVariables? environment)
    {
        if (environment is null)
        {
            return false;
        }

        var ci = environment.GetEnvironmentVariable("CI");
        return !string.IsNullOrWhiteSpace(ci) &&
            !string.Equals(ci, "0", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(ci, "false", StringComparison.OrdinalIgnoreCase);
    }

    private static ScenarioCiPolicyMode ParseCiPolicyMode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return ScenarioCiPolicyMode.Advisory;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "off" => ScenarioCiPolicyMode.Off,
            "advisory" => ScenarioCiPolicyMode.Advisory,
            "enforced" => ScenarioCiPolicyMode.Enforced,
            _ => throw new UsageException("--ci-policy must be one of: off, advisory, enforced.")
        };
    }

    private static int ParsePositiveInt(string? value, int defaultValue, string optionName, int? maxValue = null)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        if (!int.TryParse(value, out var parsed) || parsed <= 0)
        {
            throw new UsageException($"{optionName} must be greater than zero.");
        }

        if (maxValue is not null && parsed > maxValue.Value)
        {
            throw new UsageException($"{optionName} must be between 1 and {maxValue.Value}.");
        }

        return parsed;
    }

    private static int ParseNonNegativeInt(string? value, int defaultValue, string optionName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        if (!int.TryParse(value, out var parsed) || parsed < 0)
        {
            throw new UsageException($"{optionName} must be zero or greater.");
        }

        return parsed;
    }
}

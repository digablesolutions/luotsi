using System.Collections.Frozen;
using System.Text.Json;
using Luotsi.Cli.Errors;
using Luotsi.Cli.Infrastructure.Contracts;
using Luotsi.Cli.Infrastructure.System;

namespace Luotsi.Cli.Cli.Permissions;

public enum ActionPolicyMode
{
    Permissive,
    Restricted,
    Unattended
}

public sealed record ActionPermissionPolicy(
    ActionPolicyMode Mode,
    IReadOnlySet<string> AllowedPackages,
    IReadOnlySet<string> AllowedActions,
    IReadOnlySet<string> DeniedActions,
    bool AllowHighImpact = false,
    int? MaxActions = null,
    int? MaxDurationSec = null,
    string? ExpectedTargetPackage = null,
    string? PolicySource = null)
{
    private static readonly FrozenSet<string> EmptySet = FrozenSet<string>.Empty;

    private static readonly FrozenSet<string> KnownJsonProperties = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "mode",
        "policy_mode",
        "policyMode",
        "restricted",
        "allow_high_impact",
        "allowHighImpact",
        "allow_packages",
        "allowPackages",
        "allowed_packages",
        "allowedPackages",
        "allow_actions",
        "allowActions",
        "allowed_actions",
        "allowedActions",
        "deny_actions",
        "denyActions",
        "denied_actions",
        "deniedActions",
        "max_actions",
        "maxActions",
        "max_policy_actions",
        "maxPolicyActions",
        "max_duration_sec",
        "maxDurationSec",
        "max_policy_duration_sec",
        "maxPolicyDurationSec",
        "expected_target_package",
        "expectedTargetPackage"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static ActionPermissionPolicy Permissive { get; } = new(
        ActionPolicyMode.Permissive,
        EmptySet,
        EmptySet,
        EmptySet);

    public bool HasConstraints =>
        AllowedPackages.Count > 0 ||
        AllowedActions.Count > 0 ||
        DeniedActions.Count > 0 ||
        MaxActions is not null ||
        MaxDurationSec is not null ||
        !string.IsNullOrWhiteSpace(ExpectedTargetPackage);

    public bool IsEnforced => Mode != ActionPolicyMode.Permissive || HasConstraints;

    public static ActionPermissionPolicy FromOptions(CliOptions options, IFileSystem? fileSystem = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var activeFileSystem = fileSystem ?? new PhysicalFileSystem();

        var mode = ActionPolicyMode.Permissive;
        var hasExplicitMode = false;
        var allowHighImpact = false;
        var allowedPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allowedActions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var deniedActions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int? maxActions = null;
        int? maxDurationSec = null;
        string? expectedTargetPackage = null;
        string? policySource = null;

        var policyFile = options.Get("action-policy");
        if (options.HasFlag("action-policy"))
        {
            if (string.IsNullOrWhiteSpace(policyFile) || string.Equals(policyFile, "true", StringComparison.Ordinal))
            {
                throw new UsageException("Option --action-policy requires a JSON file path.");
            }

            policySource = policyFile.Trim();
            LoadFromFile(
                policySource,
                activeFileSystem,
                ref mode,
                ref hasExplicitMode,
                ref allowHighImpact,
                allowedPackages,
                allowedActions,
                deniedActions,
                ref maxActions,
                ref maxDurationSec,
                ref expectedTargetPackage);
        }

        var restrictedFlag = options.HasFlag("restricted");
        var policyModeRaw = options.Get("policy-mode");
        if (options.HasFlag("policy-mode"))
        {
            if (string.IsNullOrWhiteSpace(policyModeRaw) || string.Equals(policyModeRaw, "true", StringComparison.Ordinal))
            {
                throw new UsageException("--policy-mode must be one of: permissive, restricted, unattended.");
            }

            var parsedMode = ParseMode(policyModeRaw, "--policy-mode");
            if (restrictedFlag && parsedMode != ActionPolicyMode.Restricted)
            {
                throw new UsageException("Use either --restricted or --policy-mode restricted, not conflicting policy modes.");
            }

            mode = parsedMode;
            hasExplicitMode = true;
        }

        if (restrictedFlag)
        {
            mode = ActionPolicyMode.Restricted;
            hasExplicitMode = true;
        }

        if (options.HasFlag("allow-high-impact"))
        {
            allowHighImpact = true;
        }

        if (options.HasFlag("allow-packages"))
        {
            allowedPackages.Clear();
            foreach (var package in ParseCsv(options.Get("allow-packages"), "--allow-packages"))
            {
                allowedPackages.Add(package);
            }
        }

        if (options.HasFlag("allow-actions"))
        {
            allowedActions.Clear();
            foreach (var action in ParseCsv(options.Get("allow-actions"), "--allow-actions"))
            {
                allowedActions.Add(action);
            }
        }

        if (options.HasFlag("deny-actions"))
        {
            deniedActions.Clear();
            foreach (var action in ParseCsv(options.Get("deny-actions"), "--deny-actions"))
            {
                deniedActions.Add(action);
            }
        }

        if (options.HasFlag("max-policy-actions"))
        {
            maxActions = ParsePositiveOptionInt(options.Get("max-policy-actions"), "--max-policy-actions");
        }

        if (options.HasFlag("max-policy-duration-sec"))
        {
            maxDurationSec = ParsePositiveOptionInt(options.Get("max-policy-duration-sec"), "--max-policy-duration-sec");
        }

        if (!hasExplicitMode &&
            !allowHighImpact &&
            allowedPackages.Count == 0 &&
            allowedActions.Count == 0 &&
            deniedActions.Count == 0 &&
            maxActions is null &&
            maxDurationSec is null &&
            string.IsNullOrWhiteSpace(expectedTargetPackage) &&
            policySource is null)
        {
            return Permissive;
        }

        return new ActionPermissionPolicy(
            mode,
            allowedPackages.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            allowedActions.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            deniedActions.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            allowHighImpact,
            maxActions,
            maxDurationSec,
            NormalizeOptional(expectedTargetPackage),
            policySource);
    }

    public ActionPermissionPolicy WithDefaultTargetPackageIfUnset(string? targetPackage)
    {
        if (string.IsNullOrWhiteSpace(targetPackage) || !string.IsNullOrWhiteSpace(ExpectedTargetPackage))
        {
            return this;
        }

        return this with { ExpectedTargetPackage = targetPackage.Trim() };
    }

    public static string NormalizeActionToken(string action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Span<char> buffer = stackalloc char[action.Length];
        var length = 0;
        foreach (var ch in action)
        {
            if (ch is '-' or '_' || char.IsWhiteSpace(ch))
            {
                continue;
            }

            buffer[length++] = char.ToLowerInvariant(ch);
        }

        return new string(buffer[..length]);
    }

    private static void LoadFromFile(
        string path,
        IFileSystem fileSystem,
        ref ActionPolicyMode mode,
        ref bool hasExplicitMode,
        ref bool allowHighImpact,
        HashSet<string> allowedPackages,
        HashSet<string> allowedActions,
        HashSet<string> deniedActions,
        ref int? maxActions,
        ref int? maxDurationSec,
        ref string? expectedTargetPackage)
    {
        if (!fileSystem.FileExists(path))
        {
            throw new UsageException($"Action policy file '{path}' does not exist.");
        }

        JsonDocument document;
        try
        {
            using var stream = fileSystem.OpenRead(path);
            document = JsonDocument.Parse(stream);
        }
        catch (JsonException ex)
        {
            throw new UsageException($"Action policy file '{path}' is not valid JSON: {ex.Message}");
        }
        catch (IOException ex)
        {
            throw new UsageException($"Unable to read action policy file '{path}': {ex.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new UsageException($"Action policy file '{path}' must contain a JSON object.");
            }

            foreach (var property in root.EnumerateObject())
            {
                if (!KnownJsonProperties.Contains(property.Name))
                {
                    throw new UsageException($"Action policy file '{path}' contains unknown property '{property.Name}'.");
                }
            }

            bool? jsonRestricted = null;
            if (TryGetProperty(root, out var restrictedEl, "restricted"))
            {
                if (restrictedEl.ValueKind is not JsonValueKind.True and not JsonValueKind.False)
                {
                    throw new UsageException($"Action policy property 'restricted' in '{path}' must be a boolean.");
                }

                jsonRestricted = restrictedEl.GetBoolean();
            }

            ActionPolicyMode? jsonMode = null;
            if (TryGetProperty(root, out var modeEl, "policy_mode", "policyMode", "mode"))
            {
                if (modeEl.ValueKind != JsonValueKind.String)
                {
                    throw new UsageException($"Action policy property 'mode' in '{path}' must be a string.");
                }

                jsonMode = ParseMode(modeEl.GetString(), "mode");
            }

            if (jsonRestricted is true && jsonMode is not null && jsonMode != ActionPolicyMode.Restricted)
            {
                throw new UsageException($"Action policy file '{path}' cannot combine 'restricted: true' with mode '{jsonMode.Value.ToString().ToLowerInvariant()}'.");
            }

            if (jsonMode is not null)
            {
                mode = jsonMode.Value;
                hasExplicitMode = true;
            }
            else if (jsonRestricted is true)
            {
                mode = ActionPolicyMode.Restricted;
                hasExplicitMode = true;
            }

            if (TryGetProperty(root, out var highImpactEl, "allow_high_impact", "allowHighImpact"))
            {
                if (highImpactEl.ValueKind is not JsonValueKind.True and not JsonValueKind.False)
                {
                    throw new UsageException($"Action policy property 'allow_high_impact' in '{path}' must be a boolean.");
                }

                allowHighImpact = highImpactEl.GetBoolean();
            }

            if (TryGetProperty(root, out var packagesEl, "allow_packages", "allowPackages", "allowed_packages", "allowedPackages"))
            {
                ReadStringCollection(packagesEl, path, "allow_packages", allowedPackages);
            }

            if (TryGetProperty(root, out var allowActionsEl, "allow_actions", "allowActions", "allowed_actions", "allowedActions"))
            {
                ReadStringCollection(allowActionsEl, path, "allow_actions", allowedActions);
            }

            if (TryGetProperty(root, out var denyActionsEl, "deny_actions", "denyActions", "denied_actions", "deniedActions"))
            {
                ReadStringCollection(denyActionsEl, path, "deny_actions", deniedActions);
            }

            if (TryGetProperty(root, out var maxActionsEl, "max_policy_actions", "maxPolicyActions", "max_actions", "maxActions"))
            {
                maxActions = ReadPositiveInt(maxActionsEl, path, "max_actions");
            }

            if (TryGetProperty(root, out var maxDurationEl, "max_policy_duration_sec", "maxPolicyDurationSec", "max_duration_sec", "maxDurationSec"))
            {
                maxDurationSec = ReadPositiveInt(maxDurationEl, path, "max_duration_sec");
            }

            if (TryGetProperty(root, out var expectedPkgEl, "expected_target_package", "expectedTargetPackage"))
            {
                if (expectedPkgEl.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(expectedPkgEl.GetString()))
                {
                    throw new UsageException($"Action policy property 'expected_target_package' in '{path}' must be a non-empty string.");
                }

                expectedTargetPackage = expectedPkgEl.GetString()!.Trim();
            }
        }
    }

    private static bool TryGetProperty(JsonElement root, out JsonElement value, params string[] names)
    {
        foreach (var candidateName in names)
        {
            foreach (var property in root.EnumerateObject())
            {
                if (string.Equals(property.Name, candidateName, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static void ReadStringCollection(JsonElement element, string path, string propertyName, HashSet<string> target)
    {
        target.Clear();
        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                    {
                        throw new UsageException($"Action policy property '{propertyName}' in '{path}' must contain non-empty strings.");
                    }

                    target.Add(item.GetString()!.Trim());
                }

                break;

            case JsonValueKind.String:
                foreach (var item in ParseCsv(element.GetString(), propertyName))
                {
                    target.Add(item);
                }

                break;

            default:
                throw new UsageException($"Action policy property '{propertyName}' in '{path}' must be a string array or comma-separated string.");
        }
    }

    private static int ReadPositiveInt(JsonElement element, string path, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var parsed) || parsed <= 0)
        {
            throw new UsageException($"Action policy property '{propertyName}' in '{path}' must be a positive integer.");
        }

        return parsed;
    }

    private static ActionPolicyMode ParseMode(string? value, string optionName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new UsageException($"{optionName} must be one of: permissive, restricted, unattended.");
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "permissive" => ActionPolicyMode.Permissive,
            "restricted" => ActionPolicyMode.Restricted,
            "unattended" => ActionPolicyMode.Unattended,
            _ => throw new UsageException($"{optionName} must be one of: permissive, restricted, unattended.")
        };
    }

    private static IReadOnlyList<string> ParseCsv(string? value, string optionName)
    {
        if (string.IsNullOrWhiteSpace(value) || string.Equals(value, "true", StringComparison.Ordinal))
        {
            throw new UsageException($"Option {optionName} must include at least one non-empty value.");
        }

        var items = value
            .Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return items.Length == 0
            ? throw new UsageException($"Option {optionName} must include at least one non-empty value.")
            : items;
    }

    private static int ParsePositiveOptionInt(string? value, string optionName)
    {
        if (string.IsNullOrWhiteSpace(value) || !int.TryParse(value, out var parsed) || parsed <= 0)
        {
            throw new UsageException($"{optionName} must be greater than zero.");
        }

        return parsed;
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

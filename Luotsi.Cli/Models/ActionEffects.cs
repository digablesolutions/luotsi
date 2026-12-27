namespace Luotsi.Cli.Models;

/// <summary>
/// Canonical action effect classes shared by command discovery (#272) and device-boundary permission enforcement (#274).
/// </summary>
public enum ActionEffectClass
{
    ReadOnly,
    AppOrDeviceChange,
    HighImpact
}

/// <summary>
/// Canonical snake_case names for action effect classes.
/// </summary>
public static class ActionEffectNames
{
    public const string ReadOnly = "read_only";
    public const string AppOrDeviceChange = "app_or_device_change";
    public const string HighImpact = "high_impact";

    public static IReadOnlyList<string> All { get; } =
    [
        ReadOnly,
        AppOrDeviceChange,
        HighImpact
    ];

    public static string ToCanonicalName(ActionEffectClass effectClass) => effectClass switch
    {
        ActionEffectClass.ReadOnly => ReadOnly,
        ActionEffectClass.AppOrDeviceChange => AppOrDeviceChange,
        ActionEffectClass.HighImpact => HighImpact,
        _ => throw new ArgumentOutOfRangeException(nameof(effectClass), effectClass, "Unknown action effect class.")
    };

    public static bool TryParse(string? value, out ActionEffectClass effectClass)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case ReadOnly:
                effectClass = ActionEffectClass.ReadOnly;
                return true;
            case AppOrDeviceChange:
                effectClass = ActionEffectClass.AppOrDeviceChange;
                return true;
            case HighImpact:
                effectClass = ActionEffectClass.HighImpact;
                return true;
            default:
                effectClass = default;
                return false;
        }
    }

    public static bool IsValid(string? value) => TryParse(value, out _);
}

/// <summary>
/// Canonical snake_case names for CLI command output shapes.
/// </summary>
public static class OutputShapeNames
{
    public const string JsonEnvelope = "json_envelope";
    public const string JsonlSession = "jsonl_session";
    public const string HumanOrJsonlStream = "human_or_jsonl_stream";
    public const string JsonEnvelopeOrRaw = "json_envelope_or_raw";
    public const string Text = "text";

    public static IReadOnlyList<string> All { get; } =
    [
        JsonEnvelope,
        JsonlSession,
        HumanOrJsonlStream,
        JsonEnvelopeOrRaw,
        Text
    ];

    public static bool IsValid(string? value) =>
        value is JsonEnvelope or JsonlSession or HumanOrJsonlStream or JsonEnvelopeOrRaw or Text;
}

using Luotsi.Cli.Cli.Permissions;
using Luotsi.Cli.Errors;
using Luotsi.Cli.Infrastructure.Contracts;
using Luotsi.Cli.Models;

namespace Luotsi.Cli.Scenarios;

internal sealed class ScenarioActionDispatcher(
    IScenarioActionHost actionHost,
    IScenarioScreenshotAssertionHost screenshotAssertionHost,
    IDelay delay,
    ActionPermissionEvaluator? permissionEvaluator = null)
{
    private readonly IScenarioActionHost _actionHost = actionHost ?? throw new ArgumentNullException(nameof(actionHost));
    private readonly IScenarioScreenshotAssertionHost _screenshotAssertionHost = screenshotAssertionHost ?? throw new ArgumentNullException(nameof(screenshotAssertionHost));
    private readonly IDelay _delay = delay ?? throw new ArgumentNullException(nameof(delay));
    private readonly ActionPermissionEvaluator _permissionEvaluator = permissionEvaluator ?? new ActionPermissionEvaluator();

    public async Task<object> ExecuteAsync(ScenarioStep step, DateTimeOffset? previousStepStartedAt, string? scenarioPackage = null)
    {
        ArgumentNullException.ThrowIfNull(step);

        var permissionRequest = CreatePermissionRequest(step, scenarioPackage);
        if (_permissionEvaluator.Policy.IsEnforced && step.Action is "tapText" or "tapElement")
        {
            return step.Action == "tapText"
                ? await ExecuteEnforcedTapTextAsync(step, permissionRequest).ConfigureAwait(false)
                : await ExecuteEnforcedTapElementAsync(step, permissionRequest).ConfigureAwait(false);
        }

        await _permissionEvaluator.EvaluateAsync(
            permissionRequest,
            () => _actionHost.TryGetForegroundPackageAsync()).ConfigureAwait(false);

        return step.Action switch
        {
            "waitVisible" => await _actionHost.WaitVisibleAsync(step.Text ?? throw new UsageException("waitVisible requires text."), step.TimeoutSec ?? 15).ConfigureAwait(false),
            "waitElement" => await _actionHost.WaitVisibleAsync(BuildSelector(step, "waitElement"), step.TimeoutSec ?? 15).ConfigureAwait(false),
            "waitNotVisible" => await _actionHost.WaitNotVisibleAsync(step.Text ?? throw new UsageException("waitNotVisible requires text."), step.TimeoutSec ?? 15).ConfigureAwait(false),
            "tapText" => await _actionHost.TapTextAsync(step.Text ?? throw new UsageException("tapText requires text."), step.TimeoutSec ?? 15).ConfigureAwait(false),
            "tapElement" => await _actionHost.TapElementAsync(BuildSelector(step, "tapElement"), step.TimeoutSec ?? 15).ConfigureAwait(false),
            "tapPoint" => await _actionHost.TapPointAsync(step.Label ?? step.Name ?? step.Text, step.X, step.Y, step.XRatio, step.YRatio, step.PostTapDelayMs ?? 300).ConfigureAwait(false),
            "doubleTapHeaderLogo" => await _actionHost.DoubleTapHeaderLogoAsync().ConfigureAwait(false),
            "doubleTap" when step.HeaderLogo is true => await _actionHost.DoubleTapHeaderLogoAsync().ConfigureAwait(false),
            "typeText" => await ExecuteTypeTextAsync(step).ConfigureAwait(false),
            "typePin" => await _actionHost.TypePinAsync(step.Text ?? throw new UsageException("typePin requires text."), step.IntervalMs ?? 120).ConfigureAwait(false),
            "keyevent" => await _actionHost.KeyEventAsync(step.Code ?? throw new UsageException("keyevent requires code.")).ConfigureAwait(false),
            "waitLog" => await _actionHost.WaitForLogAsync(step.Text ?? throw new UsageException("waitLog requires text."), step.TimeoutSec ?? 15).ConfigureAwait(false),
            "waitStep" => await _actionHost.WaitForStepAsync(step.Step ?? step.Text ?? throw new UsageException("waitStep requires step."), step.TimeoutSec ?? 15).ConfigureAwait(false),
            "waitActionReady" => await _actionHost.WaitForActionReadyAsync(step.Text ?? throw new UsageException("waitActionReady requires text."), step.Step, step.TimeoutSec ?? 15).ConfigureAwait(false),
            "resetLog" => await _actionHost.ResetLogAsync().ConfigureAwait(false),
            "assertEvent" => await _actionHost.AssertEventAsync(step.Event ?? step.Text ?? throw new UsageException("assertEvent requires event or text."), step.Contains ?? [], step.DetailsPattern, step.TimeoutSec ?? 15, step.ObserveFromPreviousStep is true ? previousStepStartedAt : null).ConfigureAwait(false),
            "takeScreenshot" => await _actionHost.TakeScreenshotAsync(step.Label ?? step.Text ?? step.Name ?? throw new UsageException("takeScreenshot requires label, text, or name.")).ConfigureAwait(false),
            "assertScreenshot" => await _screenshotAssertionHost.AssertScreenshotAsync(
                step.Label ?? step.Text ?? step.Name ?? "screenshot",
                step.ExpectedWidth,
                step.ExpectedHeight,
                step.ExpectedSha256,
                step.ExpectedSha256File,
                step.BaselineFile,
                step.UpdateBaseline is true,
                BuildScreenshotRegion(step),
                step.ExpectedRegionSha256,
                step.ExpectedRegionSha256File).ConfigureAwait(false),
            "captureArtifacts" => await _actionHost.CaptureArtifactsAsync(step.Label ?? step.Text ?? step.Name ?? throw new UsageException("captureArtifacts requires label, text, or name.")).ConfigureAwait(false),
            "assertTextInputReady" => await _actionHost.AssertTextInputReadyAsync(step.RequireKeyboard ?? false, step.TimeoutSec ?? 15).ConfigureAwait(false),
            "assertBelow" => await _actionHost.AssertBelowAsync(step.Text ?? throw new UsageException("assertBelow requires text."), step.Below ?? throw new UsageException("assertBelow requires below."), step.MaxGapPx ?? 260).ConfigureAwait(false),
            "assertAligned" => await _actionHost.AssertAlignedAsync(step.Text ?? throw new UsageException("assertAligned requires text."), step.With ?? throw new UsageException("assertAligned requires with."), step.MaxDeltaPx ?? 160).ConfigureAwait(false),
            "assertAppVersion" => await _actionHost.AssertAppVersionAsync(step.Package ?? step.Text, step.MaxTopInsetPx ?? 140, step.MaxRightInsetPx ?? 300).ConfigureAwait(false),
            "startApp" => await _actionHost.StartAppAsync(step.Package ?? throw new UsageException("startApp requires package."), step.Activity, step.Wait is true).ConfigureAwait(false),
            "startUri" => await _actionHost.StartUriAsync(step.Uri ?? step.Text ?? throw new UsageException("startUri requires uri."), step.Package, step.Activity, step.IntentAction, step.Wait is true).ConfigureAwait(false),
            "forceStop" => await _actionHost.ForceStopAsync(step.Package ?? throw new UsageException("forceStop requires package.")).ConfigureAwait(false),
            "clear" or "clearApp" => await _actionHost.ClearAppAsync(step.Package ?? throw new UsageException("clear requires package.")).ConfigureAwait(false),
            "waitForActivity" => await _actionHost.WaitForActivityAsync(step.Activity ?? step.Text ?? throw new UsageException("waitForActivity requires activity."), step.TimeoutSec ?? 15).ConfigureAwait(false),
            "waitForNotActivity" => await _actionHost.WaitForNotActivityAsync(step.Activity ?? step.Text ?? throw new UsageException("waitForNotActivity requires activity."), step.TimeoutSec ?? 15).ConfigureAwait(false),
            "isAppInstalled" => await _actionHost.IsAppInstalledAsync(step.Package ?? throw new UsageException("isAppInstalled requires package.")).ConfigureAwait(false),
            "listInstalledPackages" => await _actionHost.ListInstalledPackagesAsync(step.ThirdPartyOnly is true).ConfigureAwait(false),
            "grantPermission" => await _actionHost.GrantPermissionAsync(step.Package ?? throw new UsageException("grantPermission requires package."), step.Permission ?? throw new UsageException("grantPermission requires permission.")).ConfigureAwait(false),
            "revokePermission" => await _actionHost.RevokePermissionAsync(step.Package ?? throw new UsageException("revokePermission requires package."), step.Permission ?? throw new UsageException("revokePermission requires permission.")).ConfigureAwait(false),
            "screenState" => await _actionHost.GetScreenStateAsync().ConfigureAwait(false),
            "sleep" => await SleepAsync(step.Milliseconds ?? 1000).ConfigureAwait(false),
            _ => throw new UsageException($"Unknown scenario action '{step.Action}'.")
        };
    }

    private static ScreenElementSelector BuildSelector(ScenarioStep step, string action) =>
        ScreenElementSelectorValidator.Validate(
            step.Selector ?? throw new UsageException(BuildMissingSelectorMessage(step, action)),
            action,
            ScreenElementSelectorFieldNaming.CamelCase);

    private static string BuildMissingSelectorMessage(ScenarioStep step, string action) =>
        string.IsNullOrWhiteSpace(step.Name)
            ? $"{action} requires selector."
            : $"{action} requires selector for step '{step.Name}'.";

    private static ScreenshotAssertionRegion? BuildScreenshotRegion(ScenarioStep step)
    {
        if (step.RegionX is null && step.RegionY is null && step.RegionWidth is null && step.RegionHeight is null)
        {
            return null;
        }

        return new ScreenshotAssertionRegion(
            step.RegionX.GetValueOrDefault(),
            step.RegionY.GetValueOrDefault(),
            step.RegionWidth.GetValueOrDefault(),
            step.RegionHeight.GetValueOrDefault());
    }
    private async Task<SleepResult> SleepAsync(int milliseconds)
    {
        if (milliseconds < 0)
        {
            throw new UsageException("sleep requires milliseconds zero or greater.");
        }

        await _delay.DelayAsync(milliseconds).ConfigureAwait(false);
        return new SleepResult(milliseconds);
    }

    private async Task<TapResult> ExecuteEnforcedTapTextAsync(ScenarioStep step, ActionPermissionRequest permissionRequest)
    {
        await _permissionEvaluator.EvaluateAsync(
            permissionRequest,
            () => _actionHost.TryGetForegroundPackageAsync(),
            consumeBudget: false,
            recordAudit: false).ConfigureAwait(false);

        var text = step.Text ?? throw new UsageException("tapText requires text.");
        var timeoutSec = step.TimeoutSec ?? 15;
        var element = await _actionHost.WaitVisibleAsync(text, timeoutSec).ConfigureAwait(false);

        await _permissionEvaluator.EvaluateAsync(
            permissionRequest,
            () => _actionHost.TryGetForegroundPackageAsync(),
            consumeBudget: true,
            recordAudit: true).ConfigureAwait(false);

        return await _actionHost.TapCoordinatesAsync(element.CenterX, element.CenterY).ConfigureAwait(false);
    }

    private async Task<TapResult> ExecuteEnforcedTapElementAsync(ScenarioStep step, ActionPermissionRequest permissionRequest)
    {
        await _permissionEvaluator.EvaluateAsync(
            permissionRequest,
            () => _actionHost.TryGetForegroundPackageAsync(),
            consumeBudget: false,
            recordAudit: false).ConfigureAwait(false);

        var selector = BuildSelector(step, "tapElement");
        var timeoutSec = step.TimeoutSec ?? 15;
        var element = await _actionHost.WaitVisibleAsync(selector, timeoutSec).ConfigureAwait(false);

        await _permissionEvaluator.EvaluateAsync(
            permissionRequest,
            () => _actionHost.TryGetForegroundPackageAsync(),
            consumeBudget: true,
            recordAudit: true).ConfigureAwait(false);

        return await _actionHost.TapCoordinatesAsync(element.CenterX, element.CenterY).ConfigureAwait(false);
    }

    private async Task<TypeTextResult> ExecuteTypeTextAsync(ScenarioStep step)
    {
        var result = await _actionHost.TypeTextAsync(step.Text ?? throw new UsageException("typeText requires text.")).ConfigureAwait(false);
        return _permissionEvaluator.Policy.IsEnforced
            ? new TypeTextResult(ActionPermissionEvaluator.RedactSensitiveValue(result.Text)!)
            : result;
    }

    internal static ActionPermissionRequest CreatePermissionRequest(ScenarioStep step, string? scenarioPackage)
    {
        ArgumentNullException.ThrowIfNull(step);

        _ = scenarioPackage;
        var (isKnown, effectClass, targetsDevice) = ClassifyAction(step);
        var targetPackage = string.IsNullOrWhiteSpace(step.Package) ? null : step.Package.Trim();
        var redactedSummary = step.Action switch
        {
            "typeText" or "typePin" => $"text={ActionPermissionEvaluator.RedactSensitiveValue(step.Text)}",
            "startApp" or "forceStop" or "clear" or "clearApp" or "grantPermission" or "revokePermission"
                => string.IsNullOrWhiteSpace(step.Package) ? null : $"package={step.Package}",
            _ => null
        };
        var skipForegroundProbe = string.Equals(step.Action, "startApp", StringComparison.Ordinal);
        var requiresExplicitTargetPackage = step.Action is "startApp" or "startUri" or "forceStop" or "clear" or "clearApp" or "grantPermission" or "revokePermission";
        var requiresLiveForegroundPackage = step.Action is
            "tapText" or "tapElement" or "tapPoint" or
            "doubleTapHeaderLogo" or "doubleTap" or
            "typeText" or "typePin" or "keyevent";

        return new ActionPermissionRequest(
            step.Action,
            effectClass,
            targetsDevice,
            Boundary: "run",
            TargetPackage: targetPackage,
            RedactedSummary: redactedSummary,
            IsKnownAction: isKnown,
            SkipForegroundProbe: skipForegroundProbe,
            RequiresExplicitTargetPackage: requiresExplicitTargetPackage,
            RequiresLiveForegroundPackage: requiresLiveForegroundPackage);
    }

    private static (bool IsKnown, ActionEffectClass? EffectClass, bool TargetsDevice) ClassifyAction(ScenarioStep step) =>
        step.Action switch
        {
            "waitVisible" or "waitElement" or "waitNotVisible" or
            "waitLog" or "waitStep" or "waitActionReady" or
            "assertEvent" or "assertTextInputReady" or "assertBelow" or
            "assertAligned" or "assertAppVersion" or "waitForActivity" or
            "waitForNotActivity" or "isAppInstalled" or "listInstalledPackages" or
            "screenState"
                => (true, ActionEffectClass.ReadOnly, true),

            "assertScreenshot"
                => (true, step.UpdateBaseline is true ? ActionEffectClass.AppOrDeviceChange : ActionEffectClass.ReadOnly, true),

            "sleep"
                => (true, ActionEffectClass.ReadOnly, false),

            "tapText" or "tapElement" or "tapPoint" or
            "doubleTapHeaderLogo" or "keyevent" or "resetLog" or
            "takeScreenshot" or "captureArtifacts" or "startApp"
                => (true, ActionEffectClass.AppOrDeviceChange, true),

            "doubleTap" when step.HeaderLogo is true
                => (true, ActionEffectClass.AppOrDeviceChange, true),

            "typeText" or "typePin" or "startUri" or
            "forceStop" or "clear" or "clearApp" or
            "grantPermission" or "revokePermission"
                => (true, ActionEffectClass.HighImpact, true),

            _ => (false, null, true)
        };
}

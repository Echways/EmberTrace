using EmberTrace.Sessions;
using Microsoft.Extensions.Options;

namespace EmberTrace.Extensions.Hosting.Configuration;

internal sealed class EmberTraceOptionsValidator : IValidateOptions<EmberTraceOptions>
{
    private const int MinimumApiKeyLength = 16;

    public ValidateOptionsResult Validate(string? name, EmberTraceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();

        if (options.ChunkCapacity <= 0)
            failures.Add("EmberTrace:ChunkCapacity must be greater than zero.");

        if (options.MaxRetentionWindow < TimeSpan.Zero)
            failures.Add("EmberTrace:MaxRetentionWindow cannot be negative.");

        if (options.MaxRetentionWindow > TimeSpan.Zero && options.OverflowPolicy != OverflowPolicy.DropOldest)
            failures.Add(
                "EmberTrace:MaxRetentionWindow requires EmberTrace:OverflowPolicy to be DropOldest, " +
                $"but it is {options.OverflowPolicy}.");

        if (options.RuntimeCounterInterval <= TimeSpan.Zero)
            failures.Add("EmberTrace:RuntimeCounterInterval must be greater than zero.");

        if (options.Requests.MaxTrackedRoutes <= 0)
            failures.Add("EmberTrace:Requests:MaxTrackedRoutes must be greater than zero.");

        if (options.MaxRetentionWindow > TimeSpan.FromDays(1))
            failures.Add("EmberTrace:MaxRetentionWindow cannot exceed one day.");

        if (options.Dump.Enabled || options.SlowRequests.Enabled || !string.IsNullOrWhiteSpace(options.ShutdownDumpDirectory))
        {
            var prefix = options.Dump.FileNamePrefix;
            if (string.IsNullOrWhiteSpace(prefix) || prefix.Length > 100 ||
                prefix.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')))
                failures.Add("EmberTrace:Dump:FileNamePrefix must contain 1-100 ASCII letters, digits, dots, underscores or hyphens.");
        }

        ValidateDump(options.Dump, failures);
        ValidateSlowRequests(options, failures);

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }

    private static void ValidateSlowRequests(EmberTraceOptions options, List<string> failures)
    {
        var slow = options.SlowRequests;
        if (!slow.Enabled)
            return;

        if (string.IsNullOrWhiteSpace(slow.Directory))
            failures.Add("EmberTrace:SlowRequests:Directory is required when slow request capture is enabled.");

        if (slow.Threshold <= TimeSpan.Zero)
            failures.Add("EmberTrace:SlowRequests:Threshold must be greater than zero.");

        if (slow.Cooldown < TimeSpan.FromMilliseconds(1))
            failures.Add("EmberTrace:SlowRequests:Cooldown must be at least one millisecond.");

        if (slow.Window < TimeSpan.Zero)
            failures.Add("EmberTrace:SlowRequests:Window cannot be negative.");

        if (!options.Requests.Enabled)
            failures.Add("EmberTrace:SlowRequests requires EmberTrace:Requests:Enabled.");
    }

    private static void ValidateDump(EmberTraceDumpOptions dump, List<string> failures)
    {
        if (!dump.Enabled)
            return;

        if (string.IsNullOrWhiteSpace(dump.Path) || dump.Path[0] != '/')
            failures.Add("EmberTrace:Dump:Path must start with '/'.");

        if (dump.ApiKey is not null && (string.IsNullOrWhiteSpace(dump.ApiKey) || dump.ApiKey.Length < MinimumApiKeyLength))
            failures.Add($"EmberTrace:Dump:ApiKey must be at least {MinimumApiKeyLength} characters long.");

        if (dump.Window < TimeSpan.Zero)
            failures.Add("EmberTrace:Dump:Window cannot be negative.");

        if (dump.MaxWindow <= TimeSpan.Zero)
            failures.Add("EmberTrace:Dump:MaxWindow must be greater than zero.");

        if (dump.Window > dump.MaxWindow)
            failures.Add("EmberTrace:Dump:Window cannot exceed EmberTrace:Dump:MaxWindow.");

        var guarded = dump.RestrictToLoopback
                      || dump.AllowAnonymous
                      || !string.IsNullOrWhiteSpace(dump.ApiKey)
                      || !string.IsNullOrWhiteSpace(dump.AuthorizationPolicy);

        if (!guarded)
            failures.Add(
                "EmberTrace:Dump is enabled without a guard. Set one of ApiKey, AuthorizationPolicy, " +
                "RestrictToLoopback, or AllowAnonymous.");
    }
}
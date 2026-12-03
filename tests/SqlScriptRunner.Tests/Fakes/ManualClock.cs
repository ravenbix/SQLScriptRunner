namespace SqlScriptRunner.Tests.Fakes;

/// <summary>A clock that stands still until the test moves it. Its local time zone is UTC+2 on every computer.</summary>
public sealed class ManualClock(DateTimeOffset now) : TimeProvider
{
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("UTC+2", TimeSpan.FromHours(2), "UTC+2", "UTC+2");

    private DateTimeOffset now = now;

    public override DateTimeOffset GetUtcNow() => now;

    public override TimeZoneInfo LocalTimeZone => Zone;

    public void Advance(TimeSpan by) => now += by;
}

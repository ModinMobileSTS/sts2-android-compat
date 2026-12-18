using STS2Mobile.Patches;

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

var policy = new IdleFramePacingPolicy();
Require(policy.RecordActivity(1000), "The first idle candidate needs a timer.");
Require(!policy.RecordActivity(5999), "Input during the countdown must reuse the existing timer.");
Require(policy.RemainingMs(6000) == 4999, "A last-millisecond touch must postpone sleep by a full idle interval.");
Require(policy.RemainingMs(10999) == 0, "The delayed deadline must expire without another touch.");
Require(policy.RecordActivity(12000), "Input after the previous timeout must restart detection.");
policy.CancelCountdown();
Require(policy.RecordActivity(16999) && policy.RemainingMs(17000) == 4999,
    "A replacement screen must not inherit the previous screen's countdown.");

foreach (int cap in new[] { 15, 30 })
{
    Require(!policy.TryCap(cap, 120), "Power saving must not raise or take ownership of a low limit.");
    Require(policy.Release(30, 120) == null, "An unowned 30 FPS setting must survive wake-up.");
}
foreach (int cap in new[] { 0, 60, 120, 144 })
{
    Require(policy.TryCap(cap, 60), "A higher or unlimited active rate must be eligible for power saving.");
    Require(!policy.TryCap(30, 60) && policy.Release(30, 60) == cap,
        "Redundant timeouts must not overwrite the active rate, including unlimited and runtime overrides.");
    Require(policy.Release(30, 60) == null, "A second wake event must not reuse an expired override.");
}
Require(policy.TryCap(120, 120) && policy.Release(30, 30) == null,
    "Selecting 30 FPS while asleep must not be mistaken for the temporary limit.");
Require(policy.TryCap(120, 120) && policy.Release(30, 0) == 0,
    "A new unlimited preference must replace the old rate on wake.");
Require(policy.TryCap(120, 120) && policy.Release(90, 60) == null && !policy.IsCapped,
    "Another writer's live cap takes precedence over both the cached rate and settings.");
Console.WriteLine("Idle frame pacing policy tests passed.");

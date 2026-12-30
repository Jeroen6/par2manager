using Par2Manager.Core.Updates;

namespace Par2Manager.Core.Tests;

[TestClass]
public sealed class UpdateCheckTests
{
    private static readonly DateTime Now = new(2026, 12, 30, 20, 0, 0, DateTimeKind.Utc);

    private string _dir = null!;
    private int _fetches;
    private Func<string> _answer = () => """{"tag_name":"v0.3.0","html_url":"https://example.org","assets":[]}""";

    [TestInitialize]
    public void Init() => _dir = Directory.CreateTempSubdirectory("par2manager-upd-").FullName;

    [TestCleanup]
    public void Clean() => Directory.Delete(_dir, recursive: true);

    private string StatePath => Path.Combine(_dir, "sub", "update-check.json");

    private static UpdateConfig Config() => new() { CheckUrl = "https://example.org/latest", ReleasesUrl = "https://example.org/releases" };

    private Task<string?> Check(DateTime now, string current = "0.2.0", UpdateConfig? config = null) =>
        new UpdateCheck(config ?? Config(), StatePath, (_, _) =>
        {
            _fetches++;
            return Task.FromResult(_answer());
        }).NewerThanAsync(current, now);

    [TestMethod]
    [DataRow("0.3.0", "0.2.0", true)]
    [DataRow("v0.10.0", "0.9.0", true)]
    [DataRow("0.2.0", "0.2.0", false)]
    [DataRow("0.2.0", "0.2.1-14+Branch.main.Sha.abc", false)]
    [DataRow("0.2.1", "0.2.1-14+Branch.main.Sha.abc", true)]
    [DataRow("0.3.0-1", "0.2.0", false)]
    [DataRow("nonsense", "0.2.0", false)]
    public void Only_a_newer_release_counts(string latest, string current, bool newer) =>
        Assert.AreEqual(newer, UpdateCheck.IsNewer(latest, current));

    [TestMethod]
    public async Task Checks_once_per_interval_and_remembers_the_answer()
    {
        Assert.AreEqual("0.3.0", await Check(Now));
        Assert.AreEqual("0.3.0", await Check(Now.AddHours(23)));
        Assert.AreEqual(1, _fetches);

        // Upgraded in between: the remembered answer no longer counts.
        Assert.IsNull(await Check(Now.AddHours(23), current: "0.3.0"));
        Assert.AreEqual(1, _fetches);

        _answer = () => """{"tag_name":"v0.4.0"}""";
        Assert.AreEqual("0.4.0", await Check(Now.AddHours(24)));
        Assert.AreEqual(2, _fetches);
    }

    [TestMethod]
    public async Task A_failed_check_keeps_the_last_answer_and_waits_for_the_next_interval()
    {
        await Check(Now);
        foreach (var failure in new Func<string>[]
                 {
                     () => throw new HttpRequestException("offline"), () => throw new TaskCanceledException("timeout"),
                     () => "<html>", () => "{}",
                 })
        {
            _answer = failure;
            File.WriteAllText(StatePath, File.ReadAllText(StatePath).Replace("2026-12-30", "2026-12-20"));
            _fetches = 0;
            Assert.AreEqual("0.3.0", await Check(Now));
            Assert.AreEqual("0.3.0", await Check(Now.AddHours(1)));
            Assert.AreEqual(1, _fetches);
        }
    }

    [TestMethod]
    public async Task A_last_check_in_the_future_or_a_damaged_state_file_checks_again()
    {
        await Check(Now.AddYears(1));
        await Check(Now);
        Assert.AreEqual(2, _fetches);
        File.WriteAllText(StatePath, "{ torn");
        Assert.AreEqual("0.3.0", await Check(Now));
        Assert.AreEqual(3, _fetches);
    }

    [TestMethod]
    public async Task Without_a_usable_address_or_version_nothing_is_fetched()
    {
        Assert.IsNull(await Check(Now, config: Config() with { CheckUrl = "" }));
        Assert.IsNull(await Check(Now, config: Config() with { CheckUrl = "file:///etc/hosts" }));
        Assert.IsNull(await Check(Now, config: Config() with { ReleasesUrl = "" }));
        Assert.IsNull(await Check(Now, current: "0.0.0-dev"));
        Assert.AreEqual(0, _fetches);
    }

    [TestMethod]
    public void Config_is_read_from_the_file_and_a_missing_or_damaged_one_turns_the_check_off()
    {
        var path = Path.Combine(_dir, UpdateCheck.ConfigName);
        Assert.IsNull(UpdateCheck.LoadConfig(path).CheckAddress);
        File.WriteAllText(path, "{ // a note\n \"checkUrl\": \"https://example.org/v.json\", }");
        var config = UpdateCheck.LoadConfig(path);
        Assert.AreEqual("https://example.org/v.json", config.CheckAddress?.ToString());
        Assert.AreEqual(1, config.EveryDays);
        File.WriteAllText(path, "{");
        Assert.IsNull(UpdateCheck.LoadConfig(path).CheckAddress);
    }
}

using System.Text.Json;
using ValoCapture.Core.Game;
using ValoCapture.Core.Sessions;

namespace ValoCapture.Core.Tests;

public class MatchTimelineTests
{
    private const string Me = "me";
    private const long GameStart = 1_800_000_000_000;

    private static object Kill(long gameTime, long roundTime, string killer, string victim, int round = 0, params string[] assistants) => new
    {
        gameTime,
        roundTime,
        round,
        killer,
        victim,
        assistants,
        finishingDamage = new { damageType = "Weapon", damageItem = "VANDAL" },
    };

    private static string Match(object[]? topKills = null, object[]? rounds = null, object[]? players = null, object[]? teams = null) => JsonSerializer.Serialize(new
    {
        matchInfo = new { matchId = "m1", queueID = "deathmatch", mapId = "/Game/Maps/Triad/Triad", gameStartMillis = GameStart, gameLengthMillis = 300_000 },
        players,
        teams,
        kills = topKills,
        roundResults = rounds ?? [],
    });

    private static object Player(string subject, string teamId) => new { subject, teamId };

    private static object Team(string teamId, bool won, int roundsWon, int numPoints = 0) => new { teamId, won, roundsWon, numPoints };

    [Fact]
    public void Deathmatch_TopLevelKills_ConvertsToVideoTime()
    {
        var json = Match(topKills:
        [
            Kill(10_000, 9_000, "a", "b"),
            Kill(38_000, 37_000, "x", Me),
            Kill(42_000, 41_000, Me, "x"),
            Kill(50_000, 49_000, "y", "z", 0, Me),
        ]);
        // 試合開始の 5 秒後に録画開始
        var recordStart = DateTimeOffset.FromUnixTimeMilliseconds(GameStart + 5_000);

        var t = MatchTimelineBuilder.Build(json, Me, recordStart, TimeSpan.FromMinutes(5));

        Assert.Equal((1, 1, 1), (t.MyKills, t.MyDeaths, t.MyAssists));
        var death = t.Events.Single(e => e.Type == MatchEventType.Death);
        Assert.Equal(38_000, death.GameTimeMs);
        Assert.Equal(33_000, death.VideoTimeMs);
        Assert.Equal("VANDAL", death.DamageItem);
    }

    [Fact]
    public void EventsOutsideRecording_HaveNullVideoTime()
    {
        var json = Match(topKills:
        [
            Kill(2_000, 1_000, Me, "x"),     // 録画開始前
            Kill(100_000, 99_000, Me, "x"),  // 録画停止後（退出後）
        ]);
        var recordStart = DateTimeOffset.FromUnixTimeMilliseconds(GameStart + 5_000);

        var t = MatchTimelineBuilder.Build(json, Me, recordStart, TimeSpan.FromSeconds(60));

        Assert.All(t.Events.Where(e => e.Type == MatchEventType.Kill), e => Assert.Null(e.VideoTimeMs));
    }

    [Fact]
    public void RoundBased_ReadsKillsFromPlayerStats_AndDerivesRoundStarts()
    {
        var json = Match(rounds:
        [
            new { roundNum = 0, playerStats = new[] { new { kills = new[] { Kill(60_000, 20_000, Me, "x") } } } },
            new { roundNum = 1, playerStats = new[] { new { kills = new[] { Kill(150_000, 30_000, "x", Me) } } } },
        ]);

        var t = MatchTimelineBuilder.Build(json, Me, DateTimeOffset.FromUnixTimeMilliseconds(GameStart), null, offsetMs: 500);

        var starts = t.Events.Where(e => e.Type == MatchEventType.RoundStart).ToList();
        Assert.Equal([40_000L, 120_000L], starts.Select(e => e.GameTimeMs));
        Assert.Equal(1, t.Events.Single(e => e.Type == MatchEventType.Death).Round);
        Assert.Equal(60_500, t.Events.Single(e => e.Type == MatchEventType.Kill).VideoTimeMs);
    }

    [Fact]
    public void ParticipationPeriods_UseFirstJoinAsGameTimeOrigin()
    {
        // コンペティティブ: gameStartMillis はエージェント選択の開始で、参加はその約 105 秒後
        static object P(string subject, long joinAfterStartMs) => new
        {
            subject,
            teamId = "Blue",
            participationPeriods = new[]
            {
                new { sessionStartTime = DateTimeOffset.FromUnixTimeMilliseconds(GameStart + joinAfterStartMs).ToString("yyyy-MM-ddTHH:mm:ss.fffZ") },
            },
        };
        var json = Match(topKills: [Kill(60_000, 20_000, Me, "x")], players: [P(Me, 105_500), P("x", 105_000)]);
        var origin = GameStart + 105_000 - MatchTimelineBuilder.JoinLeadMs;
        var recordStart = DateTimeOffset.FromUnixTimeMilliseconds(origin + 2_000);

        var t = MatchTimelineBuilder.Build(json, Me, recordStart, TimeSpan.FromMinutes(5), offsetMs: 500);

        Assert.Equal(origin, t.GameTimeOrigin);
        Assert.Equal(58_500, t.Events.Single(e => e.Type == MatchEventType.Kill).VideoTimeMs);
    }

    [Fact]
    public void LoadTimeline_RebuildsOutdatedVersion()
    {
        var dir = Path.Combine(Path.GetTempPath(), "valocapture-test-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        try
        {
            var session = new MatchSession
            {
                Directory = dir,
                Puuid = Me,
                RecordStartedAt = DateTimeOffset.FromUnixTimeMilliseconds(GameStart),
                OffsetMs = 1_000,
            };
            session.SaveJson(MatchSession.MatchFile, Match(topKills: [Kill(10_000, 9_000, Me, "x")]));
            session.SaveTimeline(new MatchTimeline("m1", "deathmatch", "", GameStart, 0, 0, 0, 0, []));

            var t = session.LoadTimeline();

            Assert.Equal(MatchTimelineBuilder.CurrentVersion, t?.Version);
            Assert.Equal(11_000, t?.Events.Single(e => e.Type == MatchEventType.Kill).VideoTimeMs);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Events_CarryAgentsOfKillerAndVictim()
    {
        const string jett = "add6443a-41bd-e414-f6ad-e58d267f4e95", reyna = "a3bfb853-43b2-7238-a4f1-ad90e9e46bcc";
        var json = Match(
            topKills: [Kill(10_000, 9_000, Me, "x"), Kill(20_000, 19_000, "x", Me)],
            players: [new { subject = Me, teamId = "Blue", characterId = jett }, new { subject = "x", teamId = "Red", characterId = reyna }]);

        var t = MatchTimelineBuilder.Build(json, Me, null, null);

        var kill = t.Events.Single(e => e.Type == MatchEventType.Kill);
        var death = t.Events.Single(e => e.Type == MatchEventType.Death);
        Assert.Equal((jett, reyna), (kill.KillerAgent, kill.VictimAgent));
        Assert.Equal((reyna, jett), (death.KillerAgent, death.VictimAgent));
        Assert.Equal("Reyna", DisplayNames.Agent(kill.VictimAgent));
        Assert.Null(DisplayNames.Agent("unknown"));
    }

    [Fact]
    public void NoRecordStart_LeavesVideoTimeNull()
    {
        var json = Match(topKills: [Kill(10_000, 9_000, Me, "x")]);
        var t = MatchTimelineBuilder.Build(json, Me, null, null);
        Assert.All(t.Events, e => Assert.Null(e.VideoTimeMs));
    }

    [Fact]
    public void RoundBased_ReadsResultFromMyTeam()
    {
        var json = Match(
            players: [Player(Me, "Blue"), Player("x", "Red")],
            teams: [Team("Red", true, 13, 13), Team("Blue", false, 7, 7)]);

        var t = MatchTimelineBuilder.Build(json, Me, null, null);

        Assert.Equal(new MatchResult(MatchOutcome.Loss, 7, 13), t.Result);
    }

    [Fact]
    public void Deathmatch_UsesPointsAndBestOpponent()
    {
        var json = Match(
            players: [Player(Me, Me), Player("a", "a"), Player("b", "b")],
            teams: [Team(Me, true, 1, 40), Team("a", false, 0, 31), Team("b", false, 0, 35)]);

        Assert.Equal(new MatchResult(MatchOutcome.Win, 40, 35), MatchTimelineBuilder.ReadResult(json, Me));
    }

    [Fact]
    public void NoWinner_IsDraw()
    {
        var json = Match(
            players: [Player(Me, "Blue")],
            teams: [Team("Red", false, 12, 12), Team("Blue", false, 12, 12)]);

        Assert.Equal(MatchOutcome.Draw, MatchTimelineBuilder.ReadResult(json, Me)?.Outcome);
    }

    [Fact]
    public void MissingTeams_ResultIsNull()
    {
        var json = Match(topKills: [Kill(10_000, 9_000, Me, "x")]);
        Assert.Null(MatchTimelineBuilder.Build(json, Me, null, null).Result);
    }

    [Fact]
    public void EstimateOffsetMs_UsesMedianLagOfLogRoundStarts()
    {
        // ラウンド開始（40 / 120 / 200 / 300 秒）の 7.03 秒後にログの行。3 ラウンド目だけ 1 秒ずれていて（外れ値として除く）、4 ラウンド目は行がない
        var logs = new[] { LogAt(47_030), LogAt(127_040), LogAt(208_030), LogAt(10_000_000) };

        Assert.Equal(7_035 + MatchTimelineBuilder.LogToKillFeedMs, MatchTimelineBuilder.EstimateOffsetMs(FourRounds(), logs));
    }

    private static string FourRounds() => Match(rounds:
    [
        new { roundNum = 0, playerStats = new[] { new { kills = new[] { Kill(60_000, 20_000, Me, "x") } } } },
        new { roundNum = 1, playerStats = new[] { new { kills = new[] { Kill(150_000, 30_000, "x", Me) } } } },
        new { roundNum = 2, playerStats = new[] { new { kills = new[] { Kill(250_000, 50_000, "x", "y") } } } },
        new { roundNum = 3, playerStats = new[] { new { kills = new[] { Kill(330_000, 30_000, "y", "x") } } } },
    ]);

    private static DateTimeOffset LogAt(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(GameStart + ms);

    [Fact]
    public void EstimateOffsetMs_HandlesLargeLag_WhenClockIsFast()
    {
        // PC の時計が 5.7 秒進んでいて、ログの行がラウンド開始（40 / 120 / 200 / 300 秒）の 12.57 秒後に出る（2026-12-05 の試合）
        var logs = new[] { LogAt(52_570), LogAt(132_575), LogAt(212_572), LogAt(312_578) };

        Assert.Equal(12_573 + MatchTimelineBuilder.LogToKillFeedMs, MatchTimelineBuilder.EstimateOffsetMs(FourRounds(), logs));
    }

    [Fact]
    public void EstimateOffsetMs_UsesLagBeforeClockJump()
    {
        // 2 ラウンド目のあとで時刻同期により時計が 5.66 秒戻った（2026-11-23 の試合）。後半のほうが多くても前半の差を使う
        var json = Match(rounds:
        [
            new { roundNum = 0, playerStats = new[] { new { kills = new[] { Kill(60_000, 20_000, Me, "x") } } } },
            new { roundNum = 1, playerStats = new[] { new { kills = new[] { Kill(150_000, 30_000, "x", Me) } } } },
            new { roundNum = 2, playerStats = new[] { new { kills = new[] { Kill(250_000, 50_000, "x", "y") } } } },
            new { roundNum = 3, playerStats = new[] { new { kills = new[] { Kill(330_000, 30_000, "y", "x") } } } },
            new { roundNum = 4, playerStats = new[] { new { kills = new[] { Kill(420_000, 20_000, "y", "x") } } } },
        ]);
        var logs = new[] { LogAt(52_500), LogAt(132_510), LogAt(206_850), LogAt(306_840), LogAt(406_860) };

        Assert.Equal(12_505 + MatchTimelineBuilder.LogToKillFeedMs, MatchTimelineBuilder.EstimateOffsetMs(json, logs));
    }

    [Fact]
    public void EstimateOffsetMs_ReturnsNull_WhenNoLogMatches()
    {
        var json = Match(topKills: [Kill(60_000, 20_000, Me, "x")]);
        Assert.Null(MatchTimelineBuilder.EstimateOffsetMs(json, []));
        Assert.Null(MatchTimelineBuilder.EstimateOffsetMs(json, [DateTimeOffset.FromUnixTimeMilliseconds(GameStart + 100_000)]));
    }
}

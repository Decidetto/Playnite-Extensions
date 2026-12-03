using KNARZhelper.ScreenshotsCommon.Models;
using Playnite.SDK.Models;
using ScreenshotUtilitiesIGDBProvider;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ScreenshotUtilities.Test;

public class IgdbLookupTest
{
    private const string SearchFields = "fields id,name,first_release_date,alternative_names.name,platforms.slug,platforms.name,platforms.abbreviation,release_dates.y,release_dates.platform,screenshots.image_id; where version_parent = null; limit 50;";

    private static readonly Platform Pc = new("PC (Windows)") { SpecificationId = "pc_windows" };
    private static readonly Platform Ps2 = new("Sony PlayStation 2") { SpecificationId = "sony_playstation2" };
    private static readonly IgdbPlatform IgdbPc = new() { Id = 6, Slug = "win", Name = "PC (Microsoft Windows)", Abbreviation = "PC" };
    private static readonly IgdbPlatform IgdbPs1 = new() { Id = 7, Slug = "ps", Name = "PlayStation", Abbreviation = "PS1" };
    private static readonly IgdbPlatform IgdbPs2 = new() { Id = 8, Slug = "ps2", Name = "PlayStation 2", Abbreviation = "PS2" };

    private readonly IgdbFakeHandler _handler = new();

    private static long Unix(int year, int month = 1, int day = 1, int hour = 12, int minute = 0) =>
        new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    private static IgdbGame Candidate(long id, string name, int? year, params IgdbPlatform[] platforms) => new()
    {
        Id = id,
        Name = name,
        FirstReleaseDate = year == null ? null : Unix(year.Value),
        Platforms = [.. platforms]
    };

    private static IgdbGame Match(string name, IReadOnlyCollection<Platform> platforms, int? year, params IgdbGame[] candidates) =>
        IgdbLookup.FindStrictMatch(name, platforms, year, candidates);

    private static Game GameWithLinks(string name, params string[] urls) => new(name)
    {
        Links = [.. urls.Select(u => new Link("link", u))]
    };

    private IgdbClient NewClient() => new(() => "id", () => "secret", _handler);

    [Theory]
    [InlineData("Pokémon", "pokemon")]
    [InlineData("Half-Life: Source", "Half Life Source")]
    [InlineData("Half–Life: Source", "Half Life Source")]
    [InlineData("S.T.A.L.K.E.R.", "STALKER")]
    [InlineData("Assassin’s Creed", "Assassins Creed")]
    [InlineData("Assassin's Creed", "Assassins Creed")]
    [InlineData("Doom   II", "DOOM II")]
    public void NormalizeTreatsVariantsAsEqual(string a, string b)
    {
        Assert.NotNull(IgdbLookup.Normalize(a));
        Assert.Equal(IgdbLookup.Normalize(a), IgdbLookup.Normalize(b));
    }

    [Fact]
    public void JapaneseTitlesStayNonEmptyAndDistinct()
    {
        var first = IgdbLookup.Normalize("ドラゴンクエスト");
        var second = IgdbLookup.Normalize("ファイナルファンタジー");

        Assert.False(string.IsNullOrEmpty(first));
        Assert.False(string.IsNullOrEmpty(second));
        Assert.NotEqual(first, second);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("!!! :-")]
    public void EmptyOrPunctuationOnlyNamesNormalizeToNullAndNeverMatch(string name)
    {
        Assert.Null(IgdbLookup.Normalize(name));
        Assert.Null(Match(name, null, null, Candidate(1, name, null), Candidate(2, "!!!", null)));
    }

    [Fact]
    public void OneAcceptedResultMatches() =>
        Assert.Equal(1, Match("Doom", [Pc], 1993, Candidate(1, "DOOM", 1993, IgdbPc), Candidate(2, "Doom", 1995, IgdbPs1), Candidate(3, "Doom 3", 2004, IgdbPc))?.Id);

    [Fact]
    public void AnAlternativeNameMatches()
    {
        var candidate = Candidate(1, "Biohazard", 1996, IgdbPc);
        candidate.AlternativeNames = [new() { Name = "Resident Evil" }];

        Assert.Equal(1, Match("Resident Evil", [Pc], 1996, candidate)?.Id);
    }

    [Fact]
    public void TwoAcceptedResultsGiveNoMatch() =>
        Assert.Null(Match("Doom", [Pc], null, Candidate(1, "Doom", 1993, IgdbPc), Candidate(2, "Doom", 2016, IgdbPc)));

    [Fact]
    public void NoAcceptedResultGivesNoMatch() =>
        Assert.Null(Match("Doom", [Pc], 1993, Candidate(1, "Quake", 1996, IgdbPc)));

    [Fact]
    public void TheSameIdTwiceCountsOnce() =>
        Assert.Equal(1, Match("Doom", [Pc], 1993, Candidate(1, "Doom", 1993, IgdbPc), Candidate(1, "Doom", 1993, IgdbPc))?.Id);

    [Theory]
    [InlineData("pc_windows", "win")]
    [InlineData("sony_playstation2", "ps2")]
    [InlineData("sega_cd", "sega-cd")]
    [InlineData("nintendo_3ds", "new-3ds")]
    [InlineData("philips_cdi", "philips-cdi")]
    public void PlatformsMatchBySpecificationId(string specificationId, string slug) =>
        Assert.NotNull(Match("Doom", [new Platform("whatever") { SpecificationId = specificationId }], null,
            Candidate(1, "Doom", null, new IgdbPlatform { Id = 1, Slug = slug, Name = "Other name" })));

    [Theory]
    [InlineData("Apple Pippin", "Pippin")]
    [InlineData("Pippin", "Apple Pippin")]
    public void CustomPlatformsMatchByNameOrAbbreviation(string playniteName, string other)
    {
        var byName = new IgdbPlatform { Id = 1, Slug = "x", Name = playniteName };
        var byAbbreviation = new IgdbPlatform { Id = 2, Slug = "y", Name = other, Abbreviation = playniteName };

        Assert.NotNull(Match("Doom", [new Platform(playniteName)], null, Candidate(1, "Doom", null, byName)));
        Assert.NotNull(Match("Doom", [new Platform(playniteName)], null, Candidate(1, "Doom", null, byAbbreviation)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not_in_the_table")]
    public void AnUnknownPlatformMatchesNothing(string specificationId) =>
        Assert.Null(Match("Doom", [new Platform("My Box") { SpecificationId = specificationId }], null, Candidate(1, "Doom", null, IgdbPc, IgdbPs2)));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AGameWithoutPlatformsSkipsThePlatformTest(bool emptyList) =>
        Assert.NotNull(Match("Doom", emptyList ? [] : null, null, Candidate(1, "Doom", null, IgdbPs1)));

    [Fact]
    public void ACandidateWithoutPlatformsFailsWhenTheGameHasOne()
    {
        var candidate = Candidate(1, "Doom", null);
        candidate.Platforms = null;

        Assert.Null(Match("Doom", [Pc], null, candidate));
        Assert.Null(Match("Doom", [Pc], null, Candidate(2, "Doom", null)));
    }

    [Theory]
    [InlineData(1993, true)]
    [InlineData(1994, false)]
    public void TheYearMustEqualTheFirstReleaseYear(int gameYear, bool matches) =>
        Assert.Equal(matches, Match("Doom", [Pc], gameYear, Candidate(1, "Doom", 1993, IgdbPc)) != null);

    [Fact]
    public void ALaterPortOnASharedPlatformMatches()
    {
        var candidate = Candidate(1, "Max Payne", 2001, IgdbPc, IgdbPs2);
        candidate.ReleaseDates = [new() { Y = 2001, Platform = IgdbPc.Id }, new() { Y = 2005, Platform = IgdbPs2.Id }];

        Assert.NotNull(Match("Max Payne", [Ps2], 2005, candidate));
    }

    [Fact]
    public void AReleaseYearOnAnotherPlatformDoesNotCount()
    {
        var candidate = Candidate(1, "Max Payne", 2001, IgdbPc, IgdbPs2);
        candidate.ReleaseDates = [new() { Y = 2005, Platform = IgdbPs2.Id }];

        Assert.Null(Match("Max Payne", [Pc], 2005, candidate));
    }

    [Fact]
    public void AReleaseDateWithoutYearIsIgnored()
    {
        var candidate = Candidate(1, "Max Payne", 2001, IgdbPs2);
        candidate.ReleaseDates = [new() { Y = null, Platform = IgdbPs2.Id }];

        Assert.Null(Match("Max Payne", [Ps2], 2005, candidate));
    }

    [Fact]
    public void AnUnknownGameYearSkipsTheYearTest() =>
        Assert.NotNull(Match("Doom", [Pc], null, Candidate(1, "Doom", 1993, IgdbPc)));

    [Fact]
    public void AllIgdbYearsUnknownSkipsTheYearTest()
    {
        var candidate = Candidate(1, "Max Payne", null, IgdbPc, IgdbPs2);
        candidate.ReleaseDates = [new() { Y = null, Platform = IgdbPs2.Id }, new() { Y = 2001, Platform = IgdbPc.Id }];

        Assert.NotNull(Match("Max Payne", [Ps2], 2005, candidate));
    }

    [Theory]
    [InlineData(2001, true)]
    [InlineData(2005, false)]
    public void AGameWithoutPlatformsUsesOnlyTheFirstReleaseYear(int gameYear, bool matches)
    {
        var candidate = Candidate(1, "Max Payne", 2001, IgdbPc, IgdbPs2);
        candidate.ReleaseDates = [new() { Y = 2005, Platform = IgdbPs2.Id }];

        Assert.Equal(matches, Match("Max Payne", null, gameYear, candidate) != null);
    }

    [Fact]
    public void AFirstReleaseDateOfZeroIsUnknown()
    {
        var candidate = Candidate(1, "Doom", null, IgdbPc);
        candidate.FirstReleaseDate = 0;

        Assert.NotNull(Match("Doom", [Pc], 1993, candidate));
    }

    [Theory]
    [InlineData(1993, 12, 31, 23, 30, 1993, true)]
    [InlineData(1994, 1, 1, 0, 0, 1994, true)]
    [InlineData(1993, 12, 31, 23, 30, 1994, false)]
    public void TheFirstReleaseYearIsTakenInUtc(int year, int month, int day, int hour, int minute, int gameYear, bool matches)
    {
        var candidate = Candidate(1, "Doom", null, IgdbPc);
        candidate.FirstReleaseDate = Unix(year, month, day, hour, minute);

        Assert.Equal(matches, Match("Doom", [Pc], gameYear, candidate) != null);
    }

    [Theory]
    [InlineData(253402300800)]
    [InlineData(long.MaxValue)]
    public void FirstReleaseDatesBeyondYear9999AreUnknown(long firstReleaseDate)
    {
        var candidate = Candidate(1, "Doom", null, IgdbPc);
        candidate.FirstReleaseDate = firstReleaseDate;

        Assert.Equal("PC · ID 1", IgdbLookup.Describe(candidate));
        Assert.NotNull(Match("Doom", [Pc], 1993, candidate));
    }

    [Fact]
    public void TwoResultsPassingTheYearRuleGiveNoMatch()
    {
        var port = Candidate(2, "Max Payne", 2001, IgdbPs2);
        port.ReleaseDates = [new() { Y = 2005, Platform = IgdbPs2.Id }];

        Assert.Null(Match("Max Payne", [Ps2], 2005, Candidate(1, "Max Payne", 2005, IgdbPs2), port));
    }

    [Theory]
    [InlineData("https://www.igdb.com/games/half-life")]
    [InlineData("http://igdb.com/games/Half-Life/")]
    [InlineData("https://www.igdb.com/games/half-life?utm_source=x")]
    [InlineData("https://www.igdb.com/games/half-life#media")]
    public void TheSlugIsReadFromAnIgdbGameLink(string url) =>
        Assert.Equal("half-life", IgdbLookup.TryGetSlug(GameWithLinks("Half-Life", url)));

    [Theory]
    [InlineData("https://www.igdb.com/companies/valve")]
    [InlineData("https://www.igdb.com/games/")]
    [InlineData("https://notigdb.com/games/half-life")]
    public void OtherLinksGiveNoSlug(string url) =>
        Assert.Null(IgdbLookup.TryGetSlug(GameWithLinks("Half-Life", url)));

    [Fact]
    public void TheFirstMatchingLinkWins()
    {
        Assert.Equal("doom", IgdbLookup.TryGetSlug(GameWithLinks("Doom", "https://www.igdb.com/companies/id", "https://www.igdb.com/games/doom", "https://www.igdb.com/games/quake")));
        Assert.Null(IgdbLookup.TryGetSlug(new Game("Doom")));
    }

    [Theory]
    [InlineData("a\"b", "a\\\"b")]
    [InlineData("a\\b", "a\\\\b")]
    [InlineData("a\r\nb\tc", "a  b c")]
    public void EscapeApicalypseEscapesQuotesAndBackslashes(string raw, string escaped) =>
        Assert.Equal(escaped, IgdbLookup.EscapeApicalypse(raw));

    [Fact]
    public void EverySlugInThePlatformTableIsWellFormed() =>
        Assert.All(IgdbPlatforms.SlugsBySpecificationId.Values.SelectMany(s => s), slug => Assert.Matches(new Regex("^[a-z0-9-]+$"), slug));

    [Fact]
    public async Task ARecordedIgdbResponseDeserialises()
    {
        _handler.Games = (_, _) => Task.FromResult(IgdbFakeHandler.Json(
            "[{\"id\":233,\"alternative_names\":[{\"id\":1,\"name\":\"HL\"}],\"first_release_date\":910396800,\"name\":\"Half-Life\"," +
            "\"platforms\":[{\"id\":6,\"abbreviation\":\"PC\",\"name\":\"PC (Microsoft Windows)\",\"slug\":\"win\"}]," +
            "\"release_dates\":[{\"id\":5,\"platform\":6,\"y\":1998},{\"id\":6,\"platform\":6}],\"screenshots\":[{\"id\":9,\"image_id\":\"sc6lbo\"}]}]"));

        var game = Assert.Single(await NewClient().QueryGamesAsync("x", CancellationToken.None));

        Assert.Equal(233, game.Id);
        Assert.Equal("Half-Life", game.Name);
        Assert.Equal(910396800, game.FirstReleaseDate);
        Assert.Equal("HL", Assert.Single(game.AlternativeNames).Name);
        Assert.Equal("win", Assert.Single(game.Platforms).Slug);
        Assert.Equal(1998, game.ReleaseDates[0].Y);
        Assert.Null(game.ReleaseDates[1].Y);
        Assert.Equal(6, game.ReleaseDates[0].Platform);
        Assert.Equal("sc6lbo", Assert.Single(game.Screenshots).ImageId);
    }

    [Fact]
    public async Task ASavedIdQueriesByIdAndNeverSearches()
    {
        _handler.Games = (_, _) => Task.FromResult(IgdbFakeHandler.Json("[{\"id\":233,\"screenshots\":[{\"image_id\":\"abc\"}]}]"));

        var found = await IgdbLookup.FindGameAsync(NewClient(), GameWithLinks("Half-Life", "https://www.igdb.com/games/half-life"), [Pc], "233", CancellationToken.None);

        Assert.Equal(233, found.Id);
        Assert.Equal("fields id,screenshots.image_id; where id = 233;", Assert.Single(_handler.GameRequests).Body);
    }

    [Fact]
    public async Task ASavedIdIgdbNoLongerKnowsIsFoundWithoutScreenshots()
    {
        var found = await IgdbLookup.FindGameAsync(NewClient(), new Game("Half-Life"), [Pc], "233", CancellationToken.None);

        Assert.Equal(233, found.Id);
        Assert.Null(found.Screenshots);
        Assert.Single(_handler.GameRequests);
    }

    [Fact]
    public async Task ALinkQueriesBySlugAndNeverSearches()
    {
        _handler.Games = (_, _) => Task.FromResult(IgdbFakeHandler.Json("[{\"id\":1}]"));

        var found = await IgdbLookup.FindGameAsync(NewClient(), GameWithLinks("Half-Life", "https://www.igdb.com/games/Half-Life"), [Pc], null, CancellationToken.None);

        Assert.Equal(1, found.Id);
        Assert.Equal("fields id,screenshots.image_id; where slug = \"half-life\";", Assert.Single(_handler.GameRequests).Body);
    }

    [Fact]
    public async Task AnUnknownSlugFallsThroughToTheSearch()
    {
        _handler.Games = (r, _) => Task.FromResult(IgdbFakeHandler.Json(r.Body.StartsWith("search")
            ? "[{\"id\":5,\"name\":\"Half-Life\",\"platforms\":[{\"id\":6,\"slug\":\"win\"}]}]"
            : "[]"));

        var found = await IgdbLookup.FindGameAsync(NewClient(), GameWithLinks("Half-Life", "https://www.igdb.com/games/hl"), [Pc], null, CancellationToken.None);

        Assert.Equal(5, found.Id);
        Assert.Equal(2, _handler.GameRequests.Count);
        Assert.StartsWith("search \"Half-Life\";", _handler.GameRequests[1].Body);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("")]
    [InlineData(null)]
    public async Task WithoutAUsableIdOrLinkOneSearchIsSent(string savedId)
    {
        var found = await IgdbLookup.FindGameAsync(NewClient(), new Game("Half-Life \"Source\""), [Pc], savedId, CancellationToken.None);

        Assert.Null(found);
        Assert.Equal($"search \"Half-Life \\\"Source\\\"\"; {SearchFields}", Assert.Single(_handler.GameRequests).Body);
    }

    [Fact]
    public async Task ANameThatNormalizesToNothingSendsNoSearch()
    {
        var found = await IgdbLookup.FindGameAsync(NewClient(), new Game("!!! :-"), [Pc], null, CancellationToken.None);

        Assert.Null(found);
        Assert.Empty(_handler.GameRequests);
    }

    [Fact]
    public async Task TheSearchResultIsCheckedByTheStrictMatcher()
    {
        _handler.Games = (_, _) => Task.FromResult(IgdbFakeHandler.Json(
            "[{\"id\":1,\"name\":\"Doom\",\"first_release_date\":" + Unix(1993) + ",\"platforms\":[{\"id\":6,\"slug\":\"win\"}]}," +
            "{\"id\":2,\"name\":\"Doom\",\"first_release_date\":" + Unix(2016) + ",\"platforms\":[{\"id\":6,\"slug\":\"win\"}]}]"));
        var game = new Game("Doom") { ReleaseDate = new ReleaseDate(2016) };

        var found = await IgdbLookup.FindGameAsync(NewClient(), game, [Pc], null, CancellationToken.None);

        Assert.Equal(2, found.Id);
    }

    [Fact]
    public void ScreenshotsUseUncroppedSizesInIgdbOrder()
    {
        var game = new IgdbGame { Id = 1, Screenshots = [new() { ImageId = "a" }, new() { ImageId = "b" }] };

        var screenshots = IgdbLookup.ToScreenshots(game);

        Assert.Equal(["https://images.igdb.com/igdb/image/upload/t_1080p/a.jpg", "https://images.igdb.com/igdb/image/upload/t_1080p/b.jpg"], screenshots.Select(s => s.Path));
        Assert.Equal(["https://images.igdb.com/igdb/image/upload/t_logo_med/a.jpg", "https://images.igdb.com/igdb/image/upload/t_logo_med/b.jpg"], screenshots.Select(s => s.ThumbnailPath));
        Assert.Equal([0, 1], screenshots.Select(s => s.SortOrder));
        Assert.All(screenshots, s =>
        {
            Assert.Equal(MediaType.Promoshot, s.Type);
            Assert.DoesNotContain("t_screenshot_", s.Path + s.ThumbnailPath);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NoScreenshotsGiveNone(bool emptyList)
    {
        Assert.Empty(IgdbLookup.ToScreenshots(new IgdbGame { Id = 1, Screenshots = emptyList ? [] : null }));
        Assert.Empty(IgdbLookup.ToScreenshots(null));
    }

    [Fact]
    public void DescribeListsYearPlatformsAndId()
    {
        var game = Candidate(233, "Half-Life", 1998, new IgdbPlatform { Abbreviation = "PC", Name = "PC (Microsoft Windows)" }, new IgdbPlatform { Name = "PS" });

        Assert.Equal("1998 · PC, PS · ID 233", IgdbLookup.Describe(game));

        game.FirstReleaseDate = null;
        Assert.Equal("PC, PS · ID 233", IgdbLookup.Describe(game));

        game.FirstReleaseDate = Unix(1998);
        game.Platforms = null;
        Assert.Equal("1998 · ID 233", IgdbLookup.Describe(game));
    }

    [Fact]
    public async Task SearchResultsListNameDescriptionAndId()
    {
        _handler.Games = (_, _) => Task.FromResult(IgdbFakeHandler.Json(
            "[{\"id\":233,\"name\":\"Half-Life\",\"first_release_date\":" + Unix(1998) + ",\"platforms\":[{\"id\":6,\"abbreviation\":\"PC\"}]},{\"id\":9,\"name\":\"Half-Life 2\"}]"));

        var results = await IgdbLookup.SearchResultsAsync(NewClient(), "half \"life\"", CancellationToken.None);

        Assert.Equal("search \"half \\\"life\\\"\"; fields id,name,first_release_date,platforms.name,platforms.abbreviation; where version_parent = null; limit 50;", Assert.Single(_handler.GameRequests).Body);
        Assert.Equal(["Half-Life", "Half-Life 2"], results.Select(r => r.Name));
        Assert.Equal(["1998 · PC · ID 233", "ID 9"], results.Select(r => r.Description));
        Assert.Equal(["233", "9"], results.Select(r => r.Identifier));
    }

    [Fact]
    public async Task AnOutOfRangeReleaseDateStillListsTheOtherResults()
    {
        _handler.Games = (_, _) => Task.FromResult(IgdbFakeHandler.Json(
            "[{\"id\":1,\"name\":\"Broken\",\"first_release_date\":" + long.MaxValue + "},{\"id\":2,\"name\":\"Fine\",\"first_release_date\":" + Unix(1998) + "}]"));

        var results = await IgdbLookup.SearchResultsAsync(NewClient(), "x", CancellationToken.None);

        Assert.Equal(["ID 1", "1998 · ID 2"], results.Select(r => r.Description));
    }
}

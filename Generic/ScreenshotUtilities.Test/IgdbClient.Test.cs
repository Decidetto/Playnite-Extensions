using ScreenshotUtilitiesIGDBProvider;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ScreenshotUtilities.Test;

/// <summary>
/// Fake Twitch/IGDB endpoint: counts token requests and records each IGDB request.
/// </summary>
internal sealed class IgdbFakeHandler : HttpMessageHandler
{
    private readonly object _lock = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public Func<int, CancellationToken, Task<HttpResponseMessage>> Token { get; set; } = (n, _) => Task.FromResult(TokenResponse($"token{n}"));
    public Func<GameRequest, CancellationToken, Task<HttpResponseMessage>> Games { get; set; } = (_, _) => Task.FromResult(Json("[]"));
    public List<string> TokenUrls { get; } = [];
    public List<GameRequest> GameRequests { get; } = [];

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StringContent(json) };

    public static HttpResponseMessage TokenResponse(string token, int expiresIn = 3600) =>
        Json($"{{\"access_token\":\"{token}\",\"expires_in\":{expiresIn},\"token_type\":\"bearer\"}}");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri.Host == "id.twitch.tv")
        {
            int count;
            lock (_lock)
            {
                TokenUrls.Add(request.RequestUri.ToString());
                count = TokenUrls.Count;
            }

            return await Token(count, cancellationToken);
        }

        var gameRequest = new GameRequest(
            request.RequestUri.ToString(),
            request.Headers.TryGetValues("Client-ID", out var ids) ? ids.Single() : null,
            request.Headers.Authorization?.ToString(),
            await request.Content.ReadAsStringAsync(),
            _clock.Elapsed);

        lock (_lock)
        {
            GameRequests.Add(gameRequest);
        }

        return await Games(gameRequest, cancellationToken);
    }

    internal sealed class GameRequest(string url, string clientId, string authorization, string body, TimeSpan started)
    {
        public string Authorization { get; } = authorization;
        public string Body { get; } = body;
        public string ClientId { get; } = clientId;
        public TimeSpan Started { get; } = started;
        public string Url { get; } = url;
    }
}

public class IgdbClientTest
{
    private const string Body = "fields id; where id = 1;";
    private readonly IgdbFakeHandler _handler = new();
    private string _clientId = "id";
    private string _clientSecret = "secret";
    private DateTime _now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private IgdbClient NewClient() => new(() => _clientId, () => _clientSecret, _handler, () => _now);

    private static Task<HttpResponseMessage> Status(HttpStatusCode status) => Task.FromResult(new HttpResponseMessage(status));

    [Fact]
    public async Task TwoQueriesMakeOneTokenRequestAndSendTheHeadersAndBody()
    {
        _handler.Games = (_, _) => Task.FromResult(IgdbFakeHandler.Json("[{\"id\":7,\"name\":\"Doom\"}]"));
        var client = NewClient();

        var games = await client.QueryGamesAsync(Body, CancellationToken.None);
        await client.QueryGamesAsync(Body, CancellationToken.None);

        Assert.Single(_handler.TokenUrls);
        Assert.Contains("client_id=id", _handler.TokenUrls[0]);
        Assert.Contains("grant_type=client_credentials", _handler.TokenUrls[0]);
        Assert.Equal(7, Assert.Single(games).Id);
        Assert.All(_handler.GameRequests, r =>
        {
            Assert.Equal("https://api.igdb.com/v4/games", r.Url);
            Assert.Equal("id", r.ClientId);
            Assert.Equal("Bearer token1", r.Authorization);
            Assert.Equal(Body, r.Body);
        });
    }

    [Fact]
    public async Task CredentialsAreTrimmed()
    {
        _clientId = "  id ";
        _clientSecret = " secret  ";

        await NewClient().QueryGamesAsync(Body, CancellationToken.None);

        Assert.Contains("client_id=id&client_secret=secret&", _handler.TokenUrls[0]);
        Assert.Equal("id", _handler.GameRequests[0].ClientId);
    }

    [Fact]
    public async Task UnauthorizedRenewsTheTokenOnceAndRepeatsTheRequest()
    {
        _handler.Games = (r, _) => r.Authorization == "Bearer token1"
            ? Status(HttpStatusCode.Unauthorized)
            : Task.FromResult(IgdbFakeHandler.Json("[{\"id\":1}]"));

        var games = await NewClient().QueryGamesAsync(Body, CancellationToken.None);

        Assert.Single(games);
        Assert.Equal(2, _handler.TokenUrls.Count);
        Assert.Equal(["Bearer token1", "Bearer token2"], _handler.GameRequests.Select(r => r.Authorization));
    }

    [Fact]
    public async Task ASecondUnauthorizedThrows()
    {
        _handler.Games = (_, _) => Status(HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<HttpRequestException>(() => NewClient().QueryGamesAsync(Body, CancellationToken.None));

        Assert.Equal(2, _handler.TokenUrls.Count);
        Assert.Equal(2, _handler.GameRequests.Count);
    }

    [Fact]
    public async Task AnExpiredTokenIsRenewed()
    {
        var client = NewClient();

        await client.QueryGamesAsync(Body, CancellationToken.None);
        _now = _now.AddSeconds(3539);
        await client.QueryGamesAsync(Body, CancellationToken.None);
        Assert.Single(_handler.TokenUrls);

        _now = _now.AddSeconds(2);
        await client.QueryGamesAsync(Body, CancellationToken.None);
        Assert.Equal(2, _handler.TokenUrls.Count);
        Assert.Equal("Bearer token2", _handler.GameRequests.Last().Authorization);
    }

    [Fact]
    public async Task ChangedCredentialsRequestANewToken()
    {
        var client = NewClient();

        await client.QueryGamesAsync(Body, CancellationToken.None);
        _clientSecret = "other";
        await client.QueryGamesAsync(Body, CancellationToken.None);

        Assert.Equal(2, _handler.TokenUrls.Count);
        Assert.Equal("Bearer token2", _handler.GameRequests.Last().Authorization);
    }

    [Fact]
    public async Task TwoConcurrentFirstQueriesShareOneTokenRequest()
    {
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _handler.Token = async (n, _) =>
        {
            await release.Task;
            return IgdbFakeHandler.TokenResponse($"token{n}");
        };
        var client = NewClient();

        var first = client.QueryGamesAsync(Body, CancellationToken.None);
        var second = client.QueryGamesAsync(Body, CancellationToken.None);
        release.SetResult(true);
        await Task.WhenAll(first, second);

        Assert.Single(_handler.TokenUrls);
        Assert.All(_handler.GameRequests, r => Assert.Equal("Bearer token1", r.Authorization));
    }

    [Fact]
    public async Task ConcurrentUnauthorizedResponsesRenewTheTokenOnce()
    {
        var bothStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRejected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var rejectedCount = 0;
        _handler.Token = async (n, _) =>
        {
            // Both queries get token1; the renewal waits until both were rejected with it.
            await (n == 1 ? bothStarted.Task : secondRejected.Task);

            return IgdbFakeHandler.TokenResponse($"token{n}");
        };
        _handler.Games = (r, _) =>
        {
            if (r.Authorization != "Bearer token1")
            {
                return Task.FromResult(IgdbFakeHandler.Json("[]"));
            }

            if (Interlocked.Increment(ref rejectedCount) == 2)
            {
                secondRejected.SetResult(true);
            }

            return Status(HttpStatusCode.Unauthorized);
        };
        var client = NewClient();

        var first = client.QueryGamesAsync(Body, CancellationToken.None);
        var second = client.QueryGamesAsync(Body, CancellationToken.None);
        bothStarted.SetResult(true);
        await Task.WhenAll(first, second);

        Assert.Equal(2, _handler.TokenUrls.Count);
        Assert.Equal(2, _handler.GameRequests.Count(r => r.Authorization == "Bearer token2"));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task RejectedCredentialsAreReportedOnceAndNotRetried(HttpStatusCode status)
    {
        _handler.Token = (_, _) => Status(status);
        var client = NewClient();

        var first = await Assert.ThrowsAsync<IgdbCredentialsRejectedException>(() => client.QueryGamesAsync(Body, CancellationToken.None));
        var second = await Assert.ThrowsAsync<IgdbCredentialsRejectedException>(() => client.QueryGamesAsync(Body, CancellationToken.None));

        Assert.True(first.FirstReport);
        Assert.False(second.FirstReport);
        Assert.Single(_handler.TokenUrls);
        Assert.Empty(_handler.GameRequests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangedCredentialsAreTriedAgainAndTheRejectedPairStaysRejected(bool changeId)
    {
        _handler.Token = (n, _) => n == 1 ? Status(HttpStatusCode.Forbidden) : Task.FromResult(IgdbFakeHandler.TokenResponse($"token{n}"));
        var client = NewClient();
        await Assert.ThrowsAsync<IgdbCredentialsRejectedException>(() => client.QueryGamesAsync(Body, CancellationToken.None));

        if (changeId)
        {
            _clientId = "fixed";
        }
        else
        {
            _clientSecret = "fixed";
        }

        await client.QueryGamesAsync(Body, CancellationToken.None);
        Assert.Equal(2, _handler.TokenUrls.Count);
        Assert.Single(_handler.GameRequests);

        _clientId = "id";
        _clientSecret = "secret";
        var again = await Assert.ThrowsAsync<IgdbCredentialsRejectedException>(() => client.QueryGamesAsync(Body, CancellationToken.None));

        Assert.False(again.FirstReport);
        Assert.Equal(2, _handler.TokenUrls.Count);
        Assert.Single(_handler.GameRequests);
    }

    [Fact]
    public async Task RejectedPairsDoNotCollideWithOtherPairs()
    {
        _handler.Token = (n, _) => n == 1 ? Status(HttpStatusCode.Forbidden) : Task.FromResult(IgdbFakeHandler.TokenResponse($"token{n}"));
        _clientId = "a\nb";
        _clientSecret = "c";
        var client = NewClient();
        await Assert.ThrowsAsync<IgdbCredentialsRejectedException>(() => client.QueryGamesAsync(Body, CancellationToken.None));

        _clientId = "a";
        _clientSecret = "b\nc";
        await client.QueryGamesAsync(Body, CancellationToken.None);

        Assert.Equal(2, _handler.TokenUrls.Count);
        Assert.Single(_handler.GameRequests);
    }

    [Theory]
    [InlineData("{\"access_token\":\"token1\",\"expires_in\":0}")]
    [InlineData("{\"access_token\":\"token1\",\"expires_in\":-5}")]
    [InlineData("{\"access_token\":\"token1\"}")]
    public async Task ATokenWithoutKnownExpiryIsKept(string tokenJson)
    {
        _handler.Token = (_, _) => Task.FromResult(IgdbFakeHandler.Json(tokenJson));
        var client = NewClient();

        await client.QueryGamesAsync(Body, CancellationToken.None);
        _now = _now.AddYears(10);
        await client.QueryGamesAsync(Body, CancellationToken.None);

        Assert.Single(_handler.TokenUrls);
    }

    [Fact]
    public async Task AHugeExpiryIsCappedAt365Days()
    {
        _handler.Token = (n, _) => Task.FromResult(IgdbFakeHandler.Json($"{{\"access_token\":\"token{n}\",\"expires_in\":{long.MaxValue}}}"));
        var client = NewClient();

        await client.QueryGamesAsync(Body, CancellationToken.None);
        _now = _now.AddDays(364);
        await client.QueryGamesAsync(Body, CancellationToken.None);
        Assert.Single(_handler.TokenUrls);

        _now = _now.AddDays(2);
        await client.QueryGamesAsync(Body, CancellationToken.None);
        Assert.Equal(2, _handler.TokenUrls.Count);
    }

    [Fact]
    public async Task ACallerCancelledWhileWaitingForTheTokenDoesNotSpoilIt()
    {
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _handler.Token = async (n, _) =>
        {
            await release.Task;
            return IgdbFakeHandler.TokenResponse($"token{n}");
        };
        var client = NewClient();
        using var cts = new CancellationTokenSource();

        var owner = client.QueryGamesAsync(Body, CancellationToken.None);
        var waiter = client.QueryGamesAsync(Body, cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);
        release.SetResult(true);
        await owner;

        Assert.Single(_handler.TokenUrls);
        Assert.Equal("Bearer token1", Assert.Single(_handler.GameRequests).Authorization);

        await client.QueryGamesAsync(Body, CancellationToken.None);
        Assert.Single(_handler.TokenUrls);
    }

    [Fact]
    public async Task ConcurrentQueriesWithRejectedCredentialsReportOnce()
    {
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _handler.Token = async (_, _) =>
        {
            await release.Task;
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        };
        var client = NewClient();

        var queries = new[] { client.QueryGamesAsync(Body, CancellationToken.None), client.QueryGamesAsync(Body, CancellationToken.None) };
        release.SetResult(true);
        var errors = new List<IgdbCredentialsRejectedException>();
        foreach (var query in queries)
        {
            errors.Add(await Assert.ThrowsAsync<IgdbCredentialsRejectedException>(() => query));
        }

        Assert.Single(_handler.TokenUrls);
        Assert.Single(errors, e => e.FirstReport);
    }

    [Fact]
    public async Task ARenewalRejectedWithForbiddenIsRemembered()
    {
        _handler.Token = (n, _) => n == 1 ? Task.FromResult(IgdbFakeHandler.TokenResponse("token1")) : Status(HttpStatusCode.Forbidden);
        _handler.Games = (_, _) => Status(HttpStatusCode.Unauthorized);
        var client = NewClient();

        var first = await Assert.ThrowsAsync<IgdbCredentialsRejectedException>(() => client.QueryGamesAsync(Body, CancellationToken.None));
        var second = await Assert.ThrowsAsync<IgdbCredentialsRejectedException>(() => client.QueryGamesAsync(Body, CancellationToken.None));

        Assert.True(first.FirstReport);
        Assert.False(second.FirstReport);
        Assert.Equal(2, _handler.TokenUrls.Count);
        Assert.Single(_handler.GameRequests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TokenServerAndNetworkFailuresAreNotRemembered(bool networkFailure)
    {
        _handler.Token = (n, _) => n > 1
            ? Task.FromResult(IgdbFakeHandler.TokenResponse("token2"))
            : networkFailure ? throw new HttpRequestException("network down") : Status(HttpStatusCode.InternalServerError);
        var client = NewClient();

        await Assert.ThrowsAsync<HttpRequestException>(() => client.QueryGamesAsync(Body, CancellationToken.None));
        await client.QueryGamesAsync(Body, CancellationToken.None);

        Assert.Equal(2, _handler.TokenUrls.Count);
        Assert.Single(_handler.GameRequests);
    }

    [Fact]
    public async Task AMissingAccessTokenThrows()
    {
        _handler.Token = (_, _) => Task.FromResult(IgdbFakeHandler.Json("{\"expires_in\":3600}"));

        await Assert.ThrowsAsync<HttpRequestException>(() => NewClient().QueryGamesAsync(Body, CancellationToken.None));

        Assert.Empty(_handler.GameRequests);
    }

    [Theory]
    [InlineData((HttpStatusCode)429)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task IgdbErrorStatusThrowsWithoutRetry(HttpStatusCode status)
    {
        _handler.Games = (_, _) => Status(status);

        await Assert.ThrowsAsync<HttpRequestException>(() => NewClient().QueryGamesAsync(Body, CancellationToken.None));

        Assert.Single(_handler.TokenUrls);
        Assert.Single(_handler.GameRequests);
    }

    [Fact]
    public async Task InvalidJsonThrows()
    {
        _handler.Games = (_, _) => Task.FromResult(IgdbFakeHandler.Json("<html>"));

        await Assert.ThrowsAnyAsync<Exception>(() => NewClient().QueryGamesAsync(Body, CancellationToken.None));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellingAbortsTheTokenAndTheIgdbRequest(bool duringTokenRequest)
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handlerSawCancel = false;
        async Task<HttpResponseMessage> Hang(CancellationToken token)
        {
            started.SetResult(true);
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException)
            {
                handlerSawCancel = true;
                throw;
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        }

        if (duringTokenRequest)
        {
            _handler.Token = (_, token) => Hang(token);
        }
        else
        {
            _handler.Games = (_, token) => Hang(token);
        }

        using var cts = new CancellationTokenSource();
        var query = NewClient().QueryGamesAsync(Body, cts.Token);
        await started.Task;
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => query);
        Assert.True(handlerSawCancel);
    }

    [Fact]
    public async Task ASlowResponseTimesOutWithTheTokenNotCancelled()
    {
        _handler.Games = async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        };
        var client = NewClient();
        client.Timeout = TimeSpan.FromMilliseconds(200);
        using var cts = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.QueryGamesAsync(Body, cts.Token));

        Assert.False(cts.IsCancellationRequested);
    }

    [Fact]
    public async Task TwoQueriesStartAtLeast250MsApart()
    {
        var client = NewClient();

        await Task.WhenAll(client.QueryGamesAsync(Body, CancellationToken.None), client.QueryGamesAsync(Body, CancellationToken.None));

        var starts = _handler.GameRequests.Select(r => r.Started).OrderBy(t => t).ToList();
        Assert.True(starts[1] - starts[0] >= TimeSpan.FromMilliseconds(250), $"{(starts[1] - starts[0]).TotalMilliseconds} ms");
    }

    [Theory]
    [InlineData("token403")]
    [InlineData("token500")]
    [InlineData("noAccessToken")]
    [InlineData("igdb500")]
    public async Task NoExceptionMessageContainsTheSecret(string failure)
    {
        _clientSecret = "s3cr3t-value";
        _handler.Token = (_, _) => failure switch
        {
            "token403" => Status(HttpStatusCode.Forbidden),
            "token500" => Status(HttpStatusCode.InternalServerError),
            "noAccessToken" => Task.FromResult(IgdbFakeHandler.Json("{}")),
            _ => Task.FromResult(IgdbFakeHandler.TokenResponse("token1")),
        };
        _handler.Games = (_, _) => Status(HttpStatusCode.InternalServerError);

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => NewClient().QueryGamesAsync(Body, CancellationToken.None));

        Assert.DoesNotContain("s3cr3t-value", ex.ToString());
    }
}

using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using ScreenshotUtilities.Models;
using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ScreenshotUtilities.Test;

public class ScreenshotProviderPluginTest
{
    public class TokenProvider() : GenericPlugin(null)
    {
        public CancellationToken Received;

        public override Guid Id { get; } = Guid.NewGuid();
        public bool SupportsAutomaticScreenshots => true;
        public bool SupportsScreenshotSearch => true;

        public Task<bool> CleanUpAsync(Game game, CancellationToken cancellationToken) => Receive(cancellationToken);
        public Task<bool> GetScreenshotsAsync(Game game, int daysSinceLastUpdate, bool forceUpdate, CancellationToken cancellationToken) => Receive(cancellationToken);
        public Task<bool> HandleGameStoppedAsync(Game game, CancellationToken cancellationToken) => Receive(cancellationToken);

        public string ReceivedIdentifier;

        public Task<bool> GetScreenshotsManualAsync(Game game, string gameIdentifier, CancellationToken cancellationToken)
        {
            ReceivedIdentifier = gameIdentifier;
            return Receive(cancellationToken);
        }

        private Task<bool> Receive(CancellationToken cancellationToken)
        {
            Received = cancellationToken;
            return Task.FromResult(true);
        }
    }

    public class LegacyProvider() : GenericPlugin(null)
    {
        public int Calls;

        public override Guid Id { get; } = Guid.NewGuid();
        public bool SupportsAutomaticScreenshots => true;
        public bool SupportsScreenshotSearch => true;

        public Task<bool> CleanUpAsync(Game game) => Call();
        public Task<bool> GetScreenshotsAsync(Game game, int daysSinceLastUpdate, bool forceUpdate) => Call();
        public Task<bool> HandleGameStoppedAsync(Game game) => Call();

        private Task<bool> Call()
        {
            Calls++;
            return Task.FromResult(true);
        }
    }

    public class ThrowingProvider() : GenericPlugin(null)
    {
        public override Guid Id { get; } = Guid.NewGuid();

        public bool SupportsScreenshotSearch => true;

        public Task<bool> CleanUpAsync(Game game, CancellationToken cancellationToken) => throw new InvalidOperationException("provider failed");
        public string GetScreenshotSearchResult(Game game, string searchTerm) => throw new InvalidOperationException("search failed");
    }

    public class ThrowingMetadataProvider() : GenericPlugin(null)
    {
        public override Guid Id { get; } = Guid.NewGuid();
        public string ProviderName => throw new InvalidOperationException("metadata failed");
    }

    public class EmptyProvider() : GenericPlugin(null)
    {
        public override Guid Id { get; } = Guid.NewGuid();
    }

    [Fact]
    public async Task ProviderWithTokenParameterReceivesTheToken()
    {
        var provider = new TokenProvider();
        var wrapper = new ScreenshotProviderPlugin(provider);
        using var cts = new CancellationTokenSource();
        var game = new Game("A");

        Assert.True(await wrapper.CleanUpAsync(game, cts.Token));
        Assert.Equal(cts.Token, provider.Received);
        provider.Received = default;

        Assert.True(await wrapper.GetScreenshotsAsync(game, 1, true, cts.Token));
        Assert.Equal(cts.Token, provider.Received);
        provider.Received = default;

        Assert.True(await wrapper.HandleGameStoppedAsync(game, cts.Token));
        Assert.Equal(cts.Token, provider.Received);
    }

    [Fact]
    public async Task ProviderWithLegacySignatureIsStillCalled()
    {
        var provider = new LegacyProvider();
        var wrapper = new ScreenshotProviderPlugin(provider);
        using var cts = new CancellationTokenSource();
        var game = new Game("A");

        Assert.True(await wrapper.CleanUpAsync(game, cts.Token));
        Assert.True(await wrapper.GetScreenshotsAsync(game, 1, true, cts.Token));
        Assert.True(await wrapper.HandleGameStoppedAsync(game, cts.Token));
        Assert.Equal(3, provider.Calls);
    }

    [Fact]
    public async Task ManualFetchPassesChosenIdentifierAndToken()
    {
        var provider = new TokenProvider();
        var wrapper = new ScreenshotProviderPlugin(provider);
        using var cts = new CancellationTokenSource();

        Assert.True(await wrapper.GetScreenshotsManualAsync(new Game("A"), "id-1", cts.Token));
        Assert.Equal("id-1", provider.ReceivedIdentifier);
        Assert.Equal(cts.Token, provider.Received);
    }

    [Fact]
    public async Task ManualFetchWithoutIdentifierDoesNotCallProvider()
    {
        var provider = new TokenProvider();
        var wrapper = new ScreenshotProviderPlugin(provider);

        Assert.False(await wrapper.GetScreenshotsManualAsync(new Game("A"), null, CancellationToken.None));
        Assert.Null(provider.ReceivedIdentifier);
    }

    [Fact]
    public async Task SynchronousProviderExceptionIsUnwrapped()
    {
        var wrapper = new ScreenshotProviderPlugin(new ThrowingProvider());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => wrapper.CleanUpAsync(new Game("A"), CancellationToken.None));
        Assert.Equal("provider failed", ex.Message);
    }

    [Fact]
    public void SearchProviderExceptionIsUnwrapped()
    {
        var wrapper = new ScreenshotProviderPlugin(new ThrowingProvider());

        var ex = Assert.Throws<InvalidOperationException>(() => wrapper.GetScreenshotSearchResult(new Game("A"), "term"));
        Assert.Equal("search failed", ex.Message);
    }

    [Fact]
    public void ProviderMetadataExceptionIsUnwrapped()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => new ScreenshotProviderPlugin(new ThrowingMetadataProvider()));
        Assert.Equal("metadata failed", ex.Message);
    }

    [Fact]
    public async Task ProviderWithoutCleanUpIsNotCalled()
    {
        var wrapper = new ScreenshotProviderPlugin(new EmptyProvider());

        Assert.False(await wrapper.CleanUpAsync(new Game("A"), CancellationToken.None));
    }
}

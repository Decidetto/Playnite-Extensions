using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ScreenshotUtilities.Test;

public class ScreenshotJobRunnerTest
{
    private static readonly Guid _gameA = Guid.NewGuid();
    private static readonly Guid _gameB = Guid.NewGuid();

    private static ScreenshotJobRunner OpenRunner(Guid gameId)
    {
        var runner = new ScreenshotJobRunner(() => false);
        runner.SetOpenGame(gameId);
        return runner;
    }

    private static TaskCompletionSource<bool> NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Fails the test instead of hanging when a signal never comes.
    private static async Task Within(Task task)
    {
        await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.True(task.IsCompleted, "Timed out waiting for the job runner.");
        await task;
    }

    [Fact]
    public async Task WaitingJobIsReplacedByNewerJob()
    {
        var runner = OpenRunner(_gameA);
        var order = new ConcurrentQueue<string>();
        var aStarted = NewSignal();
        var releaseA = NewSignal();
        var cDone = NewSignal();

        Assert.True(runner.EnqueueIfOpen(_gameA, async _ =>
        {
            order.Enqueue("A");
            aStarted.SetResult(true);
            await releaseA.Task;
        }));
        await Within(aStarted.Task);
        Assert.True(runner.EnqueueIfOpen(_gameA, _ =>
        {
            order.Enqueue("B");
            return Task.CompletedTask;
        }));
        Assert.True(runner.EnqueueIfOpen(_gameA, _ =>
        {
            order.Enqueue("C");
            cDone.SetResult(true);
            return Task.CompletedTask;
        }));
        releaseA.SetResult(true);
        await Within(cDone.Task);

        Assert.Equal(new[] { "A", "C" }, order.ToArray());
    }

    [Fact]
    public async Task RapidEnqueuesStartAtMostTwoJobsAndLastWins()
    {
        var runner = OpenRunner(_gameA);
        var started = new ConcurrentQueue<int>();
        var release = NewSignal();
        var lastDone = NewSignal();

        for (var i = 0; i < 10; i++)
        {
            var index = i;
            Assert.True(runner.EnqueueIfOpen(_gameA, async _ =>
            {
                started.Enqueue(index);
                await release.Task;
                if (index == 9)
                {
                    lastDone.SetResult(true);
                }
            }));
        }

        release.SetResult(true);
        await Within(lastDone.Task);

        var startedJobs = started.ToArray();
        Assert.True(startedJobs.Length <= 2, $"Started {startedJobs.Length} jobs.");
        Assert.Equal(9, startedJobs[startedJobs.Length - 1]);
    }

    [Fact]
    public async Task ThrowingJobDoesNotStopLaterJobs()
    {
        var runner = OpenRunner(_gameA);
        var failingStarted = NewSignal();
        var laterDone = NewSignal();

        Assert.True(runner.EnqueueIfOpen(_gameA, _ =>
        {
            failingStarted.SetResult(true);
            throw new InvalidOperationException("job failed");
        }));
        await Within(failingStarted.Task);
        Assert.True(runner.EnqueueIfOpen(_gameA, _ =>
        {
            laterDone.SetResult(true);
            return Task.CompletedTask;
        }));

        await Within(laterDone.Task);
    }

    [Theory]
    [InlineData(false)] // another single game selected
    [InlineData(true)] // nothing or several games selected
    public async Task SwitchingOpenGameCancelsRunningAndWaitingJobs(bool switchToEmpty)
    {
        var runner = OpenRunner(_gameA);
        var runningToken = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runningCancelled = NewSignal();
        var waitingRan = false;
        var nextDone = NewSignal();

        Assert.True(runner.EnqueueIfOpen(_gameA, async token =>
        {
            runningToken.SetResult(token);
            using (token.Register(() => runningCancelled.SetResult(true)))
            {
                await runningCancelled.Task;
            }

            token.ThrowIfCancellationRequested();
        }));
        await Within(runningToken.Task);
        Assert.True(runner.EnqueueIfOpen(_gameA, _ =>
        {
            waitingRan = true;
            return Task.CompletedTask;
        }));

        Assert.True(runner.SetOpenGame(switchToEmpty ? Guid.Empty : _gameB));

        await Within(runningCancelled.Task);
        Assert.True(runningToken.Task.Result.IsCancellationRequested);

        // A job for the next open game runs only after the queue has moved past the waiting job.
        runner.SetOpenGame(_gameB);
        Assert.True(runner.EnqueueIfOpen(_gameB, _ =>
        {
            nextDone.SetResult(true);
            return Task.CompletedTask;
        }));
        await Within(nextDone.Task);

        Assert.False(waitingRan);
    }

    [Fact]
    public async Task IsOpenIsFalseAfterSwitch()
    {
        var runner = OpenRunner(_gameA);
        var jobToken = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(runner.EnqueueIfOpen(_gameA, token =>
        {
            jobToken.SetResult(token);
            return Task.CompletedTask;
        }));
        await Within(jobToken.Task);
        var sessionToken = jobToken.Task.Result;

        Assert.True(runner.IsOpen(_gameA, sessionToken));
        runner.SetOpenGame(_gameB);

        Assert.False(runner.IsOpen(_gameA, sessionToken));
        Assert.False(runner.IsOpen(_gameB, sessionToken));
    }

    [Fact]
    public void EnqueueIfOpenRejectsGamesThatAreNotOpen()
    {
        var runner = OpenRunner(_gameA);

        Assert.False(runner.EnqueueIfOpen(_gameB, _ => Task.CompletedTask));
        Assert.False(runner.EnqueueIfOpen(Guid.Empty, _ => Task.CompletedTask));
        runner.SetOpenGame(Guid.Empty);
        Assert.False(runner.EnqueueIfOpen(Guid.Empty, _ => Task.CompletedTask));
    }

    [Fact]
    public async Task ThrowingCancelCallbackDoesNotFailTheSwitch()
    {
        var runner = OpenRunner(_gameA);
        var registered = NewSignal();
        var release = NewSignal();
        var nextDone = NewSignal();

        Assert.True(runner.EnqueueIfOpen(_gameA, async token =>
        {
            using (token.Register(() => throw new InvalidOperationException("callback failed")))
            {
                registered.SetResult(true);
                await release.Task;
            }
        }));
        await Within(registered.Task);

        Assert.True(runner.SetOpenGame(_gameB));
        release.SetResult(true);

        Assert.Equal(_gameB, runner.OpenGameId);
        Assert.True(runner.EnqueueIfOpen(_gameB, _ =>
        {
            nextDone.SetResult(true);
            return Task.CompletedTask;
        }));
        await Within(nextDone.Task);
    }

    [Fact]
    public async Task ThrowingLogDoesNotStopLaterJobs()
    {
        var runner = new ScreenshotJobRunner(() => throw new InvalidOperationException("settings gone"));
        runner.SetOpenGame(_gameA);
        var started = NewSignal();
        var nextDone = NewSignal();

        // Cancelled job: its debug log reads the throwing flag.
        Assert.True(runner.EnqueueIfOpen(_gameA, async token =>
        {
            started.SetResult(true);
            await Task.Delay(Timeout.Infinite, token);
        }));
        await Within(started.Task);
        runner.SetOpenGame(_gameB);

        Assert.True(runner.EnqueueIfOpen(_gameB, _ =>
        {
            nextDone.SetResult(true);
            return Task.CompletedTask;
        }));
        await Within(nextDone.Task);
    }

    [Fact]
    public void SelectingSameGameAgainKeepsSession()
    {
        var runner = OpenRunner(_gameA);

        Assert.False(runner.SetOpenGame(_gameA));
        Assert.Equal(_gameA, runner.OpenGameId);
    }
}

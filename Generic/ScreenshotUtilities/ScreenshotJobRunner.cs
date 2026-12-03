using KNARZhelper;
using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace ScreenshotUtilities
{
    /// <summary>
    /// Runs the jobs of the open game one at a time. A newer job replaces the waiting one, and
    /// switching the open game cancels the running and the waiting job of the old game.
    /// </summary>
    internal sealed class ScreenshotJobRunner
    {
        private readonly Func<bool> _isDebug;
        private readonly Channel<(Guid GameId, Func<CancellationToken, Task> Work, CancellationToken Token)> _jobs =
            Channel.CreateBounded<(Guid, Func<CancellationToken, Task>, CancellationToken)>(new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true
            });
        private readonly object _lock = new object();
        private Guid _openGameId = Guid.Empty;
        private CancellationTokenSource _session = new CancellationTokenSource();

        /// <param name="isDebug">Read per log call, so a settings change applies at once.</param>
        public ScreenshotJobRunner(Func<bool> isDebug)
        {
            _isDebug = isDebug;
            _ = Task.Run(ConsumeAsync);
        }

        public Guid OpenGameId
        {
            get
            {
                lock (_lock)
                {
                    return _openGameId;
                }
            }
        }

        /// <summary>
        /// Makes the game open. If it changed, the old session's jobs are cancelled.
        /// </summary>
        /// <param name="id">The open game, or <see cref="Guid.Empty"/> for no or several selected games.</param>
        /// <returns>True if the open game changed.</returns>
        public bool SetOpenGame(Guid id)
        {
            CancellationTokenSource oldSession;

            lock (_lock)
            {
                if (id == _openGameId)
                {
                    return false;
                }

                oldSession = _session;
                // Not disposed: a dispose would race with token registrations still in flight.
                _session = new CancellationTokenSource();
                _openGameId = id;
            }

            // Outside the lock, because Cancel runs the registered callbacks synchronously.
            try
            {
                oldSession.Cancel();
            }
            catch (Exception ex)
            {
                SafeLog(() => Log.Error(ex, "Cancelling the screenshot jobs of the previous game failed"));
            }

            return true;
        }

        /// <summary>
        /// Queues the job with the open session's token, replacing any waiting job.
        /// </summary>
        /// <returns>False if the game isn't open.</returns>
        public bool EnqueueIfOpen(Guid gameId, Func<CancellationToken, Task> work)
        {
            lock (_lock)
            {
                return gameId != Guid.Empty && gameId == _openGameId && _jobs.Writer.TryWrite((gameId, work, _session.Token));
            }
        }

        public bool IsOpen(Guid gameId, CancellationToken token)
        {
            lock (_lock)
            {
                return gameId != Guid.Empty && gameId == _openGameId && !token.IsCancellationRequested;
            }
        }

        private async Task ConsumeAsync()
        {
            var reader = _jobs.Reader;

            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (reader.TryRead(out var job))
                {
                    if (job.Token.IsCancellationRequested)
                    {
                        continue;
                    }

                    try
                    {
                        await job.Work(job.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (job.Token.IsCancellationRequested)
                    {
                        SafeLog(() => Log.Debug(_isDebug(), $"Screenshot job cancelled for game {job.GameId}"));
                    }
                    catch (Exception ex)
                    {
                        SafeLog(() => Log.Error(ex, $"Screenshot job failed for game {job.GameId}"));
                    }
                }
            }
        }

        // Logging runs outside code (the debug flag, the logger); a throw there must never end the loop or fail a switch.
        private static void SafeLog(Action log)
        {
            try
            {
                log();
            }
            catch (Exception)
            {
                // Nothing left to report to.
            }
        }
    }
}

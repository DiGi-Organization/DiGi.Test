using DiGi.WebAPI.Interfaces;
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    /// <summary>
    /// The source of <c>users.sessions_valid_from</c> of the facts: the values a fact sets, held in memory, in the place of the user database. It can also fail to read, the way the production seam does when the database does not answer.
    /// </summary>
    public sealed class TestSessionsValidFromProvider : ISessionsValidFromProvider
    {
        private readonly ConcurrentDictionary<string, DateTimeOffset> dateTimeOffsets = new(StringComparer.Ordinal);

        private int count;

        /// <summary>
        /// Gets or sets the number of reads that succeed before every further one fails, or null when none fails.
        /// </summary>
        public int? ReadsBeforeFailure { get; set; }

        /// <summary>
        /// Gets or sets what is called with the e-mail while a value is read, such as a forget, so the next check reads again.
        /// </summary>
        public Action<string>? Reading { get; set; }

        /// <summary>
        /// Lets the given number of reads succeed from now on and fails every further one.
        /// </summary>
        /// <param name="readsBeforeFailure">The number of reads that succeed.</param>
        public void ResetReads(int readsBeforeFailure)
        {
            Interlocked.Exchange(ref count, 0);
            ReadsBeforeFailure = readsBeforeFailure;
        }

        /// <summary>
        /// Ends every session of an account that is older than the given time.
        /// </summary>
        /// <param name="email">The account.</param>
        /// <param name="dateTimeOffset">The time from which its sessions are valid.</param>
        public void Set(string email, DateTimeOffset dateTimeOffset)
        {
            dateTimeOffsets[email] = dateTimeOffset;
        }

        /// <inheritdoc/>
        public Task<DateTimeOffset?> SessionsValidFromAsync(string email, CancellationToken cancellationToken = default)
        {
            Reading?.Invoke(email);

            if (ReadsBeforeFailure is int readsBeforeFailure && Interlocked.Increment(ref count) > readsBeforeFailure)
            {
                throw new InvalidOperationException("The user database does not answer.");
            }

            return Task.FromResult<DateTimeOffset?>(dateTimeOffsets.TryGetValue(email, out DateTimeOffset dateTimeOffset) ? dateTimeOffset : null);
        }
    }
}

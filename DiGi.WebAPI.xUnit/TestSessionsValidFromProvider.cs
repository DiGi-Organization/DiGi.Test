using DiGi.WebAPI.Interfaces;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.WebAPI.xUnit
{
    /// <summary>
    /// A source of <c>users.sessions_valid_from</c> held in memory, which records every read and can fail or be held.
    /// </summary>
    public sealed class TestSessionsValidFromProvider : ISessionsValidFromProvider
    {
        /// <summary>
        /// Gets the accounts the provider was asked about, one entry for every read.
        /// </summary>
        public List<string> Emails { get; } = [];

        /// <summary>
        /// Gets or sets what every read throws, or null when reads succeed.
        /// </summary>
        public Exception? Exception { get; set; }

        /// <summary>
        /// Gets or sets what a read waits for before it answers, or null when it answers at once. The value is taken before the wait, as by a statement already running in the database.
        /// </summary>
        public TaskCompletionSource? TaskCompletionSource { get; set; }

        /// <summary>
        /// Gets the value of each account; an account without one has no value.
        /// </summary>
        public Dictionary<string, DateTimeOffset?> SessionsValidFroms { get; } = new(StringComparer.Ordinal);

        /// <inheritdoc/>
        public async Task<DateTimeOffset?> SessionsValidFromAsync(string email, CancellationToken cancellationToken = default)
        {
            Emails.Add(email);
            cancellationToken.ThrowIfCancellationRequested();

            if (Exception is not null)
            {
                throw Exception;
            }

            SessionsValidFroms.TryGetValue(email, out DateTimeOffset? result);

            if (TaskCompletionSource is not null)
            {
                await TaskCompletionSource.Task;
            }

            return result;
        }
    }
}

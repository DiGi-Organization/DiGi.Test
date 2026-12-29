using DiGi.WebAPI.Classes;
using DiGi.WebAPI.Interfaces;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Builds a session store over <paramref name="sessionsValidFromProvider"/>, or over a provider that ends no session, which is what a fact about anything else than ended sessions needs: without a store every user token is refused.
        /// </summary>
        /// <param name="sessionsValidFromProvider">The source of the value, or null for one with no value.</param>
        /// <param name="timeProvider">The clock of the memory of the store, or null for the system clock.</param>
        /// <returns>The store.</returns>
        private static SessionValidityStore CreateSessionValidityStore(ISessionsValidFromProvider? sessionsValidFromProvider = null, TimeProvider? timeProvider = null)
        {
            return new SessionValidityStore(sessionsValidFromProvider ?? new SessionsValidFromProvider_Test(), timeProvider);
        }

        /// <summary>
        /// Stands for <c>users.sessions_valid_from</c> of every account: a value a fact can change, or a read that fails.
        /// </summary>
        private sealed class SessionsValidFromProvider_Test : ISessionsValidFromProvider
        {
            public bool IsUnavailable { get; set; }

            public DateTimeOffset? ValidFrom { get; set; }

            public Task<DateTimeOffset?> SessionsValidFromAsync(string email, CancellationToken cancellationToken = default)
            {
                if (IsUnavailable)
                {
                    throw new InvalidOperationException("The user database is not reachable.");
                }

                return Task.FromResult(ValidFrom);
            }
        }

        /// <summary>
        /// A clock a fact moves by hand, so the 60 s memory of the store is tested without waiting for it.
        /// </summary>
        private sealed class TimeProvider_Test : TimeProvider
        {
            private long timestamp;

            public override long TimestampFrequency => TimeSpan.TicksPerSecond;

            public override long GetTimestamp()
            {
                return timestamp;
            }

            public void Advance(TimeSpan timeSpan)
            {
                timestamp += timeSpan.Ticks;
            }
        }
    }
}

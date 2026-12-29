using DiGi.WebAPI.Classes;
using DiGi.WebAPI.Enums;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The e-mail of the account the session facts ask about.
        /// </summary>
        private const string SessionEmail = "session@example.com";

        /// <summary>
        /// The moment the sessions of the account became valid in the session facts.
        /// </summary>
        private static readonly DateTimeOffset sessionsValidFrom = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

        /// <summary>
        /// Tests <see cref="SessionValidityStore.SessionValidityAsync(string?, DateTimeOffset?, CancellationToken)"/> at the boundary: a token one second older has ended, one of exactly that time or later has not, and a fraction of a second in the stored value does not end a token of the same second.
        /// </summary>
        [Fact]
        public async Task SessionValidityStore_Boundary()
        {
            TestSessionsValidFromProvider testSessionsValidFromProvider = new();
            testSessionsValidFromProvider.SessionsValidFroms[SessionEmail] = sessionsValidFrom;

            SessionValidityStore sessionValidityStore = new(testSessionsValidFromProvider, new TestTimeProvider());

            Assert.Equal(SessionValidity.Ended, await sessionValidityStore.SessionValidityAsync(SessionEmail, sessionsValidFrom.AddSeconds(-1)));
            Assert.Equal(SessionValidity.Valid, await sessionValidityStore.SessionValidityAsync(SessionEmail, sessionsValidFrom));
            Assert.Equal(SessionValidity.Valid, await sessionValidityStore.SessionValidityAsync(SessionEmail, sessionsValidFrom.AddSeconds(1)));

            // The database keeps microseconds and a token whole seconds: the token issued right after the change passes.
            testSessionsValidFromProvider.SessionsValidFroms[SessionEmail] = sessionsValidFrom.AddMilliseconds(700);
            sessionValidityStore.Forget(SessionEmail);

            Assert.Equal(SessionValidity.Valid, await sessionValidityStore.SessionValidityAsync(SessionEmail, sessionsValidFrom));
            Assert.Equal(SessionValidity.Ended, await sessionValidityStore.SessionValidityAsync(SessionEmail, sessionsValidFrom.AddSeconds(-1)));
        }

        /// <summary>
        /// Tests that a value is read again only once it is older than <see cref="Constants.Session.ValidFromMemorySeconds"/>, and is then applied.
        /// </summary>
        [Fact]
        public async Task SessionValidityStore_Memory()
        {
            TestSessionsValidFromProvider testSessionsValidFromProvider = new();
            TestTimeProvider testTimeProvider = new();
            SessionValidityStore sessionValidityStore = new(testSessionsValidFromProvider, testTimeProvider);

            DateTimeOffset issuedAt = sessionsValidFrom.AddSeconds(-1);

            Assert.Equal(SessionValidity.Valid, await sessionValidityStore.SessionValidityAsync(SessionEmail, issuedAt));

            testSessionsValidFromProvider.SessionsValidFroms[SessionEmail] = sessionsValidFrom;

            testTimeProvider.Advance(TimeSpan.FromSeconds(59));
            Assert.Equal(SessionValidity.Valid, await sessionValidityStore.SessionValidityAsync(SessionEmail, issuedAt));

            testTimeProvider.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(SessionValidity.Valid, await sessionValidityStore.SessionValidityAsync(SessionEmail, issuedAt));
            Assert.Single(testSessionsValidFromProvider.Emails);

            testTimeProvider.Advance(TimeSpan.FromTicks(1));
            Assert.Equal(SessionValidity.Ended, await sessionValidityStore.SessionValidityAsync(SessionEmail, issuedAt));
            Assert.Equal(SessionValidity.Ended, await sessionValidityStore.SessionValidityAsync(SessionEmail, issuedAt));
            Assert.Equal(2, testSessionsValidFromProvider.Emails.Count);
        }

        /// <summary>
        /// Tests that the value of one account is never used for another, the e-mail being matched as the database matches it.
        /// </summary>
        [Fact]
        public async Task SessionValidityStore_Accounts()
        {
            TestSessionsValidFromProvider testSessionsValidFromProvider = new();
            testSessionsValidFromProvider.SessionsValidFroms[SessionEmail] = sessionsValidFrom;

            SessionValidityStore sessionValidityStore = new(testSessionsValidFromProvider, new TestTimeProvider());

            DateTimeOffset issuedAt = sessionsValidFrom.AddSeconds(-1);
            string email_Other = "other@example.com";
            string email_UpperCase = SessionEmail.ToUpperInvariant();

            Assert.Equal(SessionValidity.Ended, await sessionValidityStore.SessionValidityAsync(SessionEmail, issuedAt));
            Assert.Equal(SessionValidity.Valid, await sessionValidityStore.SessionValidityAsync(email_Other, issuedAt));
            Assert.Equal(SessionValidity.Valid, await sessionValidityStore.SessionValidityAsync(email_UpperCase, issuedAt));
            Assert.Equal(SessionValidity.Ended, await sessionValidityStore.SessionValidityAsync(SessionEmail, issuedAt));

            Assert.Equal([SessionEmail, email_Other, email_UpperCase], testSessionsValidFromProvider.Emails);
        }

        /// <summary>
        /// Tests that a restart forgets nothing: a new store reads the value again and still ends the older token.
        /// </summary>
        [Fact]
        public async Task SessionValidityStore_Restart()
        {
            TestSessionsValidFromProvider testSessionsValidFromProvider = new();
            testSessionsValidFromProvider.SessionsValidFroms[SessionEmail] = sessionsValidFrom;

            DateTimeOffset issuedAt = sessionsValidFrom.AddSeconds(-1);

            SessionValidityStore sessionValidityStore_Before = new(testSessionsValidFromProvider);
            Assert.Equal(SessionValidity.Ended, await sessionValidityStore_Before.SessionValidityAsync(SessionEmail, issuedAt));

            SessionValidityStore sessionValidityStore_After = new(testSessionsValidFromProvider);
            Assert.Equal(SessionValidity.Ended, await sessionValidityStore_After.SessionValidityAsync(SessionEmail, issuedAt));
            Assert.Equal(2, testSessionsValidFromProvider.Emails.Count);
        }

        /// <summary>
        /// Tests that an account without a value has no session ended, and that this answer is remembered like any other.
        /// </summary>
        [Fact]
        public async Task SessionValidityStore_NoValue()
        {
            TestSessionsValidFromProvider testSessionsValidFromProvider = new();
            SessionValidityStore sessionValidityStore = new(testSessionsValidFromProvider, new TestTimeProvider());

            Assert.Equal(SessionValidity.Valid, await sessionValidityStore.SessionValidityAsync(SessionEmail, DateTimeOffset.UnixEpoch));
            Assert.Equal(SessionValidity.Valid, await sessionValidityStore.SessionValidityAsync(SessionEmail, DateTimeOffset.UnixEpoch));
            Assert.Single(testSessionsValidFromProvider.Emails);
        }

        /// <summary>
        /// Tests a failing read: it answers <see cref="SessionValidity.Unavailable"/>, is not remembered, is not replaced by a value too old to be used, and a requested cancellation is rethrown.
        /// </summary>
        [Fact]
        public async Task SessionValidityStore_Failure()
        {
            TestSessionsValidFromProvider testSessionsValidFromProvider = new()
            {
                Exception = new InvalidOperationException("The database is unreachable.")
            };
            TestTimeProvider testTimeProvider = new();
            SessionValidityStore sessionValidityStore = new(testSessionsValidFromProvider, testTimeProvider);

            Assert.Equal(SessionValidity.Unavailable, await sessionValidityStore.SessionValidityAsync(SessionEmail, sessionsValidFrom));
            Assert.Equal(SessionValidity.Unavailable, await sessionValidityStore.SessionValidityAsync(SessionEmail, sessionsValidFrom));
            Assert.Equal(2, testSessionsValidFromProvider.Emails.Count);

            testSessionsValidFromProvider.Exception = null;
            Assert.Equal(SessionValidity.Valid, await sessionValidityStore.SessionValidityAsync(SessionEmail, sessionsValidFrom));

            testTimeProvider.Advance(TimeSpan.FromSeconds(Constants.Session.ValidFromMemorySeconds + 1));

            // A timeout cancels without the caller having asked for it: a failure like any other.
            testSessionsValidFromProvider.Exception = new OperationCanceledException();
            Assert.Equal(SessionValidity.Unavailable, await sessionValidityStore.SessionValidityAsync(SessionEmail, sessionsValidFrom));

            testSessionsValidFromProvider.Exception = null;
            using CancellationTokenSource cancellationTokenSource = new();
            cancellationTokenSource.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sessionValidityStore.SessionValidityAsync(SessionEmail, sessionsValidFrom, cancellationTokenSource.Token));
        }

        /// <summary>
        /// Tests that without a provider, an e-mail or a time nothing is judged, and nothing is read.
        /// </summary>
        [Fact]
        public async Task SessionValidityStore_UnusableInput()
        {
            TestSessionsValidFromProvider testSessionsValidFromProvider = new();
            SessionValidityStore sessionValidityStore = new(testSessionsValidFromProvider);

            Assert.Equal(SessionValidity.Undefined, await sessionValidityStore.SessionValidityAsync(null, sessionsValidFrom));
            Assert.Equal(SessionValidity.Undefined, await sessionValidityStore.SessionValidityAsync("  ", sessionsValidFrom));
            Assert.Equal(SessionValidity.Undefined, await sessionValidityStore.SessionValidityAsync(SessionEmail, null));
            Assert.Equal(SessionValidity.Undefined, await new SessionValidityStore(null).SessionValidityAsync(SessionEmail, sessionsValidFrom));
            Assert.Empty(testSessionsValidFromProvider.Emails);
        }

        /// <summary>
        /// Tests <see cref="SessionValidityStore.Forget(string?)"/>: the next check reads again, so a change made by this host is applied at once.
        /// </summary>
        [Fact]
        public async Task SessionValidityStore_Forget()
        {
            TestSessionsValidFromProvider testSessionsValidFromProvider = new();
            SessionValidityStore sessionValidityStore = new(testSessionsValidFromProvider, new TestTimeProvider());

            DateTimeOffset issuedAt = sessionsValidFrom.AddSeconds(-1);

            Assert.Equal(SessionValidity.Valid, await sessionValidityStore.SessionValidityAsync(SessionEmail, issuedAt));

            testSessionsValidFromProvider.SessionsValidFroms[SessionEmail] = sessionsValidFrom;
            Assert.Equal(SessionValidity.Valid, await sessionValidityStore.SessionValidityAsync(SessionEmail, issuedAt));

            sessionValidityStore.Forget(null);
            sessionValidityStore.Forget(SessionEmail);
            Assert.Equal(SessionValidity.Ended, await sessionValidityStore.SessionValidityAsync(SessionEmail, issuedAt));
            Assert.Equal(2, testSessionsValidFromProvider.Emails.Count);
        }

        /// <summary>
        /// Tests that a read still running when the account is forgotten, or when a later read has finished, does not bring the old value back. The clock stands still, so only the order of the reads tells them apart.
        /// </summary>
        [Fact]
        public async Task SessionValidityStore_ReadInFlight()
        {
            TestSessionsValidFromProvider testSessionsValidFromProvider = new();
            SessionValidityStore sessionValidityStore = new(testSessionsValidFromProvider, new TestTimeProvider());

            DateTimeOffset issuedAt = sessionsValidFrom.AddSeconds(-1);

            // Forgotten while the read runs.
            TaskCompletionSource taskCompletionSource = new();
            testSessionsValidFromProvider.TaskCompletionSource = taskCompletionSource;

            Task<SessionValidity> task = sessionValidityStore.SessionValidityAsync(SessionEmail, issuedAt);

            testSessionsValidFromProvider.SessionsValidFroms[SessionEmail] = sessionsValidFrom;
            testSessionsValidFromProvider.TaskCompletionSource = null;
            sessionValidityStore.Forget(SessionEmail);
            taskCompletionSource.SetResult();

            Assert.Equal(SessionValidity.Valid, await task);
            Assert.Equal(SessionValidity.Ended, await sessionValidityStore.SessionValidityAsync(SessionEmail, issuedAt));
            Assert.Equal(2, testSessionsValidFromProvider.Emails.Count);

            // Overtaken by a later read.
            string email = "overtaken@example.com";
            TaskCompletionSource taskCompletionSource_Overtaken = new();
            testSessionsValidFromProvider.TaskCompletionSource = taskCompletionSource_Overtaken;

            Task<SessionValidity> task_Overtaken = sessionValidityStore.SessionValidityAsync(email, issuedAt);

            testSessionsValidFromProvider.SessionsValidFroms[email] = sessionsValidFrom;
            testSessionsValidFromProvider.TaskCompletionSource = null;
            Assert.Equal(SessionValidity.Ended, await sessionValidityStore.SessionValidityAsync(email, issuedAt));

            taskCompletionSource_Overtaken.SetResult();
            Assert.Equal(SessionValidity.Valid, await task_Overtaken);
            Assert.Equal(SessionValidity.Ended, await sessionValidityStore.SessionValidityAsync(email, issuedAt));
            Assert.Equal(4, testSessionsValidFromProvider.Emails.Count);
        }

        /// <summary>
        /// Tests that entries too old to be used are dropped once the store grows past <see cref="SessionValidityStore.SweepThreshold"/>.
        /// </summary>
        [Fact]
        public async Task SessionValidityStore_Sweep()
        {
            TestTimeProvider testTimeProvider = new();
            SessionValidityStore sessionValidityStore = new(new TestSessionsValidFromProvider(), testTimeProvider);

            int count = SessionValidityStore.SweepThreshold + 10;
            for (int i = 0; i < count; i++)
            {
                await sessionValidityStore.SessionValidityAsync($"{i}@example.com", sessionsValidFrom);
            }

            Assert.Equal(count, sessionValidityStore.Count);

            testTimeProvider.Advance(TimeSpan.FromSeconds(Constants.Session.ValidFromMemorySeconds + 1));
            await sessionValidityStore.SessionValidityAsync(SessionEmail, sessionsValidFrom);

            Assert.Equal(1, sessionValidityStore.Count);
        }
    }
}

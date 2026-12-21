using DiGi.Node.WebAPI.Classes;
using System;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// A clock a fact moves by hand, so the windows of the in-memory counters can be tested without waiting.
        /// </summary>
        private sealed class TestTimeProvider : TimeProvider
        {
            public TestTimeProvider(DateTimeOffset utcNow)
            {
                UtcNow = utcNow;
            }

            public DateTimeOffset UtcNow { get; set; }

            public override DateTimeOffset GetUtcNow()
            {
                return UtcNow;
            }
        }

        /// <summary>
        /// Tests the pairing counters of 04 §8: ten starts of one address and one hundred of all addresses together in an hour, five failed uses of one code and then it is invalid, ten failed approvals of an account and then an hour of lockout with its Security event raised once, and a device code polled at most every five seconds. A window that has passed counts nothing.
        /// </summary>
        [Fact]
        public void NodePairingLimiter()
        {
            TestTimeProvider testTimeProvider = new(new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero));
            NodePairingLimiter nodePairingLimiter = new(null, testTimeProvider);

            // Ten starts of one address are within the limit, the eleventh is not, and the refusal is not the
            // server-wide limit.
            for (int i = 0; i < DiGi.Node.Constants.Limit.PairingStartsPerAddressPerHour; i++)
            {
                Assert.True(nodePairingLimiter.TryStartPairing("203.0.113.7", out bool serverLimitReached_False));
                Assert.False(serverLimitReached_False);
            }

            Assert.False(nodePairingLimiter.TryStartPairing("203.0.113.7", out bool serverLimitReached));
            Assert.False(serverLimitReached);

            // Another address still has its own budget.
            Assert.True(nodePairingLimiter.TryStartPairing("198.51.100.9", out _));

            // After the hour the address may start again.
            testTimeProvider.UtcNow = testTimeProvider.UtcNow.AddHours(1).AddSeconds(1);
            Assert.True(nodePairingLimiter.TryStartPairing("203.0.113.7", out _));

            // The budget of all addresses together is refused with its own answer, for the operator alarm. Every
            // start comes from an address of its own, so only the server-wide limit can refuse.
            NodePairingLimiter nodePairingLimiter_Server = new(null, testTimeProvider);
            for (int i = 0; i < DiGi.Node.Constants.Limit.PairingStartsAllAddressesPerHour; i++)
            {
                Assert.True(nodePairingLimiter_Server.TryStartPairing("addr-" + i, out _));
            }

            Assert.False(nodePairingLimiter_Server.TryStartPairing("addr-last", out bool serverLimitReached_Yes));
            Assert.True(serverLimitReached_Yes);

            // Refused starts are counted nowhere: one address that keeps trying does not use up the budget of all.
            NodePairingLimiter nodePairingLimiter_Flood = new(null, testTimeProvider);
            for (int i = 0; i < DiGi.Node.Constants.Limit.PairingStartsAllAddressesPerHour * 2; i++)
            {
                nodePairingLimiter_Flood.TryStartPairing("203.0.113.7", out _);
            }

            Assert.True(nodePairingLimiter_Flood.TryStartPairing("198.51.100.9", out bool serverLimitReached_Flood));
            Assert.False(serverLimitReached_Flood);

            // Approvals running at the same time take their attempts first, so no more than the limit of them run.
            NodePairingLimiter nodePairingLimiter_Reserve = new(null, testTimeProvider);
            for (int i = 0; i < DiGi.Node.Constants.Limit.PairingApprovalsPerAccountPerHour; i++)
            {
                Assert.Null(nodePairingLimiter_Reserve.ReserveApproval(7));
            }

            Assert.NotNull(nodePairingLimiter_Reserve.ReserveApproval(7));
            nodePairingLimiter_Reserve.ReleaseApproval(7);
            Assert.Null(nodePairingLimiter_Reserve.ReserveApproval(7));

            // A device code polled sooner than every five seconds is asked to slow down.
            NodePairingLimiter nodePairingLimiter_Poll = new(null, testTimeProvider);
            Assert.Null(nodePairingLimiter_Poll.RecordPoll("hash-1"));
            Assert.NotNull(nodePairingLimiter_Poll.RecordPoll("hash-1"));
            testTimeProvider.UtcNow = testTimeProvider.UtcNow.AddSeconds(5);
            Assert.Null(nodePairingLimiter_Poll.RecordPoll("hash-1"));

            // Five failed uses of one code make it invalid; a code of its own is not touched.
            NodePairingLimiter nodePairingLimiter_Code = new(null, testTimeProvider);
            for (int i = 0; i < DiGi.Node.Constants.Limit.PairingCodeFailures - 1; i++)
            {
                Assert.False(nodePairingLimiter_Code.RecordCodeFailure("K7Q4MZ23"));
                Assert.False(nodePairingLimiter_Code.IsCodeInvalid("K7Q4MZ23"));
            }

            Assert.True(nodePairingLimiter_Code.RecordCodeFailure("K7Q4MZ23"));
            Assert.True(nodePairingLimiter_Code.IsCodeInvalid("K7Q4MZ23"));
            Assert.False(nodePairingLimiter_Code.IsCodeInvalid("W8N5RT99"));

            // Ten failed approvals of an account lock it out for an hour, the Security event is raised once, and
            // the lockout ends when its hour has passed.
            NodePairingLimiter nodePairingLimiter_Approval = new(null, testTimeProvider);
            for (int i = 0; i < DiGi.Node.Constants.Limit.PairingApprovalsPerAccountPerHour - 1; i++)
            {
                Assert.False(nodePairingLimiter_Approval.RecordApprovalFailure(7));
                Assert.Null(nodePairingLimiter_Approval.ApprovalLockout(7));
            }

            Assert.True(nodePairingLimiter_Approval.RecordApprovalFailure(7));
            Assert.NotNull(nodePairingLimiter_Approval.ApprovalLockout(7));
            Assert.False(nodePairingLimiter_Approval.RecordApprovalFailure(7));

            testTimeProvider.UtcNow = testTimeProvider.UtcNow.Add(DiGi.Node.Constants.Duration.PairingApprovalLockout).AddSeconds(1);
            Assert.Null(nodePairingLimiter_Approval.ApprovalLockout(7));
        }

        /// <summary>
        /// Tests the session counters of 04 §2.5: thirty challenges of one address per minute, ten sessions of one machine per minute and sixty per hour, and an event for the owners after ten failed signatures of one machine - without ever locking the machine itself.
        /// </summary>
        [Fact]
        public void NodeSessionLimiter()
        {
            TestTimeProvider testTimeProvider = new(new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero));
            NodeSessionLimiter nodeSessionLimiter = new(null, testTimeProvider);
            Guid nodeId = new("6f9619ff-8b86-4d01-b42d-00cf4fc964ff");

            // Thirty challenges of one address per minute.
            for (int i = 0; i < DiGi.Node.Constants.Limit.SessionChallengesPerAddressPerMinute; i++)
            {
                Assert.Null(nodeSessionLimiter.RecordChallenge("203.0.113.7"));
            }

            Assert.NotNull(nodeSessionLimiter.RecordChallenge("203.0.113.7"));
            Assert.Null(nodeSessionLimiter.RecordChallenge("198.51.100.9"));
            testTimeProvider.UtcNow = testTimeProvider.UtcNow.AddMinutes(1).AddSeconds(1);
            Assert.Null(nodeSessionLimiter.RecordChallenge("203.0.113.7"));

            // Ten sessions per machine per minute, sixty per hour: only a created session counts. Ten go in each of
            // six minutes, which is sixty within the hour.
            for (int minute = 0; minute < DiGi.Node.Constants.Limit.SessionTokensPerNodePerHour / DiGi.Node.Constants.Limit.SessionTokensPerNodePerMinute; minute++)
            {
                for (int i = 0; i < DiGi.Node.Constants.Limit.SessionTokensPerNodePerMinute; i++)
                {
                    Assert.Null(nodeSessionLimiter.RecordSession(nodeId));
                }

                Assert.NotNull(nodeSessionLimiter.RecordSession(nodeId));
                testTimeProvider.UtcNow = testTimeProvider.UtcNow.AddMinutes(1).AddSeconds(1);
            }

            // The hour is full: the machine waits, and its hour starts again when the oldest sessions have passed.
            Assert.NotNull(nodeSessionLimiter.RecordSession(nodeId));
            testTimeProvider.UtcNow = testTimeProvider.UtcNow.AddHours(1);
            Assert.Null(nodeSessionLimiter.RecordSession(nodeId));

            // Ten failed signatures raise one event, at the threshold and not again before the next one.
            for (int i = 0; i < DiGi.Node.Constants.Limit.SessionSignatureFailuresBeforeEvent - 1; i++)
            {
                Assert.False(nodeSessionLimiter.RecordSignatureFailure(nodeId));
            }

            Assert.True(nodeSessionLimiter.RecordSignatureFailure(nodeId));
            Assert.False(nodeSessionLimiter.RecordSignatureFailure(nodeId));
        }

        /// <summary>
        /// Tests the challenge store of 04 §2.5: several challenges may be outstanding for one machine, a challenge works once and is gone whatever the caller makes of it, an unknown one answers nothing, and one past its minute is refused.
        /// </summary>
        [Fact]
        public void NodeSessionChallengeStore()
        {
            TestTimeProvider testTimeProvider = new(new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero));
            NodeSessionChallengeStore nodeSessionChallengeStore = new(testTimeProvider);
            Guid nodeId = new("6f9619ff-8b86-4d01-b42d-00cf4fc964ff");

            string? challenge_First = nodeSessionChallengeStore.Create(nodeId);
            string? challenge_Second = nodeSessionChallengeStore.Create(nodeId);
            Assert.False(string.IsNullOrWhiteSpace(challenge_First));
            Assert.False(string.IsNullOrWhiteSpace(challenge_Second));
            Assert.NotEqual(challenge_First, challenge_Second);

            Assert.Null(nodeSessionChallengeStore.Create(Guid.Empty));

            // A challenge is removed at its first use, whether the signature that came with it was valid or not.
            Assert.Equal(nodeId, nodeSessionChallengeStore.Take(challenge_First));
            Assert.Null(nodeSessionChallengeStore.Take(challenge_First));

            // The other one is still outstanding, and an unknown one answers nothing.
            Assert.Equal(nodeId, nodeSessionChallengeStore.Take(challenge_Second));
            Assert.Null(nodeSessionChallengeStore.Take("not-a-challenge"));
            Assert.Null(nodeSessionChallengeStore.Take(null));

            // A challenge past its minute is refused and gone.
            string? challenge_Expired = nodeSessionChallengeStore.Create(nodeId);
            testTimeProvider.UtcNow = testTimeProvider.UtcNow.Add(DiGi.Node.Constants.Duration.SessionChallenge).AddSeconds(1);
            Assert.Null(nodeSessionChallengeStore.Take(challenge_Expired));
        }
    }
}

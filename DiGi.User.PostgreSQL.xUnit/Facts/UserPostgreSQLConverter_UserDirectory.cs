using DiGi.PostgreSQL;
using DiGi.PostgreSQL.Classes;
using DiGi.User.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.User.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that the user-directory reads answer null rather than throwing when there is no connection data: the instance reads for an e-mail and for identifiers, and the static connection-taking reads, all answer null instead of claiming that an account is missing.
        /// <para>Needs no database: the reads never reach a server.</para>
        /// <para>Fast test: runs when DIGI_TEST_MAX_DURATION is Fast (the default), Medium or Long.</para>
        /// </summary>
        [Fact]
        public async Task UserPostgreSQLConverter_UserDirectory_NoConnection()
        {
            UserPostgreSQLConverter userPostgreSQLConverter = new(null);

            Assert.Null(await userPostgreSQLConverter.GetUserIdByEmailAsync("a@example.com"));
            Assert.Null(await userPostgreSQLConverter.GetExistingUserIdsAsync([1]));
            Assert.Null(await userPostgreSQLConverter.GetExistingUserIdsAsync(null));

            Assert.Null(await UserPostgreSQLConverter.GetUserIdByEmailAsync(null, "a@example.com"));
            Assert.Null(await UserPostgreSQLConverter.GetExistingUserIdsAsync(null, [1]));
        }

        /// <summary>
        /// Tests the user-directory reads against a throwaway database: with the database created but the users table missing both reads answer null and stay null when repeated, because a read never creates the table; once the table exists the identifier read finds every inserted account and the batched existence read answers an empty list rather than null before any insert, exactly the known identifiers among unknown ones however the batch size splits them, an empty list for unknown or empty input but null for a batch size that is not positive, and a cancelled token throws from both reads.
        /// <para>Runs against a throwaway database name that is dropped either side of the run.</para>
        /// <para>Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test (0.5 s): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserPostgreSQLConverter_UserDirectory()
        {
            const string database = "user_xunit_userdirectory";
            const string email_1 = "xunit.userdirectory.1@example.com";
            const string email_2 = "xunit.userdirectory.2@example.com";
            const string email_3 = "xunit.userdirectory.3@example.com";
            const string email_4 = "xunit.userdirectory.4@example.com";
            const string email_5 = "xunit.userdirectory.5@example.com";
            const string email_Nobody = "xunit.nobody@example.com";

            UserPostgreSQLConverter? userPostgreSQLConverter_Configured = Create.UserPostgreSQLConverterManager()?.GetPostgreSQLConverter<UserPostgreSQLConverter>();
            if (userPostgreSQLConverter_Configured?.ConnectionData is null)
            {
                return;
            }

            ConnectionData connectionData = new(userPostgreSQLConverter_Configured.ConnectionData, database);
            UserPostgreSQLConverter userPostgreSQLConverter = new(connectionData);

            try
            {
                await connectionData.RemoveDatabaseAsync(database, string.Empty);
            }
            catch (NpgsqlException)
            {
                return;
            }

            try
            {
                // A database without the users table: both reads answer null, and they keep answering null when
                // repeated, because a read never creates the table.
                Assert.True(await userPostgreSQLConverter.CreateDatabaseAsync());

                Assert.Null(await userPostgreSQLConverter.GetUserIdByEmailAsync(email_1));
                Assert.Null(await userPostgreSQLConverter.GetExistingUserIdsAsync([1]));

                Assert.Null(await userPostgreSQLConverter.GetUserIdByEmailAsync(email_1));
                Assert.Null(await userPostgreSQLConverter.GetExistingUserIdsAsync([1]));

                // The table exists but holds no account: the existence read answers an empty list, a read result,
                // not null.
                Assert.True(await userPostgreSQLConverter.CreateTableAsync());

                List<int>? existingUserIds_Empty = await userPostgreSQLConverter.GetExistingUserIdsAsync([1, 2]);
                Assert.NotNull(existingUserIds_Empty);
                Assert.Empty(existingUserIds_Empty);

                // Every inserted account is found by its e-mail; the identifier read back finds the same account.
                Assert.Equal(5, (await userPostgreSQLConverter.InsertAsync([new User.Classes.User(email_1), new User.Classes.User(email_2), new User.Classes.User(email_3), new User.Classes.User(email_4), new User.Classes.User(email_5)])).Count);

                List<int> userIds = [];
                foreach (string email in new[] { email_1, email_2, email_3, email_4, email_5 })
                {
                    int? userId = await userPostgreSQLConverter.GetUserIdByEmailAsync(email);
                    Assert.NotNull(userId);
                    userIds.Add(userId.Value);
                }

                User.Classes.User? user = await userPostgreSQLConverter.GetUserByIdAsync(userIds[0]);
                Assert.NotNull(user);
                Assert.Equal(email_1, user.Email);

                // An unknown e-mail and blank e-mails answer null: no account, not a failed read.
                Assert.Null(await userPostgreSQLConverter.GetUserIdByEmailAsync(email_Nobody));
                Assert.Null(await userPostgreSQLConverter.GetUserIdByEmailAsync(null));
                Assert.Null(await userPostgreSQLConverter.GetUserIdByEmailAsync("   "));

                // Two known identifiers among two unknown ones: exactly the known ones come back, however the
                // batch size splits the input.
                int maxUserId = userIds.Max();
                List<int>? existingUserIds_Known = await userPostgreSQLConverter.GetExistingUserIdsAsync([userIds[0], userIds[1], maxUserId + 1000, maxUserId + 2000], batchSize: 2);
                Assert.NotNull(existingUserIds_Known);
                Assert.Equal(userIds.Take(2).OrderBy(userId => userId), existingUserIds_Known.OrderBy(userId => userId));

                // All five identifiers plus a repeat of the first, read two at a time: every identifier exactly
                // once, duplicates read once.
                List<int>? existingUserIds_All = await userPostgreSQLConverter.GetExistingUserIdsAsync([.. userIds, userIds[0]], batchSize: 2);
                Assert.NotNull(existingUserIds_All);
                Assert.Equal(userIds.OrderBy(userId => userId), existingUserIds_All.OrderBy(userId => userId));

                // Only unknown identifiers answer an empty list, and so does an empty input; a batch size that is
                // not positive makes the read impossible and answers null.
                List<int>? existingUserIds_Unknown = await userPostgreSQLConverter.GetExistingUserIdsAsync([maxUserId + 1000, maxUserId + 2000]);
                Assert.NotNull(existingUserIds_Unknown);
                Assert.Empty(existingUserIds_Unknown);

                List<int>? existingUserIds_NoInput = await userPostgreSQLConverter.GetExistingUserIdsAsync([]);
                Assert.NotNull(existingUserIds_NoInput);
                Assert.Empty(existingUserIds_NoInput);

                Assert.Null(await userPostgreSQLConverter.GetExistingUserIdsAsync(userIds, batchSize: 0));

                // A token that is already cancelled: both reads throw rather than answer a value.
                using CancellationTokenSource cancellationTokenSource = new();
                cancellationTokenSource.Cancel();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => userPostgreSQLConverter.GetUserIdByEmailAsync(email_1, cancellationToken: cancellationTokenSource.Token));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => userPostgreSQLConverter.GetExistingUserIdsAsync(userIds, cancellationToken: cancellationTokenSource.Token));
            }
            finally
            {
                await connectionData.RemoveDatabaseAsync(database, string.Empty);
            }
        }
    }
}
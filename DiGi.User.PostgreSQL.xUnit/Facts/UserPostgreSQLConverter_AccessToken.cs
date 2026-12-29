using DiGi.PostgreSQL;
using DiGi.PostgreSQL.Classes;
using DiGi.User.Classes;
using DiGi.User.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DiGi.User.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the personal access token storage of <see cref="UserPostgreSQLConverter"/>: a stored token resolves to its owner for its own scope only; it is listed without its hash; the active-token limit refuses one more; a token of an unknown user is not stored; another user cannot revoke it; once revoked it neither resolves nor is listed; an expired token neither resolves nor is listed; and deleting the user deletes their tokens.
        /// <para>Runs against a throwaway database name that is dropped either side of the run, so nothing it does can reach the real one. Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserPostgreSQLConverter_AccessToken()
        {
            const string database = "user_xunit_accesstoken";
            const string email = "xunit.accesstoken@example.com";
            const string email_Other = "xunit.accesstoken.other@example.com";
            const string scope = "gis.ortoarea.read";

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
                Assert.True(await userPostgreSQLConverter.CreateTableAsync());
                Assert.Equal(2, (await userPostgreSQLConverter.InsertAsync([new User.Classes.User(email), new User.Classes.User(email_Other)])).Count);

                DateTimeOffset now = DateTimeOffset.UtcNow;

                UserAccessToken userAccessToken = new(Guid.NewGuid(), "Claude", scope, now, now.AddDays(30), null);
                Assert.True(await userPostgreSQLConverter.InsertUserAccessTokenAsync(email, userAccessToken, "hash-1", 2));

                Assert.Equal(email, await userPostgreSQLConverter.GetUserAccessTokenEmailAsync("hash-1", scope));
                Assert.Null(await userPostgreSQLConverter.GetUserAccessTokenEmailAsync("hash-1", "other.scope"));
                Assert.Null(await userPostgreSQLConverter.GetUserAccessTokenEmailAsync("hash-unknown", scope));

                List<UserAccessToken>? userAccessTokens = await userPostgreSQLConverter.GetUserAccessTokensAsync(email);
                Assert.NotNull(userAccessTokens);
                UserAccessToken userAccessToken_Read = Assert.Single(userAccessTokens);
                Assert.Equal(userAccessToken.Id, userAccessToken_Read.Id);
                Assert.Equal("Claude", userAccessToken_Read.Name);
                Assert.Equal(scope, userAccessToken_Read.Scope);
                Assert.Null(userAccessToken_Read.RevokedAt);
                Assert.True(Math.Abs((userAccessToken_Read.ExpiresAt - userAccessToken.ExpiresAt).TotalSeconds) < 1);

                // An expired token neither resolves nor counts towards the limit, nor is it listed.
                UserAccessToken userAccessToken_Expired = new(Guid.NewGuid(), "Old", scope, now.AddDays(-10), now.AddDays(-1), null);
                Assert.True(await userPostgreSQLConverter.InsertUserAccessTokenAsync(email, userAccessToken_Expired, "hash-expired", 2));
                Assert.Null(await userPostgreSQLConverter.GetUserAccessTokenEmailAsync("hash-expired", scope));
                Assert.Single((await userPostgreSQLConverter.GetUserAccessTokensAsync(email))!);

                // The limit: a second active token fits under 2, a third does not.
                Assert.True(await userPostgreSQLConverter.InsertUserAccessTokenAsync(email, new UserAccessToken(Guid.NewGuid(), "Second", scope, now, now.AddDays(30), null), "hash-2", 2));
                Assert.False(await userPostgreSQLConverter.InsertUserAccessTokenAsync(email, new UserAccessToken(Guid.NewGuid(), "Third", scope, now, now.AddDays(30), null), "hash-3", 2));

                // A token for a user that does not exist is never stored.
                Assert.False(await userPostgreSQLConverter.InsertUserAccessTokenAsync("xunit.nobody@example.com", new UserAccessToken(Guid.NewGuid(), "Nobody", scope, now, now.AddDays(30), null), "hash-nobody", 2));

                // Another user cannot revoke it; its owner can, once.
                Assert.False(await userPostgreSQLConverter.RevokeUserAccessTokenAsync(email_Other, userAccessToken.Id));
                Assert.Equal(email, await userPostgreSQLConverter.GetUserAccessTokenEmailAsync("hash-1", scope));
                Assert.True(await userPostgreSQLConverter.RevokeUserAccessTokenAsync(email, userAccessToken.Id));
                Assert.False(await userPostgreSQLConverter.RevokeUserAccessTokenAsync(email, userAccessToken.Id));
                Assert.Null(await userPostgreSQLConverter.GetUserAccessTokenEmailAsync("hash-1", scope));
                Assert.Single((await userPostgreSQLConverter.GetUserAccessTokensAsync(email))!);

                // The tokens of some scopes with their accounts: the active ones alone, of one account or of all.
                List<(int UserId, string Email, UserAccessToken UserAccessToken)>? values = await userPostgreSQLConverter.GetUserAccessTokensByScopesAsync([scope]);
                (int userId, string email_Owner, UserAccessToken userAccessToken_Owned) = Assert.Single(values!);
                Assert.Equal((email, "Second"), (email_Owner, userAccessToken_Owned.Name));
                Assert.Single((await userPostgreSQLConverter.GetUserAccessTokensByScopesAsync([scope], userId))!);
                Assert.Empty((await userPostgreSQLConverter.GetUserAccessTokensByScopesAsync([scope], userId + 1000))!);
                Assert.Empty((await userPostgreSQLConverter.GetUserAccessTokensByScopesAsync(["other.scope"]))!);
                Assert.Null(await userPostgreSQLConverter.GetUserAccessTokensByScopesAsync([]));

                // Deleting the user deletes their tokens.
                Assert.Equal(email, await userPostgreSQLConverter.GetUserAccessTokenEmailAsync("hash-2", scope));
                Assert.Equal(1, await userPostgreSQLConverter.DeleteUserByEmailAsync(email));
                Assert.Null(await userPostgreSQLConverter.GetUserAccessTokenEmailAsync("hash-2", scope));
                Assert.Empty((await userPostgreSQLConverter.GetUserAccessTokensAsync(email))!);
            }
            finally
            {
                await connectionData.RemoveDatabaseAsync(database, string.Empty);
            }
        }
    }
}

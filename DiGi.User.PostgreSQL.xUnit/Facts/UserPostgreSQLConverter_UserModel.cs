using DiGi.PostgreSQL;
using DiGi.PostgreSQL.Classes;
using DiGi.User.Classes;
using DiGi.User.Enums;
using DiGi.User.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.User.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that <see cref="UserModel"/> and <see cref="UserModelKey"/> carry every member through the constructor, a JSON round trip and the copy constructor, with every optional member set and with none, and pass <c>SerializationCheck</c>.
        /// </summary>
        [Fact]
        public void UserModel_Serialization()
        {
            Guid id = Guid.NewGuid();
            Guid nodeId = Guid.NewGuid();
            DateTimeOffset createdAt = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);

            UserModel userModel = new(
                id,
                UserModelKind.Cloud,
                "My Claude",
                "Anthropic",
                "claude-opus-5-5",
                "x7Qa",
                nodeId,
                true,
                createdAt,
                createdAt.AddDays(1),
                createdAt.AddDays(2),
                UserModelTestResult.ChatOnly);

            Check(new UserModel(userModel));
            Check(new UserModel(JsonNode.Parse(Core.Convert.ToSystem_String(userModel)!) as JsonObject));
            Core.xUnit.Query.SerializationCheck(userModel);

            UserModel userModel_Empty = new(
                id,
                UserModelKind.OwnComputer,
                "Studio",
                null,
                "qwen3-32b",
                null,
                null,
                false,
                createdAt,
                null,
                null,
                UserModelTestResult.Undefined);
            Core.xUnit.Query.SerializationCheck(userModel_Empty);
            Assert.Null(new UserModel(userModel_Empty).TestedAt);
            Assert.Null(new UserModel(userModel_Empty).NodeId);

            UserModelKey userModelKey = new("AAEC", "AwQF", 3);
            Core.xUnit.Query.SerializationCheck(userModelKey);
            foreach (UserModelKey userModelKey_Copy in new UserModelKey[] { new(userModelKey), new(JsonNode.Parse(Core.Convert.ToSystem_String(userModelKey)!) as JsonObject) })
            {
                Assert.Equal("AAEC", userModelKey_Copy.Encrypted);
                Assert.Equal("AwQF", userModelKey_Copy.Nonce);
                Assert.Equal(3, userModelKey_Copy.Version);
            }

            void Check(UserModel userModel_Copy)
            {
                Assert.Equal(id, userModel_Copy.Id);
                Assert.Equal(UserModelKind.Cloud, userModel_Copy.Kind);
                Assert.Equal("My Claude", userModel_Copy.Name);
                Assert.Equal("Anthropic", userModel_Copy.Provider);
                Assert.Equal("claude-opus-5-5", userModel_Copy.Model);
                Assert.Equal("x7Qa", userModel_Copy.KeyHint);
                Assert.Equal(nodeId, userModel_Copy.NodeId);
                Assert.True(userModel_Copy.IsDefault);
                Assert.Equal(createdAt, userModel_Copy.CreatedAt);
                Assert.Equal(createdAt.AddDays(1), userModel_Copy.LastUsedAt);
                Assert.Equal(createdAt.AddDays(2), userModel_Copy.TestedAt);
                Assert.Equal(UserModelTestResult.ChatOnly, userModel_Copy.TestResult);
            }
        }

        /// <summary>
        /// Tests the storage of the AI models users connect: without the table the list is empty and every change answers not found; a cloud connection returns exactly the encrypted key it was given and notes the use; a key on an own computer and a cloud connection without one are refused by the database; a name is unique within an account without regard to case and free for another account; a used identifier is refused; a change of the name keeps the test result and the key, a change of the model or the key clears the result; a status write changes only what it is given and a key version that is not higher refuses the whole call; an account has at most one default, and a failed change of it leaves the old one; another account matches nothing; ten concurrent additions do not pass the limit; and deleting the user deletes the connections.
        /// <para>Runs against a throwaway database name that is dropped either side of the run. Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserPostgreSQLConverter_UserModel()
        {
            const string database = "user_xunit_usermodel";
            const string email = "xunit.usermodel@example.com";
            const string email_Other = "xunit.usermodel.other@example.com";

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

                UserModel userModel = Cloud("My Claude");
                UserModelKey userModelKey = new(System.Convert.ToBase64String(new byte[] { 1, 2, 3 }), System.Convert.ToBase64String(new byte[] { 4, 5, 6 }), 2);

                // The table does not exist yet.
                Assert.Empty((await userPostgreSQLConverter.GetUserModelsAsync(email))!);
                Assert.Equal(UserModelChange.NotFound, await userPostgreSQLConverter.UpdateUserModelAsync(email, userModel.Id, "a", "b", null, null));
                Assert.False(await userPostgreSQLConverter.SetUserModelDefaultAsync(email, userModel.Id, true));
                Assert.Null(await userPostgreSQLConverter.UseUserModelKeyAsync(email, userModel.Id));
                Assert.False(await userPostgreSQLConverter.DeleteUserModelAsync(email, userModel.Id));

                Assert.Equal(UserModelChange.Done, await userPostgreSQLConverter.InsertUserModelAsync(email, userModel, userModelKey, 10));
                UserModel userModel_Read = Assert.Single((await userPostgreSQLConverter.GetUserModelsAsync(email))!);
                Assert.Equal(userModel.Id, userModel_Read.Id);
                Assert.Equal(UserModelKind.Cloud, userModel_Read.Kind);
                Assert.Equal("Anthropic", userModel_Read.Provider);
                Assert.Equal("x7Qa", userModel_Read.KeyHint);
                Assert.False(userModel_Read.IsDefault);
                Assert.Null(userModel_Read.LastUsedAt);

                UserModelKey? userModelKey_Read = await userPostgreSQLConverter.UseUserModelKeyAsync(email, userModel.Id);
                Assert.Equal(userModelKey.Encrypted, userModelKey_Read?.Encrypted);
                Assert.Equal(userModelKey.Nonce, userModelKey_Read?.Nonce);
                Assert.Equal(2, userModelKey_Read?.Version);
                Assert.NotNull((await ReadAsync(userModel.Id)).LastUsedAt);

                // The database keeps the two kinds apart on its own.
                await Assert.ThrowsAsync<PostgresException>(() => userPostgreSQLConverter.InsertUserModelAsync(email, Cloud("No key"), null, 10));
                await Assert.ThrowsAsync<PostgresException>(() => userPostgreSQLConverter.InsertUserModelAsync(email, Computer("With key", "x7Qa"), userModelKey, 10));

                Assert.Equal(UserModelChange.NameTaken, await userPostgreSQLConverter.InsertUserModelAsync(email, Cloud("my claude"), userModelKey, 10));
                Assert.Equal(UserModelChange.Done, await userPostgreSQLConverter.InsertUserModelAsync(email_Other, Cloud("My Claude"), userModelKey, 10));
                Assert.Equal(UserModelChange.IdentifierTaken, await userPostgreSQLConverter.InsertUserModelAsync(email, Cloud("Again", userModel.Id), userModelKey, 10));
                Assert.Equal(UserModelChange.NotFound, await userPostgreSQLConverter.InsertUserModelAsync("xunit.nobody@example.com", Cloud("Nobody"), userModelKey, 10));

                UserModel userModel_Computer = Computer("Studio", null);
                Assert.Equal(UserModelChange.Done, await userPostgreSQLConverter.InsertUserModelAsync(email, userModel_Computer, null, 10));
                Assert.Null(await userPostgreSQLConverter.UseUserModelKeyAsync(email, userModel_Computer.Id));
                Assert.Equal(UserModelChange.NotFound, await userPostgreSQLConverter.UpdateUserModelAsync(email, userModel_Computer.Id, "Studio", "m", userModelKey, "x7Qa"));

                // A rename keeps the result and the key; another model, and another key, clear the result.
                Assert.True(await userPostgreSQLConverter.SetUserModelTestResultAsync(email, userModel.Id, UserModelTestResult.Works));
                Assert.Equal(UserModelChange.Done, await userPostgreSQLConverter.UpdateUserModelAsync(email, userModel.Id, "Renamed", "claude-opus-5-5", null, "evil"));
                userModel_Read = await ReadAsync(userModel.Id);
                Assert.Equal("Renamed", userModel_Read.Name);
                Assert.Equal("x7Qa", userModel_Read.KeyHint);
                Assert.Equal(UserModelTestResult.Works, userModel_Read.TestResult);
                Assert.NotNull(userModel_Read.TestedAt);
                Assert.Equal(userModelKey.Encrypted, (await userPostgreSQLConverter.UseUserModelKeyAsync(email, userModel.Id))?.Encrypted);

                Assert.Equal(UserModelChange.Done, await userPostgreSQLConverter.UpdateUserModelAsync(email, userModel.Id, "Renamed", "claude-haiku-5-5", null, null));
                Assert.Equal(UserModelTestResult.Undefined, (await ReadAsync(userModel.Id)).TestResult);

                Assert.True(await userPostgreSQLConverter.SetUserModelTestResultAsync(email, userModel.Id, UserModelTestResult.KeyRefused));
                UserModelKey userModelKey_New = new(System.Convert.ToBase64String(new byte[] { 7, 8 }), System.Convert.ToBase64String(new byte[] { 9 }), 3);
                Assert.Equal(UserModelChange.Done, await userPostgreSQLConverter.UpdateUserModelAsync(email, userModel.Id, "Renamed", "claude-haiku-5-5", userModelKey_New, "new1"));
                userModel_Read = await ReadAsync(userModel.Id);
                Assert.Equal("new1", userModel_Read.KeyHint);
                Assert.Equal(UserModelTestResult.Undefined, userModel_Read.TestResult);
                Assert.Null(userModel_Read.TestedAt);
                Assert.Equal(userModelKey_New.Encrypted, (await userPostgreSQLConverter.UseUserModelKeyAsync(email, userModel.Id))?.Encrypted);
                Assert.Equal(UserModelChange.NameTaken, await userPostgreSQLConverter.UpdateUserModelAsync(email, userModel.Id, "STUDIO", "claude-haiku-5-5", null, null));

                // The status write changes only what it is given: the time of the last use leaves the result alone, a
                // result leaves the time alone, and a newer key - unlike an update - leaves the result standing.
                DateTimeOffset used = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
                Assert.Equal(UserModelChange.Done, await userPostgreSQLConverter.SetUserModelStatusAsync(email, userModel.Id, null, used, null, null));
                userModel_Read = await ReadAsync(userModel.Id);
                Assert.Equal(used, userModel_Read.LastUsedAt);
                Assert.Equal(UserModelTestResult.Undefined, userModel_Read.TestResult);
                Assert.Null(userModel_Read.TestedAt);

                Assert.Equal(UserModelChange.Done, await userPostgreSQLConverter.SetUserModelStatusAsync(email, userModel.Id, UserModelTestResult.Works, null, null, null));
                userModel_Read = await ReadAsync(userModel.Id);
                Assert.Equal(UserModelTestResult.Works, userModel_Read.TestResult);
                Assert.NotNull(userModel_Read.TestedAt);
                Assert.Equal(used, userModel_Read.LastUsedAt);

                UserModelKey userModelKey_Status = new(System.Convert.ToBase64String(new byte[] { 1, 1 }), System.Convert.ToBase64String(new byte[] { 2 }), 4);
                Assert.Equal(UserModelChange.Done, await userPostgreSQLConverter.SetUserModelStatusAsync(email, userModel.Id, null, null, userModelKey_Status, "new4"));
                userModel_Read = await ReadAsync(userModel.Id);
                Assert.Equal("new4", userModel_Read.KeyHint);
                Assert.Equal(UserModelTestResult.Works, userModel_Read.TestResult);
                Assert.NotNull(userModel_Read.TestedAt);

                // A key version that is not higher refuses the whole call, test result and time included.
                Assert.Equal(UserModelChange.KeyVersionNotHigher, await userPostgreSQLConverter.SetUserModelStatusAsync(email, userModel.Id, UserModelTestResult.KeyRefused, used.AddDays(1), userModelKey_Status, "evil"));
                Assert.Equal(UserModelChange.KeyVersionNotHigher, await userPostgreSQLConverter.SetUserModelStatusAsync(email, userModel.Id, null, null, userModelKey_New, "old3"));
                userModel_Read = await ReadAsync(userModel.Id);
                Assert.Equal("new4", userModel_Read.KeyHint);
                Assert.Equal(UserModelTestResult.Works, userModel_Read.TestResult);
                Assert.Equal(used, userModel_Read.LastUsedAt);

                // An empty status changes nothing and answers done; a key belongs to a cloud connection only.
                Assert.Equal(UserModelChange.Done, await userPostgreSQLConverter.SetUserModelStatusAsync(email, userModel.Id, null, null, null, null));
                Assert.Equal("new4", (await ReadAsync(userModel.Id)).KeyHint);
                Assert.Equal(UserModelChange.KeyVersionNotHigher, await userPostgreSQLConverter.SetUserModelStatusAsync(email, userModel_Computer.Id, null, null, userModelKey_Status, "new4"));

                Assert.Equal(UserModelChange.NotFound, await userPostgreSQLConverter.SetUserModelStatusAsync(email, Guid.NewGuid(), UserModelTestResult.Works, null, null, null));
                Assert.Equal(UserModelChange.NotFound, await userPostgreSQLConverter.SetUserModelStatusAsync(email_Other, userModel.Id, UserModelTestResult.Works, null, null, null));
                Assert.Equal(UserModelChange.Undefined, await userPostgreSQLConverter.SetUserModelStatusAsync(email, Guid.Empty, UserModelTestResult.Works, null, null, null));
                Assert.Equal(UserModelChange.Undefined, await userPostgreSQLConverter.SetUserModelStatusAsync(email, userModel.Id, UserModelTestResult.Undefined, null, null, null));
                Assert.Equal(4, (await userPostgreSQLConverter.UseUserModelKeyAsync(email, userModel.Id))?.Version);

                // One default at most; a failed change leaves the old one.
                Assert.True(await userPostgreSQLConverter.SetUserModelDefaultAsync(email, userModel.Id, true));
                Assert.True(await userPostgreSQLConverter.SetUserModelDefaultAsync(email, userModel_Computer.Id, true));
                Assert.Equal(userModel_Computer.Id, Assert.Single((await userPostgreSQLConverter.GetUserModelsAsync(email))!, x => x.IsDefault).Id);
                Assert.False(await userPostgreSQLConverter.SetUserModelDefaultAsync(email, Guid.NewGuid(), true));
                Assert.Equal(userModel_Computer.Id, Assert.Single((await userPostgreSQLConverter.GetUserModelsAsync(email))!, x => x.IsDefault).Id);
                Assert.True(await userPostgreSQLConverter.SetUserModelDefaultAsync(email, userModel_Computer.Id, false));
                Assert.DoesNotContain((await userPostgreSQLConverter.GetUserModelsAsync(email))!, x => x.IsDefault);

                // Another account matches nothing.
                Assert.Equal(UserModelChange.NotFound, await userPostgreSQLConverter.UpdateUserModelAsync(email_Other, userModel.Id, "Mine", "m", null, null));
                Assert.False(await userPostgreSQLConverter.SetUserModelDefaultAsync(email_Other, userModel.Id, true));
                Assert.False(await userPostgreSQLConverter.SetUserModelTestResultAsync(email_Other, userModel.Id, UserModelTestResult.Works));
                Assert.Null(await userPostgreSQLConverter.UseUserModelKeyAsync(email_Other, userModel.Id));
                Assert.False(await userPostgreSQLConverter.DeleteUserModelAsync(email_Other, userModel.Id));
                Assert.Equal("Renamed", (await ReadAsync(userModel.Id)).Name);

                // Holds each insert open for a moment, so that the additions really overlap; without it they queue up on
                // their own and the limit would hold even without the lock.
                await ScalarAsync("CREATE FUNCTION xunit_wait() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN PERFORM pg_sleep(0.1); RETURN NEW; END $$; CREATE TRIGGER xunit_wait BEFORE INSERT ON user_model FOR EACH ROW EXECUTE FUNCTION xunit_wait();");

                // Two are there; of ten at once under a limit of 5, exactly three fit.
                UserModelChange[] userModelChanges = await Task.WhenAll(Enumerable.Range(0, 10).Select(x => userPostgreSQLConverter.InsertUserModelAsync(email, Cloud($"Concurrent {x}"), userModelKey, 5)));
                Assert.Equal(3, userModelChanges.Count(x => x == UserModelChange.Done));
                Assert.Equal(7, userModelChanges.Count(x => x == UserModelChange.LimitReached));
                Assert.Equal(5, (await userPostgreSQLConverter.GetUserModelsAsync(email))!.Count);

                Assert.True(await userPostgreSQLConverter.DeleteUserModelAsync(email, userModel.Id));
                Assert.False(await userPostgreSQLConverter.DeleteUserModelAsync(email, userModel.Id));

                Assert.Equal(1, await userPostgreSQLConverter.DeleteUserByEmailAsync(email));
                Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM user_model;"));
            }
            finally
            {
                await connectionData.RemoveDatabaseAsync(database, string.Empty);
            }

            static UserModel Cloud(string name, Guid? id = null)
            {
                return new UserModel(
                    id ?? Guid.NewGuid(),
                    UserModelKind.Cloud,
                    name,
                    "Anthropic",
                    "claude-opus-5-5",
                    "x7Qa",
                    null,
                    false,
                    DateTimeOffset.UtcNow,
                    null,
                    null,
                    UserModelTestResult.Undefined);
            }

            static UserModel Computer(string name, string? keyHint)
            {
                return new UserModel(
                    Guid.NewGuid(),
                    UserModelKind.OwnComputer,
                    name,
                    null,
                    "qwen3-32b",
                    keyHint,
                    Guid.NewGuid(),
                    false,
                    DateTimeOffset.UtcNow,
                    null,
                    null,
                    UserModelTestResult.Undefined);
            }

            async Task<UserModel> ReadAsync(Guid id)
            {
                List<UserModel>? userModels = await userPostgreSQLConverter.GetUserModelsAsync(email);
                return Assert.Single(userModels!, x => x.Id == id);
            }

            async Task<object?> ScalarAsync(string commandText)
            {
                await using NpgsqlConnection npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData)!;
                await npgsqlConnection.OpenAsync();
                await using NpgsqlCommand npgsqlCommand = new(commandText, npgsqlConnection);
                return await npgsqlCommand.ExecuteScalarAsync();
            }
        }
    }
}

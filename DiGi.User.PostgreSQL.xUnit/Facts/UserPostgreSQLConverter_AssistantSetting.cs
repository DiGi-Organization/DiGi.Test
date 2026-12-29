using DiGi.PostgreSQL;
using DiGi.PostgreSQL.Classes;
using DiGi.User.Classes;
using DiGi.User.Enums;
using DiGi.User.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;

namespace DiGi.User.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that the list of assistant setting keys is code: the five keys of 24 §2.4 with their exact names, defaults and ranges, every default inside its own range, and no shared list between two calls.
        /// </summary>
        [Fact]
        public void Create_AssistantSettingDefinitions()
        {
            List<AssistantSettingDefinition> assistantSettingDefinitions = User.Create.AssistantSettingDefinitions();
            Assert.Equal(5, assistantSettingDefinitions.Count);

            Assert.Equal("assistant.messagesPerHour", assistantSettingDefinitions[0].Key);
            Assert.Equal(60, assistantSettingDefinitions[0].DefaultValue);
            Assert.Equal(1, assistantSettingDefinitions[0].Minimum);
            Assert.Equal(500, assistantSettingDefinitions[0].Maximum);

            Assert.Equal("assistant.messagesPerDay", assistantSettingDefinitions[1].Key);
            Assert.Equal(0, assistantSettingDefinitions[1].DefaultValue);
            Assert.Equal(0, assistantSettingDefinitions[1].Minimum);
            Assert.Equal(5000, assistantSettingDefinitions[1].Maximum);

            Assert.Equal("assistant.tokensPerDay", assistantSettingDefinitions[2].Key);
            Assert.Equal(0, assistantSettingDefinitions[2].DefaultValue);
            Assert.Equal(0, assistantSettingDefinitions[2].Minimum);
            Assert.Equal(100000000, assistantSettingDefinitions[2].Maximum);

            Assert.Equal("assistant.ownMessagesPerDay", assistantSettingDefinitions[3].Key);
            Assert.Equal(200, assistantSettingDefinitions[3].DefaultValue);
            Assert.Equal(0, assistantSettingDefinitions[3].Minimum);
            Assert.Equal(5000, assistantSettingDefinitions[3].Maximum);

            Assert.Equal("assistant.maxOwnModels", assistantSettingDefinitions[4].Key);
            Assert.Equal(10, assistantSettingDefinitions[4].DefaultValue);
            Assert.Equal(1, assistantSettingDefinitions[4].Minimum);
            Assert.Equal(50, assistantSettingDefinitions[4].Maximum);

            foreach (AssistantSettingDefinition assistantSettingDefinition in assistantSettingDefinitions)
            {
                Assert.True(assistantSettingDefinition.Minimum <= assistantSettingDefinition.DefaultValue && assistantSettingDefinition.DefaultValue <= assistantSettingDefinition.Maximum);
            }

            Assert.NotSame(assistantSettingDefinitions, User.Create.AssistantSettingDefinitions());
        }

        /// <summary>
        /// Tests that <see cref="User.Query.AssistantSettingSource(int?)"/> resolves deny-by-default: a missing, undefined and unknown value each read as Undefined and count as no value at that level.
        /// </summary>
        [Fact]
        public void Query_AssistantSettingSource()
        {
            Assert.Equal(AssistantSettingSource.Undefined, User.Query.AssistantSettingSource(null));
            Assert.Equal(AssistantSettingSource.Undefined, User.Query.AssistantSettingSource(0));
            Assert.Equal(AssistantSettingSource.Platform, User.Query.AssistantSettingSource(1));
            Assert.Equal(AssistantSettingSource.Account, User.Query.AssistantSettingSource(2));
            Assert.Equal(AssistantSettingSource.User, User.Query.AssistantSettingSource(3));
            Assert.Equal(AssistantSettingSource.Undefined, User.Query.AssistantSettingSource(4));
            Assert.Equal(AssistantSettingSource.Undefined, User.Query.AssistantSettingSource(-1));
        }

        /// <summary>
        /// Tests the effective value of the assistant settings over a database: every key without a row gives its default; the case table of 24 §8 - the value for everybody, the operator's value for one account below and above that, the user's own stricter value, the user's value above the allowed one (refused), an unknown key (refused) and a value outside the range (refused); each end of every range is accepted and one step beyond is refused at the level of everybody, at the level of one account and at the level of the user, and two writes to one level are one row under the unique key; a stored value outside the range reads as the nearest end and is logged at Error; every change leaves one log line with the key, the source, the account id, the old and the new value and the time; deleting the account removes its rows and leaves the value for everybody; and a table that cannot be read gives an error, not a default.
        /// <para>Runs against a throwaway database name that is dropped either side of the run. Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserPostgreSQLConverter_AssistantSetting()
        {
            const string database = "user_xunit_assistantsetting";
            const string email = "xunit.setting@example.com";
            const string email_Other = "xunit.setting.other@example.com";
            const string email_Nobody = "xunit.nobody@example.com";
            const string key_Hour = "assistant.messagesPerHour";
            const string key_Models = "assistant.maxOwnModels";
            const string key_Own = "assistant.ownMessagesPerDay";

            UserPostgreSQLConverter? userPostgreSQLConverter_Configured = Create.UserPostgreSQLConverterManager()?.GetPostgreSQLConverter<UserPostgreSQLConverter>();
            if (userPostgreSQLConverter_Configured?.ConnectionData is null)
            {
                return;
            }

            ConnectionData connectionData = new(userPostgreSQLConverter_Configured.ConnectionData, database);
            UserPostgreSQLConverter userPostgreSQLConverter = new(connectionData);
            List<AssistantSettingDefinition> assistantSettingDefinitions = User.Create.AssistantSettingDefinitions();

            try
            {
                await connectionData.RemoveDatabaseAsync(database, string.Empty);
            }
            catch (NpgsqlException)
            {
                return;
            }

            // Redirected only once nothing below can return early any more, so an early return leaves the
            // process-wide logger exactly as it found it.
            string? directory_Before = DiGi.Serilog.Settings.LoggerManager.Directory;
            string directory_Temp = Path.Combine(Path.GetTempPath(), "DiGi.User.PostgreSQL.xUnit", Guid.NewGuid().ToString("N"));

            try
            {
                DiGi.Serilog.Settings.LoggerManager.Directory = directory_Temp;

                Assert.True(await userPostgreSQLConverter.CreateTableAsync());
                List<string> userIds = await userPostgreSQLConverter.InsertAsync([new User.Classes.User(email) { Level = (int)UserLevel.User }, new User.Classes.User(email_Other) { Level = (int)UserLevel.User }]);
                Assert.Equal(2, userIds.Count);
                int id = int.Parse(userIds[0], CultureInfo.InvariantCulture);
                int id_Other = int.Parse(userIds[1], CultureInfo.InvariantCulture);

                // Every key without a row gives its default, also on a database whose settings table does not
                // exist yet: no row means no value at any level.
                List<AssistantSettingResult> assistantSettingResults_Defaults = (await userPostgreSQLConverter.GetAssistantSettingsAsync(email))!;
                AssertDefaults(assistantSettingResults_Defaults);

                // The case table of 24 §8 on assistant.messagesPerHour (default 60, range 1-500).
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Hour, AssistantSettingSource.Platform, null, 120, "capacity"));
                AssistantSettingResult assistantSettingResult = Find(assistantSettingResults: await userPostgreSQLConverter.GetAssistantSettingsAsync(email), key: key_Hour);
                Assert.Equal(120, assistantSettingResult.Value);
                Assert.Equal(AssistantSettingSource.Platform, assistantSettingResult.Source);
                Assert.Equal(120, assistantSettingResult.Allowed);
                Assert.Equal(120, assistantSettingResult.PlatformValue);
                Assert.Null(assistantSettingResult.AccountValue);
                Assert.Null(assistantSettingResult.OwnValue);
                Assert.Equal(120, Find(assistantSettingResults: await userPostgreSQLConverter.GetAssistantSettingsAsync(email_Other), key: key_Hour).Value);

                // The operator's value for one account below the value for everybody.
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Hour, AssistantSettingSource.Account, email, 30, null));
                Assert.Equal(30, Find(assistantSettingResults: await userPostgreSQLConverter.GetAssistantSettingsAsync(email), key: key_Hour).Value);
                Assert.Equal(AssistantSettingSource.Account, Find(assistantSettingResults: await userPostgreSQLConverter.GetAssistantSettingsAsync(email), key: key_Hour).Source);
                Assert.Equal(30, Find(assistantSettingResults: await userPostgreSQLConverter.GetAssistantSettingsAsync(email), key: key_Hour).Allowed);
                Assert.Equal(120, Find(assistantSettingResults: await userPostgreSQLConverter.GetAssistantSettingsAsync(email), key: key_Hour).PlatformValue);
                Assert.Equal(30, Find(assistantSettingResults: await userPostgreSQLConverter.GetAssistantSettingsAsync(email), key: key_Hour).AccountValue);
                Assert.Equal(120, Find(assistantSettingResults: await userPostgreSQLConverter.GetAssistantSettingsAsync(email_Other), key: key_Hour).Value);

                // ... and above it: the account's value stands in place of the one for everybody.
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Hour, AssistantSettingSource.Account, email, 200, null));
                Assert.Equal(200, Find(assistantSettingResults: await userPostgreSQLConverter.GetAssistantSettingsAsync(email), key: key_Hour).Value);
                Assert.Equal(AssistantSettingSource.Account, Find(assistantSettingResults: await userPostgreSQLConverter.GetAssistantSettingsAsync(email), key: key_Hour).Source);

                // The user's own stricter value counts over it and is kept as typed.
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Hour, AssistantSettingSource.User, email, 25, null));
                assistantSettingResult = Find(assistantSettingResults: await userPostgreSQLConverter.GetAssistantSettingsAsync(email), key: key_Hour);
                Assert.Equal(25, assistantSettingResult.Value);
                Assert.Equal(AssistantSettingSource.User, assistantSettingResult.Source);
                Assert.Equal(200, assistantSettingResult.Allowed);
                Assert.Equal(25, assistantSettingResult.OwnValue);

                // The user's value above the allowed one is refused rather than stored.
                Assert.Equal(AssistantSettingChange.AboveAllowed, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Hour, AssistantSettingSource.User, email, 201, null));
                assistantSettingResult = Find(assistantSettingResults: await userPostgreSQLConverter.GetAssistantSettingsAsync(email), key: key_Hour);
                Assert.Equal(25, assistantSettingResult.Value);
                Assert.Equal(25, assistantSettingResult.OwnValue);

                // An own value equal to the allowed one is kept as typed but changes nothing: the tie answers
                // the level the allowed value comes from.
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Hour, AssistantSettingSource.User, email, 200, null));
                assistantSettingResult = Find(assistantSettingResults: await userPostgreSQLConverter.GetAssistantSettingsAsync(email), key: key_Hour);
                Assert.Equal(200, assistantSettingResult.Value);
                Assert.Equal(AssistantSettingSource.Account, assistantSettingResult.Source);
                Assert.Equal(200, assistantSettingResult.OwnValue);

                // Kept as typed, so it counts again when the limit is lowered and later raised past it.
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Hour, AssistantSettingSource.User, email, 25, null));
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Hour, AssistantSettingSource.Account, email, 20, null));
                assistantSettingResult = Find(assistantSettingResults: await userPostgreSQLConverter.GetAssistantSettingsAsync(email), key: key_Hour);
                Assert.Equal(20, assistantSettingResult.Value);
                Assert.Equal(AssistantSettingSource.Account, assistantSettingResult.Source);
                Assert.Equal(25, assistantSettingResult.OwnValue);
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Hour, AssistantSettingSource.Account, email, 100, null));
                assistantSettingResult = Find(assistantSettingResults: await userPostgreSQLConverter.GetAssistantSettingsAsync(email), key: key_Hour);
                Assert.Equal(25, assistantSettingResult.Value);
                Assert.Equal(AssistantSettingSource.User, assistantSettingResult.Source);

                // An unknown key and a source that does not belong together are refused at every level.
                Assert.Equal(AssistantSettingChange.UnknownKey, await userPostgreSQLConverter.SetAssistantSettingAsync("assistant.unknown", AssistantSettingSource.Platform, null, 1, null));
                Assert.Equal(AssistantSettingChange.UnknownKey, await userPostgreSQLConverter.SetAssistantSettingAsync("assistant.unknown", AssistantSettingSource.User, email, 1, null));
                Assert.Equal(AssistantSettingChange.UnknownKey, await userPostgreSQLConverter.ResetAssistantSettingAsync("assistant.unknown", AssistantSettingSource.User, email, null));
                Assert.Equal(AssistantSettingChange.Undefined, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Hour, AssistantSettingSource.Platform, email, 5, null));
                Assert.Equal(AssistantSettingChange.Undefined, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Hour, AssistantSettingSource.Account, null, 5, null));
                Assert.Equal(AssistantSettingChange.Undefined, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Hour, AssistantSettingSource.Undefined, email, 5, null));
                Assert.Equal(AssistantSettingChange.Undefined, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Hour, (AssistantSettingSource)9, null, 5, null));
                Assert.Equal(AssistantSettingChange.Undefined, await userPostgreSQLConverter.ResetAssistantSettingAsync(key_Hour, AssistantSettingSource.Platform, email, null));
                Assert.Equal(AssistantSettingChange.NotFound, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Hour, AssistantSettingSource.Account, email_Nobody, 5, null));
                Assert.Equal(AssistantSettingChange.NotFound, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Hour, AssistantSettingSource.User, email_Nobody, 5, null));
                Assert.Equal(AssistantSettingChange.NotFound, await userPostgreSQLConverter.ResetAssistantSettingAsync(key_Hour, AssistantSettingSource.User, email_Nobody, null));

                // Each end of every range is accepted and one step beyond is refused, at the level of everybody.
                foreach (AssistantSettingDefinition assistantSettingDefinition in assistantSettingDefinitions)
                {
                    Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(assistantSettingDefinition.Key, AssistantSettingSource.Platform, null, assistantSettingDefinition.Minimum, null));
                    Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(assistantSettingDefinition.Key, AssistantSettingSource.Platform, null, assistantSettingDefinition.Maximum, null));
                    Assert.Equal(AssistantSettingChange.OutOfRange, await userPostgreSQLConverter.SetAssistantSettingAsync(assistantSettingDefinition.Key, AssistantSettingSource.Platform, null, assistantSettingDefinition.Minimum - 1, null));
                    Assert.Equal(AssistantSettingChange.OutOfRange, await userPostgreSQLConverter.SetAssistantSettingAsync(assistantSettingDefinition.Key, AssistantSettingSource.Platform, null, assistantSettingDefinition.Maximum + 1, null));

                    // The two writes above are one row, not two: the value for everybody has no account, and
                    // the unique key matches its NULL to itself on the insert-or-add.
                    Assert.Equal("1", await ScalarAsync($"SELECT count(*) FROM {Constants.TableName.AssistantSetting} WHERE user_id IS NULL AND key = '{assistantSettingDefinition.Key}';"));

                    Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.ResetAssistantSettingAsync(assistantSettingDefinition.Key, AssistantSettingSource.Platform, null, null));
                }

                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.ResetAssistantSettingAsync(key_Hour, AssistantSettingSource.Account, email, null));
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.ResetAssistantSettingAsync(key_Hour, AssistantSettingSource.User, email, null));
                AssertDefaults(assistantSettingResults: (await userPostgreSQLConverter.GetAssistantSettingsAsync(email))!);

                // The same at the level of one account.
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Models, AssistantSettingSource.Account, email_Other, 50, null));
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Models, AssistantSettingSource.Account, email_Other, 1, null));
                Assert.Equal(AssistantSettingChange.OutOfRange, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Models, AssistantSettingSource.Account, email_Other, 51, null));
                Assert.Equal(AssistantSettingChange.OutOfRange, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Models, AssistantSettingSource.Account, email_Other, 0, null));
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.ResetAssistantSettingAsync(key_Models, AssistantSettingSource.Account, email_Other, null));

                // ... and at the level of the user, whose window ends at the allowed value: the top of the key's
                // range is accepted only when the allowed value reaches it, and one step beyond the range is
                // refused before the stricter rule is ever asked.
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Models, AssistantSettingSource.Platform, null, 50, null));
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Models, AssistantSettingSource.User, email, 50, null));
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Models, AssistantSettingSource.User, email, 1, null));
                Assert.Equal(AssistantSettingChange.OutOfRange, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Models, AssistantSettingSource.User, email, 51, null));
                Assert.Equal(AssistantSettingChange.OutOfRange, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Models, AssistantSettingSource.User, email, 0, null));
                Assert.Equal(1, Find(assistantSettingResults: await userPostgreSQLConverter.GetAssistantSettingsAsync(email), key: key_Models).Value);
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.ResetAssistantSettingAsync(key_Models, AssistantSettingSource.User, email, null));
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.ResetAssistantSettingAsync(key_Models, AssistantSettingSource.Platform, null, null));

                // A stored value outside the range counts as the nearest end of the range and is logged at Error.
                List<string> logLines_Before = LogLines();
                await ExecuteAsync($"DELETE FROM {Constants.TableName.AssistantSetting} WHERE key = '{key_Hour}'; INSERT INTO {Constants.TableName.AssistantSetting} (key, source, user_id, value, effective_at, updated_at) VALUES ('{key_Hour}', 1, NULL, 999999, now(), now());");
                assistantSettingResult = Find(assistantSettingResults: await userPostgreSQLConverter.GetAssistantSettingsAsync(email), key: key_Hour);
                Assert.Equal(500, assistantSettingResult.Value);
                Assert.Equal(AssistantSettingSource.Platform, assistantSettingResult.Source);
                Assert.Equal(500, assistantSettingResult.Allowed);
                string? logLine_Clamp = LogLines().Find(line => !logLines_Before.Contains(line) && line.Contains(key_Hour));
                Assert.NotNull(logLine_Clamp);
                Assert.Contains("[ERR]", logLine_Clamp!);
                Assert.Contains("counts as 500", logLine_Clamp!);

                await ExecuteAsync($"UPDATE {Constants.TableName.AssistantSetting} SET value = 0 WHERE key = '{key_Hour}';");
                assistantSettingResult = Find(assistantSettingResults: await userPostgreSQLConverter.GetAssistantSettingsAsync(email), key: key_Hour);
                Assert.Equal(1, assistantSettingResult.Value);
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.ResetAssistantSettingAsync(key_Hour, AssistantSettingSource.Platform, null, null));

                // The keys and the values read are the same under another culture.
                CultureInfo cultureInfo_Before = CultureInfo.CurrentCulture;
                try
                {
                    CultureInfo.CurrentCulture = new CultureInfo("pl-PL");
                    List<AssistantSettingResult> assistantSettingResults_Pl = (await userPostgreSQLConverter.GetAssistantSettingsAsync(email))!;
                    Assert.Equal(assistantSettingDefinitions.ConvertAll(x => x.Key), assistantSettingResults_Pl.ConvertAll(x => x.Key));
                    Assert.Equal(assistantSettingResults_Defaults.ConvertAll(x => x.Value), assistantSettingResults_Pl.ConvertAll(x => x.Value));
                }
                finally
                {
                    CultureInfo.CurrentCulture = cultureInfo_Before;
                }

                // Every change leaves one log line, carrying the key, the source, the account id, the old and
                // the new value and the time; writing the value that is already stored changes nothing.
                logLines_Before = LogLines();
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Own, AssistantSettingSource.User, email, 100, "first"));
                List<string> logLines_After = LogLines();
                Assert.Equal(logLines_Before.Count + 1, logLines_After.Count);

                string? logLine_Set = logLines_After.Find(line => !logLines_Before.Contains(line));
                Assert.NotNull(logLine_Set);
                Assert.Contains(key_Own, logLine_Set!);
                Assert.Contains(" of \"User\" for account ", logLine_Set!);
                Assert.Contains(id.ToString(CultureInfo.InvariantCulture), logLine_Set!);
                Assert.Contains("from none to 100", logLine_Set!);
                Assert.Contains("reason first", logLine_Set!);
                Assert.Contains("[INF]", logLine_Set!);
                int separatorIndex = logLine_Set!.IndexOf(" [", StringComparison.Ordinal);
                Assert.True(separatorIndex > 0);
                Assert.True(DateTime.TryParse(logLine_Set!.AsSpan(0, separatorIndex), CultureInfo.CurrentCulture, DateTimeStyles.None, out _));

                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Own, AssistantSettingSource.User, email, 100, null));
                Assert.Equal(logLines_After.Count, LogLines().Count);

                logLines_Before = LogLines();
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Own, AssistantSettingSource.User, email, 150, null));
                logLines_After = LogLines();
                Assert.Equal(logLines_Before.Count + 1, logLines_After.Count);
                Assert.Contains("from 100 to 150", logLines_After.Find(line => !logLines_Before.Contains(line))!);

                logLines_Before = LogLines();
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.ResetAssistantSettingAsync(key_Own, AssistantSettingSource.User, email, null));
                logLines_After = LogLines();
                Assert.Equal(logLines_Before.Count + 1, logLines_After.Count);
                Assert.Contains("from 150 to none", logLines_After.Find(line => !logLines_Before.Contains(line))!);

                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.ResetAssistantSettingAsync(key_Own, AssistantSettingSource.User, email, null));
                Assert.Equal(logLines_After.Count, LogLines().Count);

                // Deleting the account removes its rows and leaves the value for everybody where it was.
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Hour, AssistantSettingSource.Platform, null, 55, null));
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Hour, AssistantSettingSource.Account, email_Other, 40, null));
                Assert.Equal(AssistantSettingChange.Done, await userPostgreSQLConverter.SetAssistantSettingAsync(key_Hour, AssistantSettingSource.User, email_Other, 10, null));
                Assert.Equal("2", await ScalarAsync($"SELECT count(*) FROM {Constants.TableName.AssistantSetting} WHERE user_id = {id_Other};"));
                Assert.Equal(1, await userPostgreSQLConverter.DeleteUserByEmailAsync(email_Other));
                Assert.Equal("0", await ScalarAsync($"SELECT count(*) FROM {Constants.TableName.AssistantSetting} WHERE user_id = {id_Other};"));
                Assert.Equal("1", await ScalarAsync($"SELECT count(*) FROM {Constants.TableName.AssistantSetting} WHERE user_id IS NULL AND key = '{key_Hour}';"));
                Assert.Equal(55, Find(assistantSettingResults: await userPostgreSQLConverter.GetAssistantSettingsAsync(email), key: key_Hour).Value);

                // A table that cannot be read gives an error to the caller, never a default.
                await ExecuteAsync($"DROP TABLE {Constants.TableName.AssistantSetting}; CREATE TABLE {Constants.TableName.AssistantSetting} (broken integer);");
                await Assert.ThrowsAsync<PostgresException>(async () => await userPostgreSQLConverter.GetAssistantSettingsAsync(email));
            }
            finally
            {
                // The sink holds its file open with FileShare.Read, so it has to be disposed while Directory
                // still points at the temp folder, before the folder can be deleted.
                DiGi.Serilog.Settings.LoggerManager.GetLogger(Assembly.GetExecutingAssembly())?.Dispose();
                DiGi.Serilog.Settings.LoggerManager.Directory = directory_Before;

                if (Directory.Exists(directory_Temp))
                {
                    Directory.Delete(directory_Temp, true);
                }

                await connectionData.RemoveDatabaseAsync(database, string.Empty);
            }

            void AssertDefaults(List<AssistantSettingResult> assistantSettingResults)
            {
                Assert.Equal(5, assistantSettingResults.Count);
                for (int i = 0; i < assistantSettingResults.Count; i++)
                {
                    Assert.Equal(assistantSettingDefinitions[i].Key, assistantSettingResults[i].Key);
                    Assert.Equal(assistantSettingDefinitions[i].DefaultValue, assistantSettingResults[i].Value);
                    Assert.Equal(AssistantSettingSource.Undefined, assistantSettingResults[i].Source);
                    Assert.Equal(assistantSettingDefinitions[i].DefaultValue, assistantSettingResults[i].Allowed);
                    Assert.Null(assistantSettingResults[i].OwnValue);
                    Assert.Equal(assistantSettingDefinitions[i].Minimum, assistantSettingResults[i].Minimum);
                    Assert.Equal(assistantSettingDefinitions[i].Maximum, assistantSettingResults[i].Maximum);
                }
            }

            AssistantSettingResult Find(List<AssistantSettingResult>? assistantSettingResults, string key)
            {
                Assert.NotNull(assistantSettingResults);
                foreach (AssistantSettingResult assistantSettingResult_Temp in assistantSettingResults!)
                {
                    if (assistantSettingResult_Temp.Key == key)
                    {
                        return assistantSettingResult_Temp;
                    }
                }

                Assert.Fail($"No result for {key}");
                return null!;
            }

            async Task ExecuteAsync(string commandText)
            {
                await using NpgsqlConnection npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData)!;
                await npgsqlConnection.OpenAsync();
                await using NpgsqlCommand npgsqlCommand = new(commandText, npgsqlConnection);
                await npgsqlCommand.ExecuteNonQueryAsync();
            }

            async Task<string?> ScalarAsync(string commandText)
            {
                await using NpgsqlConnection npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData)!;
                await npgsqlConnection.OpenAsync();
                await using NpgsqlCommand npgsqlCommand = new(commandText, npgsqlConnection);
                object? result = await npgsqlCommand.ExecuteScalarAsync();

                return result?.ToString();
            }

            List<string> LogLines()
            {
                List<string> lines = [];
                string? directory = DiGi.Serilog.Settings.LoggerManager.Directory;
                if (directory is null)
                {
                    return lines;
                }

                string logDirectory = Path.Combine(directory, "logs");
                if (!Directory.Exists(logDirectory))
                {
                    return lines;
                }

                foreach (string filePath in Directory.GetFiles(logDirectory, "log*.txt"))
                {
                    // The sink keeps the file open with FileAccess.Write, so File.ReadAllLines - which offers
                    // only FileShare.Read and therefore refuses a concurrent writer - is not usable here; the
                    // read has to share the file ReadWrite to read alongside the sink.
                    using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using StreamReader streamReader = new(stream);
                    string text = streamReader.ReadToEnd();

                    foreach (string line in text.Split('\n'))
                    {
                        string line_Temp = line.TrimEnd('\r');
                        if (line_Temp.Length != 0)
                        {
                            lines.Add(line_Temp);
                        }
                    }
                }

                return lines;
            }
        }
    }
}

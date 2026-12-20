using DiGi.Core.Classes;
using DiGi.GIS.PostgreSQL.Classes;
using DiGi.GIS.PostgreSQL.UI.Classes;
using DiGi.GIS.PostgreSQL.UI.Enums;
using DiGi.PostgreSQL;
using DiGi.PostgreSQL.Classes;
using DiGi.UI.WPF.Interfaces;
using DiGi.User.Classes;
using DiGi.User.Enums;
using DiGi.User.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.GIS.PostgreSQL.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies what <see cref="UIPostgreSQLUserAssistantLimitsTask.SetLimitsAsync"/> does without the dialog: one log line per change with the key, the source, the account id, the old value and the new one and the reason, a reset logged as the change that takes the value to none, and one summary line for the run - and the values are stored where the converter of DiGi.User.PostgreSQL#4 puts them.
        /// <para>Runs against a throwaway database name that is dropped either side of the run. Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UIPostgreSQLUserAssistantLimitsTask_SetLimits()
        {
            const string database = "user_xunit_setlimits";
            const string email = "xunit.setlimits@example.com";

            UserPostgreSQLConverter? userPostgreSQLConverter_Configured = DiGi.User.PostgreSQL.Create.UserPostgreSQLConverterManager()?.GetPostgreSQLConverter<UserPostgreSQLConverter>();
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

            // Redirected only once nothing below can return early any more, so an early return leaves the
            // process-wide logger exactly as it found it.
            string? directory_Before = DiGi.Serilog.Settings.LoggerManager.Directory;
            string directory_Temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "DiGi.GIS.PostgreSQL.UI.xUnit", Guid.NewGuid().ToString("N"));

            try
            {
                DiGi.Serilog.Settings.LoggerManager.Directory = directory_Temp;

                Assert.True(await userPostgreSQLConverter.CreateTableAsync());
                List<string> userIds = await userPostgreSQLConverter.InsertAsync([new DiGi.User.Classes.User(email)]);
                Assert.Single(userIds);
                string id = userIds[0];

                UIPostgreSQLUserAssistantLimitsTask uiPostgreSQLUserAssistantLimitsTask = new(userPostgreSQLConverter);

                // One change for everybody: the line names the key, the source, the account (everybody has
                // none), the value it replaces and the reason.
                List<string> logLines_Before = LogLines();
                Assert.True(await uiPostgreSQLUserAssistantLimitsTask.SetLimitsAsync(AssistantSettingSource.Platform, null, [("assistant.messagesPerHour", 120)], "capacity", CancellationToken.None));
                List<string> logLines_After = LogLines();

                Assert.Equal(logLines_Before.Count + 2, logLines_After.Count);
                List<string> logLines_New = logLines_After.FindAll(line => !logLines_Before.Contains(line));
                Assert.Contains(logLines_New, line => line.Contains("assistant.messagesPerHour") && line.Contains("of \"Platform\" for account everybody") && line.Contains("from none to 120") && line.Contains("reason capacity"));
                Assert.Contains(logLines_New, line => line.Contains("Assistant limits set, 1 value(s) changed for everybody"));

                // The line carries the time like every log line: it opens with it.
                string? logLine_First = logLines_New.Find(line => line.Contains("assistant.messagesPerHour"));
                Assert.NotNull(logLine_First);
                Assert.Contains("[INF]", logLine_First!);
                int separatorIndex = logLine_First!.IndexOf(" [", StringComparison.Ordinal);
                Assert.True(separatorIndex > 0);
                Assert.True(DateTime.TryParse(logLine_First!.AsSpan(0, separatorIndex), CultureInfo.CurrentCulture, DateTimeStyles.None, out _));

                // One change for one account: the same line with the account id.
                logLines_Before = LogLines();
                Assert.True(await uiPostgreSQLUserAssistantLimitsTask.SetLimitsAsync(AssistantSettingSource.Account, email, [("assistant.ownMessagesPerDay", 100)], "first", CancellationToken.None));
                logLines_After = LogLines();

                Assert.Equal(logLines_Before.Count + 2, logLines_After.Count);
                logLines_New = logLines_After.FindAll(line => !logLines_Before.Contains(line));
                Assert.Contains(logLines_New, line => line.Contains("assistant.ownMessagesPerDay") && line.Contains("of \"Account\" for account ") && line.Contains(id) && line.Contains("from none to 100") && line.Contains("reason first"));
                Assert.Contains(logLines_New, line => line.Contains("Assistant limits set, 1 value(s) changed") && line.Contains(email));

                // A reset is the change that takes the value to none.
                logLines_Before = LogLines();
                Assert.True(await uiPostgreSQLUserAssistantLimitsTask.SetLimitsAsync(AssistantSettingSource.Account, email, [("assistant.ownMessagesPerDay", null)], "gone", CancellationToken.None));
                logLines_After = LogLines();

                Assert.Equal(logLines_Before.Count + 2, logLines_After.Count);
                logLines_New = logLines_After.FindAll(line => !logLines_Before.Contains(line));
                Assert.Contains(logLines_New, line => line.Contains("assistant.ownMessagesPerDay") && line.Contains("from 100 to none"));

                // The values are where the converter stores them, and the reset left the level without one.
                List<AssistantSettingResult>? assistantSettingResults = await userPostgreSQLConverter.GetAssistantSettingsAsync(email);
                Assert.NotNull(assistantSettingResults);
                Assert.Contains(assistantSettingResults!, x => x.Key == "assistant.messagesPerHour" && x.PlatformValue == 120 && x.Value == 120);
                Assert.Contains(assistantSettingResults!, x => x.Key == "assistant.ownMessagesPerDay" && x.AccountValue is null);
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

            List<string> LogLines()
            {
                List<string> lines = [];
                string? directory = DiGi.Serilog.Settings.LoggerManager.Directory;
                if (directory is null)
                {
                    return lines;
                }

                string logDirectory = System.IO.Path.Combine(directory, "logs");
                if (!Directory.Exists(logDirectory))
                {
                    return lines;
                }

                foreach (string filePath in Directory.GetFiles(logDirectory, "log*.txt"))
                {
                    // The sink keeps the file open with FileAccess.Write, so the read has to share the file
                    // ReadWrite to read alongside it.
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

        /// <summary>
        /// Tests that the assistant limits task is offered on the server tab where a user database is named, and nowhere else.
        /// </summary>
        [Fact]
        public void VisualBackgroundTasks_UIPostgreSQLUserAssistantLimitsTask()
        {
            UserPostgreSQLConverterManager userPostgreSQLConverterManager = new();
            Assert.True(userPostgreSQLConverterManager.Add(new UserPostgreSQLConverter(new ConnectionData("localhost", "test-mock-user", "test-mock-password", "user", 5432))));

            Assert.True(IsOffered(userPostgreSQLConverterManager, Mode.Server));
            Assert.False(IsOffered(userPostgreSQLConverterManager, Mode.Client));
            Assert.False(IsOffered(new UserPostgreSQLConverterManager(), Mode.Server));
            Assert.False(IsOffered(null, Mode.Server));

            static bool IsOffered(UserPostgreSQLConverterManager? userPostgreSQLConverterManager, Mode mode)
            {
                List<IVisualBackgroundTask>? visualBackgroundTasks = Create.VisualBackgroundTasks(new GISPostgreSQLConverterManager(), userPostgreSQLConverterManager, null, mode);
                Assert.NotNull(visualBackgroundTasks);
                return visualBackgroundTasks.Any(x => x.TypeName == typeof(UIPostgreSQLUserAssistantLimitsTask).Name);
            }
        }
    }
}

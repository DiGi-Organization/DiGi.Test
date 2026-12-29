using DiGi.Core.Classes;
using DiGi.GIS.PostgreSQL.UI.Classes;
using DiGi.PostgreSQL;
using DiGi.PostgreSQL.Classes;
using DiGi.User.Enums;
using DiGi.User.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.GIS.PostgreSQL.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies what <see cref="UIPostgreSQLUserAssistantAccessTask.SetAccessAsync"/> does without the dialog: one log line per change with the account, the old value and the new one, the choice Off written like any other choice, and one summary line naming how many accounts still have no value chosen by hand, with their names (23 §8). An account nobody changed keeps no value and stays named; an account that cannot be changed fails the run.
        /// <para>Runs against a throwaway database name that is dropped either side of the run. Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UIPostgreSQLUserAssistantAccessTask_SetAccess()
        {
            const string database = "user_xunit_setaccess";
            const string email_A = "xunit.setaccess.a@example.com";
            const string email_B = "xunit.setaccess.b@example.com";
            const string email_C = "xunit.setaccess.c@example.com";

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
                Assert.Equal(3, (await userPostgreSQLConverter.InsertAsync([new DiGi.User.Classes.User(email_A), new DiGi.User.Classes.User(email_B), new DiGi.User.Classes.User(email_C)])).Count);

                UIPostgreSQLUserAssistantAccessTask uiPostgreSQLUserAssistantAccessTask = new(userPostgreSQLConverter);

                // Two changes, one of them the choice Off, for three accounts that were never set.
                List<string> logLines_Before = LogLines();
                Assert.True(await uiPostgreSQLUserAssistantAccessTask.SetAccessAsync([new(email_A, AssistantAccess.OwnModels), new(email_B, AssistantAccess.Off)], CancellationToken.None));
                List<string> logLines_After = LogLines();

                Assert.Equal(logLines_Before.Count + 3, logLines_After.Count);
                List<string> logLines_New = logLines_After.FindAll(line => !logLines_Before.Contains(line));
                Assert.Contains(logLines_New, line => line.Contains(email_A) && line.Contains("changed from \"Undefined\" to \"OwnModels\""));
                Assert.Contains(logLines_New, line => line.Contains(email_B) && line.Contains("changed from \"Undefined\" to \"Off\""));
                Assert.Contains(logLines_New, line => line.Contains("Assistant access set, 2 account(s) changed") && line.Contains("1 account(s) still without a value") && line.Contains(email_C));

                // The chosen values are stored, and the untouched account keeps no value at all.
                List<KeyValuePair<string, AssistantAccess>>? assistantAccesses = await userPostgreSQLConverter.GetAssistantAccessesAsync();
                Assert.NotNull(assistantAccesses);
                Assert.Contains(new KeyValuePair<string, AssistantAccess>(email_A, AssistantAccess.OwnModels), assistantAccesses);
                Assert.Contains(new KeyValuePair<string, AssistantAccess>(email_B, AssistantAccess.Off), assistantAccesses);
                Assert.Contains(new KeyValuePair<string, AssistantAccess>(email_C, AssistantAccess.Undefined), assistantAccesses);

                // The choice Off takes the account out of the list of the accounts without a value.
                logLines_Before = LogLines();
                Assert.True(await uiPostgreSQLUserAssistantAccessTask.SetAccessAsync([new(email_C, AssistantAccess.Off)], CancellationToken.None));
                logLines_After = LogLines();
                Assert.Equal(logLines_Before.Count + 2, logLines_After.Count);
                Assert.Contains(logLines_After.FindAll(line => !logLines_Before.Contains(line)), line => line.Contains("0 account(s) still without a value"));

                // An account that cannot be changed fails the run and leaves nothing half-written.
                await Assert.ThrowsAsync<BackgroundTaskFailureException>(() => uiPostgreSQLUserAssistantAccessTask.SetAccessAsync([new("xunit.nobody@example.com", AssistantAccess.Off)], CancellationToken.None));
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
    }
}

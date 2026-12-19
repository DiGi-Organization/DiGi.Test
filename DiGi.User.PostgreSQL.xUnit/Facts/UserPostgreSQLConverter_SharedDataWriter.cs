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
using System.Threading.Tasks;

namespace DiGi.User.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that <see cref="UserPostgreSQLConverter.GetSharedDataWriterAsync(string, int, CancellationToken)"/> denies by default: a database whose users table predates the column answers false for every account, the migration gives the existing owner the right and everybody else none, an owner switched off stays off when the migration runs again, a new owner and an unknown account are false, a database that is never created answers false for both reads, a change is read at once with no cache, the write touches no other column and only the row's own stamp, an unknown account cannot be changed, and every successful change is logged once.
        /// <para>Runs against a throwaway database name that is dropped either side of the run. Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test (0.6 s): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserPostgreSQLConverter_SharedDataWriter()
        {
            const string database = "user_xunit_shareddatawriter";
            const string database_Missing = "user_xunit_shareddatawriter_missing";
            const string email = "xunit.sharedwriter@example.com";
            const string email_Owner = "xunit.sharedwriter.owner@example.com";
            const string email_New = "xunit.sharedwriter.new@example.com";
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

            // Redirected only once nothing below can return early any more, so an early return leaves the
            // process-wide logger exactly as it found it.
            string? directory_Before = DiGi.Serilog.Settings.LoggerManager.Directory;
            string directory_Temp = Path.Combine(Path.GetTempPath(), "DiGi.User.PostgreSQL.xUnit", Guid.NewGuid().ToString("N"));

            try
            {
                DiGi.Serilog.Settings.LoggerManager.Directory = directory_Temp;

                Assert.True(await userPostgreSQLConverter.CreateTableAsync());
                List<string> userIds = await userPostgreSQLConverter.InsertAsync([new User.Classes.User(email) { FirstName = "Ann", Level = (int)UserLevel.User }, new User.Classes.User(email_Owner) { Level = (int)UserLevel.Owner }]);
                Assert.Equal(2, userIds.Count);
                int id = int.Parse(userIds[0], CultureInfo.InvariantCulture);
                int id_Owner = int.Parse(userIds[1], CultureInfo.InvariantCulture);

                // A database from before the setting: every account, also the id read, answers false.
                await ExecuteAsync("ALTER TABLE users DROP COLUMN shared_data_writer;");
                Assert.False(await userPostgreSQLConverter.GetSharedDataWriterAsync(email));
                Assert.False(await userPostgreSQLConverter.GetSharedDataWriterAsync(email_Owner));
                Assert.False(await userPostgreSQLConverter.GetSharedDataWriterAsync(id_Owner));

                // The migration gives the operator's account the switch and everybody else none.
                Assert.True(await userPostgreSQLConverter.CreateTableAsync());
                Assert.True(await userPostgreSQLConverter.GetSharedDataWriterAsync(email_Owner));
                Assert.False(await userPostgreSQLConverter.GetSharedDataWriterAsync(email));

                // The migration runs again and changes nothing.
                Assert.True(await userPostgreSQLConverter.CreateTableAsync());
                Assert.True(await userPostgreSQLConverter.GetSharedDataWriterAsync(email_Owner));
                Assert.False(await userPostgreSQLConverter.GetSharedDataWriterAsync(email));

                // The operator's start value is given once: switched off means off.
                Assert.True(await userPostgreSQLConverter.SetSharedDataWriterAsync(email_Owner, false));
                Assert.True(await userPostgreSQLConverter.CreateTableAsync());
                Assert.False(await userPostgreSQLConverter.GetSharedDataWriterAsync(email_Owner));

                Assert.Single(await userPostgreSQLConverter.InsertAsync([new User.Classes.User(email_New) { Level = (int)UserLevel.Owner }]));
                Assert.False(await userPostgreSQLConverter.GetSharedDataWriterAsync(email_New));

                // One log entry per successful write, carrying the account and the time.
                List<string> logLines_Before = LogLines();
                Assert.True(await userPostgreSQLConverter.SetSharedDataWriterAsync(email, true));
                List<string> logLines_After = LogLines();
                Assert.Equal(logLines_Before.Count + 1, logLines_After.Count);

                string? logLine = logLines_After.Find(line => !logLines_Before.Contains(line));
                Assert.NotNull(logLine);
                Assert.Contains(email, logLine!);
                Assert.Contains("[INF]", logLine!);
                int separatorIndex = logLine!.IndexOf(" [", StringComparison.Ordinal);
                Assert.True(separatorIndex > 0);
                Assert.True(DateTime.TryParse(logLine!.AsSpan(0, separatorIndex), CultureInfo.CurrentCulture, DateTimeStyles.None, out _));

                // On reads true by e-mail and by account id.
                Assert.True(await userPostgreSQLConverter.GetSharedDataWriterAsync(email));
                Assert.True(await userPostgreSQLConverter.GetSharedDataWriterAsync(id));

                // A missing account and a missing id read false.
                Assert.False(await userPostgreSQLConverter.GetSharedDataWriterAsync(email_Nobody));
                Assert.False(await userPostgreSQLConverter.GetSharedDataWriterAsync(99999999));

                // A database that is never created: a read must not create one, and a database error reads false.
                ConnectionData connectionData_Missing = new(userPostgreSQLConverter_Configured.ConnectionData, database_Missing);
                UserPostgreSQLConverter userPostgreSQLConverter_Missing = new(connectionData_Missing);
                Assert.False(await userPostgreSQLConverter_Missing.GetSharedDataWriterAsync(email));
                Assert.False(await userPostgreSQLConverter_Missing.GetSharedDataWriterAsync(id));

                // No cache: a change is read at once.
                Assert.True(await userPostgreSQLConverter.GetSharedDataWriterAsync(email));
                Assert.True(await userPostgreSQLConverter.SetSharedDataWriterAsync(email, false));
                Assert.False(await userPostgreSQLConverter.GetSharedDataWriterAsync(email));

                // The write changes no other data column, only the row's own stamp. The value under test is
                // stored first, so the write that is measured touches nothing but updated_at.
                Assert.True(await userPostgreSQLConverter.SetSharedDataWriterAsync(email, true));
                string? row_Before = await ScalarAsync($"SELECT (to_jsonb(u) - 'updated_at')::text FROM users u WHERE email = '{email}';");
                string? updatedAt_Before = await ScalarAsync($"SELECT updated_at::text FROM users WHERE email = '{email}';");
                Assert.True(await userPostgreSQLConverter.SetSharedDataWriterAsync(email, true));
                Assert.Equal(row_Before, await ScalarAsync($"SELECT (to_jsonb(u) - 'updated_at')::text FROM users u WHERE email = '{email}';"));
                Assert.NotEqual(updatedAt_Before, await ScalarAsync($"SELECT updated_at::text FROM users WHERE email = '{email}';"));

                User.Classes.User? user = await userPostgreSQLConverter.GetUserByEmailAsync(email);
                Assert.Equal("Ann", user?.FirstName);
                Assert.Equal((int)UserLevel.User, user?.Level);

                // An unknown account cannot be changed and is not brought into being.
                Assert.False(await userPostgreSQLConverter.SetSharedDataWriterAsync(email_Nobody, true));
                Assert.Null(await userPostgreSQLConverter.GetUserByEmailAsync(email_Nobody));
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

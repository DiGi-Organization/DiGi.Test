using DiGi.Core.Enums;
using DiGi.Geometry.Planar.Classes;
using DiGi.GIS.Classes;
using DiGi.GIS.Enums;
using DiGi.GIS.PostgreSQL.Classes;
using DiGi.PostgreSQL.Classes;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace DiGi.GIS.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The scratch county parts of the unreadable-row fact (DiGi.GIS.PostgreSQL#178): one with an unreadable series, one clean, one whose unreadable row cannot even be listed.
        /// </summary>
        private const int countyId_AcquisitionCorrupt_Row = 990621;
        private const int countyId_AcquisitionCorrupt_Clean = 990622;
        private const int countyId_AcquisitionCorrupt_Part = 990623;

        /// <summary>
        /// Real unreadable TOAST data - the production failure of DiGi.GIS.PostgreSQL.UI#53 (<c>XX001 unexpected chunk number … heap_fetch_toast_slice</c>) - no longer costs the acquisition backfill its batch (DiGi.GIS.PostgreSQL#178).
        /// <para>Three scratch parts of three dated series each. In <c>990621</c> the first TOAST chunk of one series is removed with <c>pg_surgery</c>'s <c>heap_force_kill</c>, which reproduces the production message; in <c>990623</c> both the series and the (long, TOASTed) reference of one row are made unreadable, so even the series-free listing fails there. The guard first shows that the unmodified page read (<see cref="OrtoDatasPostgreSQLConverter.PullByPhysicalOrderAsync(NpgsqlConnection?, int, string?, int, int, System.Threading.CancellationToken)"/>) throws the corruption, then that the listing still names the row and the by-id read throws only for it.</para>
        /// <para>The walk itself (<see cref="Modify.UpdateOrtoDatasAcquisitionAsync"/>, no retries) skips exactly that row and writes the other two; the task, at degree 1 and at degree 3, finishes the clean part and the skipped-row part, records <c>990623</c> in <see cref="OrtoDatasAcquisitionUpdateResult.FailedCountyIds"/> and ends as failed with the totals set - with identical counters and acquisition rows in both runs. Skipped when <c>pg_surgery</c> is not available on the test server (it needs a superuser); the extension is dropped again when the fact created it. Medium test (a live database server; the task's default retry delays dominate).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task PostgreSQLOrtoDatasAcquisitionUpdateTask_CorruptRow()
        {
            const string downloadUrlPrefix = "https://xunit.invalid/acq_corrupt/";
            const string referencePrefix = "XUNIT-CORRUPT-";

            int[] countyIds = [countyId_AcquisitionCorrupt_Row, countyId_AcquisitionCorrupt_Clean, countyId_AcquisitionCorrupt_Part];

            (_, ConnectionData connectionData_Storage) = TestConnectionDatas();

            await using NpgsqlConnection? npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_Storage);
            Assert.NotNull(npgsqlConnection);
            await npgsqlConnection.OpenAsync();

            bool available;
            bool installed;
            await using (NpgsqlCommand npgsqlCommand = new("SELECT count(*) FILTER (WHERE name = 'pg_surgery') > 0, count(*) FILTER (WHERE name = 'pg_surgery' AND installed_version IS NOT NULL) > 0, (SELECT rolsuper FROM pg_roles WHERE rolname = current_user) FROM pg_available_extensions;", npgsqlConnection))
            await using (NpgsqlDataReader npgsqlDataReader = await npgsqlCommand.ExecuteReaderAsync())
            {
                Assert.True(await npgsqlDataReader.ReadAsync());
                available = npgsqlDataReader.GetBoolean(0) && npgsqlDataReader.GetBoolean(2);
                installed = npgsqlDataReader.GetBoolean(1);
            }

            Skip.If(!available, "pg_surgery (and a superuser) is needed on the storage test server to make a TOAST value unreadable.");

            Assert.True(await npgsqlConnection.TableAsync_OrtoSheet());
            Assert.True(await npgsqlConnection.TableAsync_OrtoDatas());

            OrtoSheetPostgreSQLConverter ortoSheetPostgreSQLConverter = new(connectionData_Storage);
            OrtoDatasPostgreSQLConverter ortoDatasPostgreSQLConverter = new(connectionData_Storage);
            GISPostgreSQLConverterManager gISPostgreSQLConverterManager = new();
            Assert.True(gISPostgreSQLConverterManager.Add(ortoSheetPostgreSQLConverter));
            Assert.True(gISPostgreSQLConverterManager.Add(ortoDatasPostgreSQLConverter));

            byte[] bytes = File.ReadAllBytes(Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), "OrtoImage_Warszawa_2023_Content.jpg")!);

            // The long reference of the row that cannot even be listed: random hex does not compress, so with the
            // series it pushes the row over the TOAST threshold and is stored out of line, yet it still fits the
            // (county_id, reference) index.
            string reference_Long = referencePrefix + string.Concat(Enumerable.Range(0, 70).Select(x => Guid.NewGuid().ToString("N")));

            await CleanupAsync();
            try
            {
                if (!installed)
                {
                    await ExecuteAsync(npgsqlConnection, "CREATE EXTENSION IF NOT EXISTS pg_surgery;");
                }

                Polygon2D polygon2D = new([new Point2D(79500, 79500), new Point2D(81500, 79500), new Point2D(81500, 81500), new Point2D(79500, 81500)]);
                OrtoSheet ortoSheet = new("XUNIT-CORRUPT", "SkorowidzOrtofomapy2007", 2007, new DateTimeOffset(2007, 1, 1, 0, 0, 0, TimeSpan.Zero), OrtoDatePrecision.Year, 0.5, OrtoColorMode.RGB, "Zdj. cyfrowe", "PL-1992", null, null, true, downloadUrlPrefix + "2007", null, null, polygon2D, OrtoType.Standard, null);
                Assert.Equal(1L, await ortoSheetPostgreSQLConverter.UpdateAsync([ortoSheet]));

                Dictionary<string, long> ids = [];
                foreach (int countyId in countyIds)
                {
                    Assert.True(await npgsqlConnection.TableAsync_OrtoDatas_Partition(countyId));

                    foreach (string suffix in new string[] { "A", "B", "C" })
                    {
                        string reference = countyId == countyId_AcquisitionCorrupt_Part && suffix == "B" ? reference_Long : $"{referencePrefix}{countyId}-{suffix}";
                        GIS.Classes.OrtoDatas ortoDatas = new(reference, [new OrtoData(new DateTime(2006, 1, 1), bytes, 2, new Point2D(80500 - 128, 80500 + 128))]);
                        await using NpgsqlCommand npgsqlCommand = new($"INSERT INTO {Constants.TableName.OrtoDatas} (county_id, reference, object, min_x, min_y, max_x, max_y) VALUES (@county_id, @reference, @object, 80372, 80372, 80628, 80628) RETURNING id;", npgsqlConnection);
                        npgsqlCommand.Parameters.Add(new NpgsqlParameter("county_id", NpgsqlDbType.Integer) { Value = countyId });
                        npgsqlCommand.Parameters.Add(new NpgsqlParameter("reference", NpgsqlDbType.Text) { Value = reference });
                        npgsqlCommand.Parameters.Add(new NpgsqlParameter("object", NpgsqlDbType.Jsonb) { Value = ortoDatas.ToJsonObject()!.ToJsonString() });
                        ids[$"{countyId}-{suffix}"] = System.Convert.ToInt64(await npgsqlCommand.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
                    }
                }

                await KillFirstChunkAsync(countyId_AcquisitionCorrupt_Row, ids[$"{countyId_AcquisitionCorrupt_Row}-B"], "object");
                await KillFirstChunkAsync(countyId_AcquisitionCorrupt_Part, ids[$"{countyId_AcquisitionCorrupt_Part}-B"], "object");
                await KillFirstChunkAsync(countyId_AcquisitionCorrupt_Part, ids[$"{countyId_AcquisitionCorrupt_Part}-B"], "reference");

                // The guard: the unmodified page read fails on the production error class ...
                PostgresException postgresException_Page = await Assert.ThrowsAsync<PostgresException>(() => OrtoDatasPostgreSQLConverter.PullByPhysicalOrderAsync(npgsqlConnection, countyId_AcquisitionCorrupt_Row, null, 100));
                Assert.Equal(PostgresErrorCodes.DataCorrupted, postgresException_Page.SqlState);
                Assert.Contains("chunk number", postgresException_Page.MessageText, StringComparison.Ordinal);
                Assert.True(postgresException_Page.IsDataCorrupted());

                // Npgsql breaks the connection on an error that arrives while rows stream - the reason the walk reopens
                // its read connection after every unreadable read.
                Assert.Equal(System.Data.ConnectionState.Broken, npgsqlConnection.FullState);
                await ReopenAsync();

                // ... while the listing still names every row, and only the damaged row fails to read by id.
                (List<KeyValuePair<long, string>>? references, string? position) = await OrtoDatasPostgreSQLConverter.PullReferencesByPhysicalOrderAsync(npgsqlConnection, countyId_AcquisitionCorrupt_Row, null, 100);
                Assert.NotNull(references);
                Assert.Equal(string.Empty, position);
                Assert.Equal([$"{referencePrefix}{countyId_AcquisitionCorrupt_Row}-A", $"{referencePrefix}{countyId_AcquisitionCorrupt_Row}-B", $"{referencePrefix}{countyId_AcquisitionCorrupt_Row}-C"], references.Select(x => x.Value).Order(StringComparer.Ordinal).ToList());
                Assert.NotNull(await OrtoDatasPostgreSQLConverter.GetOrtoDatasByIdAsync(npgsqlConnection, countyId_AcquisitionCorrupt_Row, ids[$"{countyId_AcquisitionCorrupt_Row}-A"]));
                Assert.True((await Assert.ThrowsAsync<PostgresException>(() => OrtoDatasPostgreSQLConverter.GetOrtoDatasByIdAsync(npgsqlConnection, countyId_AcquisitionCorrupt_Row, ids[$"{countyId_AcquisitionCorrupt_Row}-B"]))).IsDataCorrupted());
                await ReopenAsync();
                Assert.Null(await OrtoDatasPostgreSQLConverter.GetOrtoDatasByIdAsync(npgsqlConnection, countyId_AcquisitionCorrupt_Row, long.MaxValue));

                // The listing of the third part fails too: that part can only be recorded, not walked.
                Assert.True((await Assert.ThrowsAsync<PostgresException>(() => OrtoDatasPostgreSQLConverter.PullReferencesByPhysicalOrderAsync(npgsqlConnection, countyId_AcquisitionCorrupt_Part, null, 100))).IsDataCorrupted());
                await ReopenAsync();

                // The walk without retries: exactly the damaged row is skipped, the other two are written.
                OrtoDatasAcquisitionUpdateResult? result_Walk = await ortoDatasPostgreSQLConverter.UpdateOrtoDatasAcquisitionAsync(ortoSheetPostgreSQLConverter, [countyId_AcquisitionCorrupt_Row], 2012, retryCount: 0);
                Assert.NotNull(result_Walk);
                Assert.Equal(1, result_Walk.Skipped);
                Assert.Equal(2, result_Walk.Rows);
                Assert.Equal(2, result_Walk.Changed);
                Assert.Equal(2, result_Walk.Dated);
                Assert.Null(result_Walk.FailedCountyIds);
                await DropAcquisitionPartitionsAsync();

                // The task, one part after another and then three at once.
                OrtoDatasAcquisitionUpdateResult result_Sequential = await RunAsync(1);
                List<string> rows_Sequential = await SnapshotAsync();
                await DropAcquisitionPartitionsAsync();

                OrtoDatasAcquisitionUpdateResult result_Parallel = await RunAsync(3);
                List<string> rows_Parallel = await SnapshotAsync();

                foreach (OrtoDatasAcquisitionUpdateResult result in new OrtoDatasAcquisitionUpdateResult[] { result_Sequential, result_Parallel })
                {
                    Assert.Equal(1, result.Skipped);
                    Assert.Equal(5, result.Rows);
                    Assert.Equal(5, result.Changed);
                    Assert.Equal(5, result.Dated);
                    Assert.Equal([countyId_AcquisitionCorrupt_Part], result.FailedCountyIds!);

                    // The new members survive JSON and the copy constructor (Coding - Serialization.md).
                    Core.xUnit.Query.SerializationCheck(result);
                    OrtoDatasAcquisitionUpdateResult result_Copy = new(result);
                    Assert.Equal(result.Skipped, result_Copy.Skipped);
                    Assert.Equal(result.FailedCountyIds!, result_Copy.FailedCountyIds!);
                }

                // Rows of the clean part and the two readable rows of the damaged part; nothing of the damaged row.
                Assert.Equal(5, rows_Sequential.Count);
                Assert.DoesNotContain(rows_Sequential, x => x.Contains($"{referencePrefix}{countyId_AcquisitionCorrupt_Row}-B", StringComparison.Ordinal));
                Assert.Equal(rows_Sequential, rows_Parallel);
            }
            finally
            {
                // A failed assertion may have left the connection broken; the cleanup must still run.
                await ReopenAsync();
                await CleanupAsync();
                if (!installed)
                {
                    await ExecuteAsync(npgsqlConnection, "DROP EXTENSION IF EXISTS pg_surgery;");
                }
            }

            async Task ReopenAsync()
            {
                if (npgsqlConnection.State != System.Data.ConnectionState.Open)
                {
                    await npgsqlConnection.CloseAsync();
                    await npgsqlConnection.OpenAsync();
                }
            }

            async Task<OrtoDatasAcquisitionUpdateResult> RunAsync(int maxDegreeOfParallelism)
            {
                PostgreSQLOrtoDatasAcquisitionUpdateTask postgreSQLOrtoDatasAcquisitionUpdateTask = new(gISPostgreSQLConverterManager)
                {
                    PostgreSQLOrtoDatasAcquisitionUpdateOptions = new PostgreSQLOrtoDatasAcquisitionUpdateOptions() { CountyIds = [.. countyIds], LastYear = 2012, MaxDegreeOfParallelism = maxDegreeOfParallelism }
                };

                await CoreBackgroundTaskStart(postgreSQLOrtoDatasAcquisitionUpdateTask);

                // Failed, not stopped early: the totals of the finished parts are set.
                Assert.Equal(BackgroundTaskStatus.Failed, postgreSQLOrtoDatasAcquisitionUpdateTask.BackgroundTaskStatus);
                Assert.NotNull(postgreSQLOrtoDatasAcquisitionUpdateTask.OrtoDatasAcquisitionUpdateResult);
                return postgreSQLOrtoDatasAcquisitionUpdateTask.OrtoDatasAcquisitionUpdateResult;
            }

            async Task KillFirstChunkAsync(int countyId, long id, string column)
            {
                string tableName = $"{Constants.TableName.OrtoDatas}_{countyId}";

                await using NpgsqlCommand npgsqlCommand = new($"SELECT (SELECT reltoastrelid::regclass::text FROM pg_class WHERE oid = '{tableName}'::regclass), pg_column_toast_chunk_id({column}) FROM {tableName} WHERE id = {id};", npgsqlConnection);
                string? toastName;
                long? chunkId;
                await using (NpgsqlDataReader npgsqlDataReader = await npgsqlCommand.ExecuteReaderAsync())
                {
                    Assert.True(await npgsqlDataReader.ReadAsync());
                    toastName = npgsqlDataReader.GetString(0);
                    chunkId = npgsqlDataReader.IsDBNull(1) ? null : System.Convert.ToInt64(npgsqlDataReader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture);
                }

                // A value stored inline could not be damaged this way - the fixture would pass vacuously.
                Assert.NotNull(chunkId);
                await ExecuteAsync(npgsqlConnection, $"SELECT heap_force_kill('{toastName}'::regclass, ARRAY(SELECT ctid FROM {toastName} WHERE chunk_id = {chunkId} AND chunk_seq = 0));");
            }

            async Task<List<string>> SnapshotAsync()
            {
                List<string> rows = [];
                foreach (int countyId in countyIds)
                {
                    await using NpgsqlCommand npgsqlCommand = new($"SELECT reference, year, date_precision FROM {Constants.TableName.OrtoDataAcquisition}_{countyId} ORDER BY reference, year;", npgsqlConnection);
                    await using NpgsqlDataReader npgsqlDataReader = await npgsqlCommand.ExecuteReaderAsync();
                    while (await npgsqlDataReader.ReadAsync())
                    {
                        rows.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{countyId}|{npgsqlDataReader.GetString(0)}|{npgsqlDataReader.GetInt32(1)}|{npgsqlDataReader.GetInt16(2)}"));
                    }
                }

                return rows;
            }

            async Task DropAcquisitionPartitionsAsync()
            {
                foreach (int countyId in countyIds)
                {
                    await ExecuteAsync(npgsqlConnection, $"DROP TABLE IF EXISTS {Constants.TableName.OrtoDataAcquisition}_{countyId};");
                }
            }

            async Task CleanupAsync()
            {
                // Dropping the partitions, never deleting by reference: a damaged reference cannot be compared.
                foreach (int countyId in countyIds)
                {
                    await ExecuteAsync(npgsqlConnection, $"DROP TABLE IF EXISTS {Constants.TableName.OrtoDatas}_{countyId};");
                }

                await DropAcquisitionPartitionsAsync();
                await ExecuteAsync(npgsqlConnection, $"DELETE FROM {Constants.TableName.OrtoSheet} WHERE download_url LIKE '{downloadUrlPrefix}%';");
            }
        }
    }
}

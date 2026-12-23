using DiGi.Analytical.Building.Enums;
using DiGi.GIS.PostgreSQL.Classes;
using DiGi.PostgreSQL.Classes;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using BuildingModelRow = DiGi.GIS.PostgreSQL.Classes.BuildingModel;

namespace DiGi.GIS.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Measures what a backfill of <c>content_hash</c> costs, before one is written (DiGi.GIS.PostgreSQL#186): whole county parts of the component building model table are read from the development Storage database, in a read only session, with the read and the hashing timed apart, and the column is then written on a copy of those rows in the storage test database, with the growth of the table and of the write-ahead log.
        /// <para>The figures describe those two databases, never the deployed estate. They go to the reports directory. The write-ahead log position is that of the whole server, so other work on it at the time is counted too.</para>
        /// <para>Long test: it needs <c>GIS_PostgreSQL_Storage.conf</c> copied beside the test assembly and is skipped without it (<c>Coding - PostgreSQL.md</c> §6).</para>
        /// </summary>
        [LongSkippableFact]
        public async Task BuildingModelContentHash_Backfill()
        {
            (_, ConnectionData connectionData_Test) = TestConnectionDatas();

            ConnectionData? connectionData_Source = TestConnectionData(Constants.FileName.PostgreSQL_Storage);
            Skip.If(connectionData_Source is null, $"{Constants.FileName.PostgreSQL_Storage} is needed beside the test assembly.");
            Skip.IfNot(DiGi.PostgreSQL.Query.IsAvailable(connectionData_Source!), "The source database is not reachable.");

            BuildingModelPostgreSQLConverter buildingModelPostgreSQLConverter = new(connectionData_Source, BuildingModelDetailLevel.Component);
            string tableName_Source = buildingModelPostgreSQLConverter.TableName;

            await using NpgsqlConnection npgsqlConnection_Source = await OpenAsync(connectionData_Source!);
            await ExecuteAsync(npgsqlConnection_Source, "SET SESSION CHARACTERISTICS AS TRANSACTION READ ONLY;");

            Skip.If(await ScalarAsync(npgsqlConnection_Source, $"SELECT to_regclass('{tableName_Source}')::text;") is null, $"{tableName_Source} does not exist in the source database.");

            // Counted, not taken from pg_class: a development partition that was never analysed reports no row estimate.
            List<(int CountyId, long Rows)> countyParts_Filled = [];
            await using (NpgsqlCommand npgsqlCommand = new($"SELECT county_id, count(*) FROM {tableName_Source} GROUP BY county_id ORDER BY count(*) DESC, county_id;", npgsqlConnection_Source))
            {
                npgsqlCommand.CommandTimeout = 600;

                await using NpgsqlDataReader npgsqlDataReader = await npgsqlCommand.ExecuteReaderAsync();
                while (await npgsqlDataReader.ReadAsync())
                {
                    countyParts_Filled.Add((npgsqlDataReader.GetInt32(0), npgsqlDataReader.GetInt64(1)));
                }
            }

            Skip.If(countyParts_Filled.Count == 0, $"{tableName_Source} holds no rows.");

            // Whole parts: the largest one within the cap, the median one and one more between them.
            const long rows_Max = 60000;
            List<(int CountyId, long Rows)> countyParts_Measured =
            [
                .. new (int CountyId, long Rows)[]
                {
                    countyParts_Filled.FirstOrDefault(x => x.Rows <= rows_Max, countyParts_Filled[^1]),
                    countyParts_Filled[countyParts_Filled.Count / 4],
                    countyParts_Filled[countyParts_Filled.Count / 2]
                }.DistinctBy(x => x.CountyId)
            ];

            StringBuilder stringBuilder = new();
            void Line(FormattableString formattableString)
            {
                stringBuilder.AppendLine(formattableString.ToString(CultureInfo.InvariantCulture));
            }

            long size_Source = (long)(await ScalarAsync(npgsqlConnection_Source, PartitionedSizeText(tableName_Source, "pg_total_relation_size")))!;
            Line($"Source: development database '{connectionData_Source!.Database}' on {connectionData_Source.Host}, table {tableName_Source}, read only.");
            Line($"Source table: {countyParts_Filled.Count} county parts with rows, {countyParts_Filled.Sum(x => x.Rows)} rows, {size_Source / 1048576.0:F1} MB with indexes and TOAST.");
            Line($"Test: database '{connectionData_Test.Database}' on {connectionData_Test.Host}.");

            string tableName = $"scratch_building_model_{Guid.NewGuid():N}";
            await using NpgsqlConnection npgsqlConnection = await OpenAsync(connectionData_Test);
            try
            {
                Assert.True(await npgsqlConnection.TableAsync_Building2DReferencedObject(tableName));

                Dictionary<(int CountyId, string UniqueId), string?> contentHashes = [];
                Stopwatch stopwatch_Read = new();
                Stopwatch stopwatch_Hash = new();
                long rows = 0;
                long characters = 0;

                foreach ((int countyId, long rows_Counted) in countyParts_Measured)
                {
                    Assert.True(await npgsqlConnection.TableAsync_Building2DReferencedObject_Partition(tableName, countyId));

                    long rows_Part = 0;
                    TimeSpan read_Before = stopwatch_Read.Elapsed;
                    TimeSpan hash_Before = stopwatch_Hash.Elapsed;

                    stopwatch_Read.Start();
                    long? id_Max = await buildingModelPostgreSQLConverter.GetMaxIdAsync(npgsqlConnection_Source, countyId, 600);
                    stopwatch_Read.Stop();
                    Assert.NotNull(id_Max);

                    long id_After = 0;
                    while (true)
                    {
                        stopwatch_Read.Start();
                        List<BuildingModelRow>? page = await buildingModelPostgreSQLConverter.GetItemsByIdRangeAsync(npgsqlConnection_Source, countyId, id_After, id_Max.Value, 500, 600);
                        stopwatch_Read.Stop();
                        Assert.NotNull(page);
                        if (page.Count == 0)
                        {
                            break;
                        }

                        id_After = page[^1].Id;

                        stopwatch_Hash.Start();
                        List<string?> contentHashes_Page = [.. page.Select(x => x.Object.BuildingModelContentHash())];
                        stopwatch_Hash.Stop();

                        await using NpgsqlBinaryImporter npgsqlBinaryImporter = await npgsqlConnection.BeginBinaryImportAsync($"COPY {tableName} (county_id, unique_id, reference, object) FROM STDIN (FORMAT BINARY)");
                        for (int i = 0; i < page.Count; i++)
                        {
                            string json = page[i].Object!.ToJsonString();
                            characters += json.Length;
                            contentHashes[(countyId, page[i].UniqueId!)] = contentHashes_Page[i];

                            await npgsqlBinaryImporter.StartRowAsync();
                            await npgsqlBinaryImporter.WriteAsync(countyId, NpgsqlDbType.Integer);
                            await npgsqlBinaryImporter.WriteAsync(page[i].UniqueId!, NpgsqlDbType.Text);
                            await npgsqlBinaryImporter.WriteAsync(page[i].Reference!, NpgsqlDbType.Text);
                            await npgsqlBinaryImporter.WriteAsync(json, NpgsqlDbType.Jsonb);
                        }

                        await npgsqlBinaryImporter.CompleteAsync();
                        rows_Part += page.Count;
                    }

                    rows += rows_Part;
                    Line($"County part {countyId}: {rows_Part} rows ({rows_Counted} counted), read {(stopwatch_Read.Elapsed - read_Before).TotalSeconds:F1} s, hash {(stopwatch_Hash.Elapsed - hash_Before).TotalSeconds:F1} s.");
                }

                Assert.True(rows > 0);

                Line($"Total: {rows} rows, {characters / (double)rows / 1024:F1} KB of JSON per row, {contentHashes.Count(x => x.Value is null)} rows without a hash.");
                Line($"Read (query, transfer and JSON parse, 500 rows a page): {stopwatch_Read.Elapsed.TotalSeconds:F1} s, {stopwatch_Read.Elapsed.TotalMilliseconds / rows:F2} ms per row.");
                Line($"Hash (one thread): {stopwatch_Hash.Elapsed.TotalSeconds:F1} s, {stopwatch_Hash.Elapsed.TotalMilliseconds / rows:F2} ms per row.");

                await MeasureContentHashWriteAsync(npgsqlConnection, tableName, contentHashes, stringBuilder);
            }
            finally
            {
                await ExecuteAsync(npgsqlConnection, $"DROP TABLE IF EXISTS {tableName};");

                string? directory = Core.xUnit.Query.ReportsDirectory(Assembly.GetExecutingAssembly());
                Assert.NotNull(directory);
                File.WriteAllText(Path.Combine(directory, "BuildingModelContentHash_Backfill.txt"), stringBuilder.ToString());
            }
        }

        /// <summary>
        /// Measures the parts of a <c>content_hash</c> backfill on synthetic rows of the storage test database alone, for a machine whose development database holds no building models (DiGi.GIS.PostgreSQL#186): copies of one fixture building model are read back by the converter's keyset paging, hashed, and the column written on them, with the growth of the table and of the write-ahead log.
        /// <para>One small model copied many times: the per row figures grow with the size of a model, which the report states, and say nothing about how long a model of the deployed estate takes. The write-ahead log position is that of the whole server.</para>
        /// <para>Long test (a live database server).</para>
        /// </summary>
        [LongSkippableFact]
        public async Task BuildingModelContentHash_Backfill_Synthetic()
        {
            (_, ConnectionData connectionData_Test) = TestConnectionDatas();

            const int count = 20000;

            StringBuilder stringBuilder = new();
            ScratchBuildingModelPostgreSQLConverter scratchConverter = new(connectionData_Test);
            string tableName = scratchConverter.TableName;
            try
            {
                await using NpgsqlConnection npgsqlConnection = await OpenAsync(connectionData_Test);

                BuildingModelRow buildingModelRow = ScratchBuildingModelRow(BuildingModel_55417(), countyId_ContentHash_A);
                string json = buildingModelRow.Object!.ToJsonString();

                Assert.True(await npgsqlConnection.TableAsync_Building2DReferencedObject(tableName));
                Assert.True(await npgsqlConnection.TableAsync_Building2DReferencedObject_Partition(tableName, countyId_ContentHash_A));

                await using (NpgsqlCommand npgsqlCommand = new($"INSERT INTO {tableName} (county_id, unique_id, reference, object) SELECT {countyId_ContentHash_A}, 'synthetic-' || i, 'synthetic-' || i, @object::jsonb FROM generate_series(1, {count}) AS i;", npgsqlConnection))
                {
                    npgsqlCommand.CommandTimeout = 600;
                    npgsqlCommand.Parameters.AddWithValue("object", json);
                    Assert.Equal(count, await npgsqlCommand.ExecuteNonQueryAsync());
                }

                Dictionary<(int CountyId, string UniqueId), string?> contentHashes = [];
                Stopwatch stopwatch_Read = new();
                Stopwatch stopwatch_Hash = new();

                stopwatch_Read.Start();
                long? id_Max = await scratchConverter.GetMaxIdAsync(npgsqlConnection, countyId_ContentHash_A, 600);
                stopwatch_Read.Stop();
                Assert.NotNull(id_Max);

                long id_After = 0;
                while (true)
                {
                    stopwatch_Read.Start();
                    List<BuildingModelRow>? page = await scratchConverter.GetItemsByIdRangeAsync(npgsqlConnection, countyId_ContentHash_A, id_After, id_Max.Value, 500, 600);
                    stopwatch_Read.Stop();
                    Assert.NotNull(page);
                    if (page.Count == 0)
                    {
                        break;
                    }

                    id_After = page[^1].Id;

                    stopwatch_Hash.Start();
                    List<string?> contentHashes_Page = [.. page.Select(x => x.Object.BuildingModelContentHash())];
                    stopwatch_Hash.Stop();

                    for (int i = 0; i < page.Count; i++)
                    {
                        contentHashes[(countyId_ContentHash_A, page[i].UniqueId!)] = contentHashes_Page[i];
                    }
                }

                Assert.Equal(count, contentHashes.Count);

                stringBuilder.AppendLine(FormattableString.Invariant($"SYNTHETIC rows in test database '{connectionData_Test.Database}' on {connectionData_Test.Host}: {count} copies of one fixture building model, {json.Length / 1024.0:F1} KB of JSON each."));
                stringBuilder.AppendLine(FormattableString.Invariant($"Read (query, transfer and JSON parse, 500 rows a page): {stopwatch_Read.Elapsed.TotalSeconds:F1} s, {stopwatch_Read.Elapsed.TotalMilliseconds / count:F2} ms per row."));
                stringBuilder.AppendLine(FormattableString.Invariant($"Hash (one thread): {stopwatch_Hash.Elapsed.TotalSeconds:F1} s, {stopwatch_Hash.Elapsed.TotalMilliseconds / count:F2} ms per row."));

                await MeasureContentHashWriteAsync(npgsqlConnection, tableName, contentHashes, stringBuilder);
            }
            finally
            {
                await DropAsync(scratchConverter);

                string? directory = Core.xUnit.Query.ReportsDirectory(Assembly.GetExecutingAssembly());
                Assert.NotNull(directory);
                File.WriteAllText(Path.Combine(directory, "BuildingModelContentHash_Backfill_Synthetic.txt"), stringBuilder.ToString());
            }
        }

        private static async Task MeasureContentHashWriteAsync(NpgsqlConnection npgsqlConnection, string tableName, Dictionary<(int CountyId, string UniqueId), string?> contentHashes, StringBuilder stringBuilder)
        {
            Assert.True(await npgsqlConnection.ColumnAsync_ContentHash(tableName));
            await ExecuteAsync(npgsqlConnection, $"VACUUM (ANALYZE) {tableName};");
            await ExecuteAsync(npgsqlConnection, "CHECKPOINT;");

            List<(int CountyId, long Id, string UniqueId)> keys = [];
            await using (NpgsqlCommand npgsqlCommand = new($"SELECT county_id, id, unique_id FROM {tableName} ORDER BY county_id, id;", npgsqlConnection))
            await using (NpgsqlDataReader npgsqlDataReader = await npgsqlCommand.ExecuteReaderAsync())
            {
                while (await npgsqlDataReader.ReadAsync())
                {
                    keys.Add((npgsqlDataReader.GetInt32(0), npgsqlDataReader.GetInt64(1), npgsqlDataReader.GetString(2)));
                }
            }

            double size_Stored = System.Convert.ToDouble(await ScalarAsync(npgsqlConnection, $"SELECT avg(pg_column_size(object)) FROM {tableName};"), CultureInfo.InvariantCulture);
            long size_Before = (long)(await ScalarAsync(npgsqlConnection, PartitionedSizeText(tableName, "pg_total_relation_size")))!;
            long size_Heap_Before = (long)(await ScalarAsync(npgsqlConnection, PartitionedSizeText(tableName, "pg_relation_size")))!;
            string lsn_Before = (string)(await ScalarAsync(npgsqlConnection, "SELECT pg_current_wal_lsn()::text;"))!;

            Stopwatch stopwatch_Write = Stopwatch.StartNew();
            foreach ((int CountyId, long Id, string UniqueId)[] chunk in keys.Chunk(1000))
            {
                await using NpgsqlBatch npgsqlBatch = new(npgsqlConnection);
                npgsqlBatch.Timeout = 600;
                foreach ((int countyId, long id, string uniqueId) in chunk)
                {
                    NpgsqlBatchCommand npgsqlBatchCommand = new($"UPDATE {tableName} SET content_hash = @content_hash WHERE county_id = @county_id AND id = @id;");
                    npgsqlBatchCommand.Parameters.Add(new NpgsqlParameter("content_hash", NpgsqlDbType.Text) { Value = (object?)contentHashes[(countyId, uniqueId)] ?? DBNull.Value });
                    npgsqlBatchCommand.Parameters.Add(new NpgsqlParameter("county_id", NpgsqlDbType.Integer) { Value = countyId });
                    npgsqlBatchCommand.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Bigint) { Value = id });
                    npgsqlBatch.BatchCommands.Add(npgsqlBatchCommand);
                }

                await npgsqlBatch.ExecuteNonQueryAsync();
            }

            stopwatch_Write.Stop();

            long walBytes = System.Convert.ToInt64(await ScalarAsync(npgsqlConnection, $"SELECT pg_wal_lsn_diff(pg_current_wal_lsn(), '{lsn_Before}'::pg_lsn);"), CultureInfo.InvariantCulture);
            long size_After = (long)(await ScalarAsync(npgsqlConnection, PartitionedSizeText(tableName, "pg_total_relation_size")))!;
            long size_Heap_After = (long)(await ScalarAsync(npgsqlConnection, PartitionedSizeText(tableName, "pg_relation_size")))!;
            Assert.Equal(0L, await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM {tableName} WHERE content_hash IS NULL;"));

            stringBuilder.AppendLine(FormattableString.Invariant($"Stored size of object in the test database: {size_Stored:F0} bytes per row on average."));
            stringBuilder.AppendLine(FormattableString.Invariant($"Write of content_hash on the copy (1000 rows a transaction): {stopwatch_Write.Elapsed.TotalSeconds:F1} s, {stopwatch_Write.Elapsed.TotalMilliseconds / keys.Count:F3} ms per row."));
            stringBuilder.AppendLine(FormattableString.Invariant($"Copy size with indexes and TOAST: {size_Before / 1048576.0:F1} MB before, {size_After / 1048576.0:F1} MB after (+{(size_After - size_Before) / 1048576.0:F1} MB); main fork alone {size_Heap_Before / 1048576.0:F1} MB before, {size_Heap_After / 1048576.0:F1} MB after."));
            stringBuilder.AppendLine(FormattableString.Invariant($"Write-ahead log during the write: {walBytes / 1048576.0:F1} MB, {walBytes / (double)keys.Count:F0} bytes per row."));
        }

        private static string PartitionedSizeText(string tableName, string function)
        {
            return $"SELECT COALESCE(sum({function}(inhrelid)), 0)::bigint FROM pg_inherits WHERE inhparent = to_regclass('{tableName}');";
        }
    }
}

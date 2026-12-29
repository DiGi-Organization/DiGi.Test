using DiGi.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using BuildingModelRow = DiGi.GIS.PostgreSQL.Classes.BuildingModel;

namespace DiGi.GIS.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies on the throwaway storage test database that two writers adding <c>input_hash</c> to a solar radiation table of the old shape at once do not deadlock: the column is added before any statement that leaves a shared lock on the table (DiGi.GIS.PostgreSQL#186).
        /// <para>The other writer is played by a transaction holding the shared lock an index statement takes, which then adds the column itself.</para>
        /// <para>Medium test (a live database server).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task TableAsync_BuildingSolarRadiation_ConcurrentMigration()
        {
            (_, ConnectionData connectionData_Storage) = TestConnectionDatas();

            string tableName = Constants.TableName.BuildingSolarRadiation;

            await using NpgsqlConnection npgsqlConnection = await OpenAsync(connectionData_Storage);
            await using NpgsqlConnection npgsqlConnection_Other = await OpenAsync(connectionData_Storage);
            Assert.True(await npgsqlConnection.TableAsync_BuildingSolarRadiation());
            try
            {
                await ExecuteAsync(npgsqlConnection, $"ALTER TABLE {tableName} DROP COLUMN input_hash;");

                await using NpgsqlTransaction npgsqlTransaction = await npgsqlConnection_Other.BeginTransactionAsync();
                await ExecuteAsync(npgsqlConnection_Other, $"LOCK TABLE {tableName} IN SHARE MODE;");

                Task<bool> task = npgsqlConnection.TableAsync_BuildingSolarRadiation();

                // Until the writer under test waits for the table.
                await using (NpgsqlConnection npgsqlConnection_Observer = await OpenAsync(connectionData_Storage))
                {
                    DateTime dateTime_Limit = DateTime.UtcNow.AddSeconds(10);
                    while ((long)(await ScalarAsync(npgsqlConnection_Observer, $"SELECT count(*) FROM pg_locks WHERE NOT granted AND relation = to_regclass('{tableName}');"))! == 0)
                    {
                        Assert.True(DateTime.UtcNow < dateTime_Limit, "The writer never waited for the table.");
                        await Task.Delay(20);
                    }
                }

                await ExecuteAsync(npgsqlConnection_Other, $"ALTER TABLE {tableName} ADD COLUMN IF NOT EXISTS input_hash TEXT;");
                await npgsqlTransaction.CommitAsync();

                Assert.True(await task);
                Assert.True(await HasColumnAsync(npgsqlConnection, tableName, "input_hash"));
            }
            finally
            {
                await ExecuteAsync(npgsqlConnection_Other, $"ALTER TABLE {tableName} ADD COLUMN IF NOT EXISTS input_hash TEXT;");
            }
        }

        /// <summary>
        /// Verifies on the throwaway storage test database that <c>UpdateObjectPropertiesAsync</c> throws when the <c>content_hash</c> column cannot be added inside the caller's transaction: that transaction is then aborted, and an answer of "nothing updated" would let the caller commit it and report the rows as gone (DiGi.GIS.PostgreSQL#186).
        /// <para>Medium test (a live database server): it writes a scratch table and drops it in <c>finally</c>.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task UpdateObjectPropertiesAsync_ColumnNotAdded()
        {
            (_, ConnectionData connectionData_Storage) = TestConnectionDatas();

            ScratchBuildingModelPostgreSQLConverter scratchConverter = new(connectionData_Storage);
            try
            {
                await using NpgsqlConnection npgsqlConnection = await OpenAsync(connectionData_Storage);
                await using NpgsqlConnection npgsqlConnection_Other = await OpenAsync(connectionData_Storage);
                string tableName = scratchConverter.TableName;

                BuildingModelRow buildingModelRow = ScratchBuildingModelRow(BuildingModel_55417(), countyId_ContentHash_A);
                Assert.True(await npgsqlConnection.TableAsync_Building2DReferencedObject(tableName));

                // A reader that keeps the table busy, so the column cannot be added in time.
                await using NpgsqlTransaction npgsqlTransaction_Other = await npgsqlConnection_Other.BeginTransactionAsync();
                await ExecuteAsync(npgsqlConnection_Other, $"LOCK TABLE {tableName} IN ACCESS SHARE MODE;");

                await using (NpgsqlTransaction npgsqlTransaction = await npgsqlConnection.BeginTransactionAsync())
                {
                    await Assert.ThrowsAsync<InvalidOperationException>(() => scratchConverter.UpdateObjectPropertiesAsync(npgsqlConnection, npgsqlTransaction, countyId_ContentHash_A, "BuildingInformation", [new KeyValuePair<long, JsonNode?>(1L, ScratchBuildingInformation(buildingModelRow, 50.5))], commandTimeout: 1));
                }

                await npgsqlTransaction_Other.RollbackAsync();
            }
            finally
            {
                await DropAsync(scratchConverter);
            }
        }
    }
}

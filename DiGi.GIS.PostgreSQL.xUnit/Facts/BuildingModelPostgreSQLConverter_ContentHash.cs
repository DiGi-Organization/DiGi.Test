using DiGi.GIS.Analytical.Enums;
using DiGi.PostgreSQL.Classes;
using Npgsql;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using BuildingModelRow = DiGi.GIS.PostgreSQL.Classes.BuildingModel;

namespace DiGi.GIS.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The first scratch county part of the building model content hash facts.
        /// </summary>
        private const int countyId_ContentHash_A = 999010;

        /// <summary>
        /// The second scratch county part of the building model content hash facts.
        /// </summary>
        private const int countyId_ContentHash_B = 999011;

        /// <summary>
        /// Verifies on the throwaway storage test database that the building model upsert writes <c>content_hash</c> with the object: the column holds <c>Query.BuildingModelContentHash</c> of the object read back, a re-import of the same building - the same row written again, or a rebuilt model with new identifiers - keeps it, and a changed model changes it (DiGi.GIS.PostgreSQL#186).
        /// <para>Medium test (a live database server): it writes a scratch table and drops it in <c>finally</c>.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task BuildingModelPostgreSQLConverter_ContentHash()
        {
            (_, ConnectionData connectionData_Storage) = TestConnectionDatas();

            ScratchBuildingModelPostgreSQLConverter scratchConverter = new(connectionData_Storage);
            try
            {
                BuildingModelRow buildingModelRow = ScratchBuildingModelRow(BuildingModel_55417(), countyId_ContentHash_A);
                await SeedAsync(scratchConverter, countyId_ContentHash_A, [buildingModelRow]);

                await using NpgsqlConnection npgsqlConnection = await OpenAsync(connectionData_Storage);

                string? contentHash = await ContentHashAsync(npgsqlConnection, scratchConverter.TableName, countyId_ContentHash_A, buildingModelRow.Id);
                Assert.NotNull(contentHash);
                Assert.Equal(contentHash, buildingModelRow.Object.BuildingModelContentHash());
                Assert.Equal(contentHash, (await ObjectAsync(npgsqlConnection, scratchConverter.TableName, countyId_ContentHash_A, buildingModelRow.Id)).BuildingModelContentHash());

                // The same row written again, through ON CONFLICT: the same hash.
                await SeedAsync(scratchConverter, countyId_ContentHash_A, [buildingModelRow]);
                Assert.Equal(contentHash, await ContentHashAsync(npgsqlConnection, scratchConverter.TableName, countyId_ContentHash_A, buildingModelRow.Id));

                // A rebuild of the same building is a new row with new identifiers and the same hash.
                BuildingModelRow buildingModelRow_Rebuilt = ScratchBuildingModelRow(BuildingModel_55417(), countyId_ContentHash_A);
                Assert.NotEqual(buildingModelRow.UniqueId, buildingModelRow_Rebuilt.UniqueId);
                await SeedAsync(scratchConverter, countyId_ContentHash_A, [buildingModelRow_Rebuilt]);
                Assert.NotEqual(buildingModelRow.Id, buildingModelRow_Rebuilt.Id);
                Assert.Equal(contentHash, await ContentHashAsync(npgsqlConnection, scratchConverter.TableName, countyId_ContentHash_A, buildingModelRow_Rebuilt.Id));

                // A changed model written over the same row changes it.
                BuildingModelRow buildingModelRow_Changed = ScratchBuildingModelRow(BuildingModel_55417(storeyHeight: 3.001), countyId_ContentHash_A);
                buildingModelRow_Changed.UniqueId = buildingModelRow.UniqueId;
                await SeedAsync(scratchConverter, countyId_ContentHash_A, [buildingModelRow_Changed]);
                Assert.Equal(buildingModelRow.Id, buildingModelRow_Changed.Id);

                string? contentHash_Changed = await ContentHashAsync(npgsqlConnection, scratchConverter.TableName, countyId_ContentHash_A, buildingModelRow.Id);
                Assert.NotNull(contentHash_Changed);
                Assert.NotEqual(contentHash, contentHash_Changed);
                Assert.Equal(contentHash_Changed, (await ObjectAsync(npgsqlConnection, scratchConverter.TableName, countyId_ContentHash_A, buildingModelRow.Id)).BuildingModelContentHash());
            }
            finally
            {
                await DropAsync(scratchConverter);
            }
        }

        /// <summary>
        /// Verifies on the throwaway storage test database that <c>UpdateObjectPropertiesAsync</c> writes <c>content_hash</c> with the property it replaces: on its own connection, in a committed caller transaction, and not at all when the caller rolls back, which leaves both the object and the hash as they were (DiGi.GIS.PostgreSQL#186).
        /// <para>Medium test (a live database server): it writes a scratch table and drops it in <c>finally</c>.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task BuildingModelPostgreSQLConverter_UpdateObjectProperties_ContentHash()
        {
            (_, ConnectionData connectionData_Storage) = TestConnectionDatas();

            ScratchBuildingModelPostgreSQLConverter scratchConverter = new(connectionData_Storage);
            try
            {
                BuildingModelRow buildingModelRow_1 = ScratchBuildingModelRow(BuildingModel_55417(), countyId_ContentHash_A);
                BuildingModelRow buildingModelRow_2 = ScratchBuildingModelRow(BuildingModel_55417(elevation: 1), countyId_ContentHash_A);
                await SeedAsync(scratchConverter, countyId_ContentHash_A, [buildingModelRow_1, buildingModelRow_2]);

                await using NpgsqlConnection npgsqlConnection = await OpenAsync(connectionData_Storage);
                string tableName = scratchConverter.TableName;

                string? contentHash_1 = await ContentHashAsync(npgsqlConnection, tableName, countyId_ContentHash_A, buildingModelRow_1.Id);
                string? contentHash_2 = await ContentHashAsync(npgsqlConnection, tableName, countyId_ContentHash_A, buildingModelRow_2.Id);
                Assert.NotNull(contentHash_1);
                Assert.NotNull(contentHash_2);
                Assert.NotEqual(contentHash_1, contentHash_2);

                // On a connection of its own, two rows in one batch.
                HashSet<long>? ids = await scratchConverter.UpdateObjectPropertiesAsync(countyId_ContentHash_A, "BuildingInformation",
                [
                    new KeyValuePair<long, JsonNode?>(buildingModelRow_1.Id, ScratchBuildingInformation(buildingModelRow_1, 50.5)),
                    new KeyValuePair<long, JsonNode?>(buildingModelRow_2.Id, ScratchBuildingInformation(buildingModelRow_2, 50.5))
                ]);
                Assert.NotNull(ids);
                Assert.Equal(2, ids.Count);

                string? contentHash_1_Updated = await ContentHashAsync(npgsqlConnection, tableName, countyId_ContentHash_A, buildingModelRow_1.Id);
                string? contentHash_2_Updated = await ContentHashAsync(npgsqlConnection, tableName, countyId_ContentHash_A, buildingModelRow_2.Id);
                Assert.NotEqual(contentHash_1, contentHash_1_Updated);
                Assert.NotEqual(contentHash_2, contentHash_2_Updated);
                Assert.Equal(contentHash_1_Updated, (await ObjectAsync(npgsqlConnection, tableName, countyId_ContentHash_A, buildingModelRow_1.Id)).BuildingModelContentHash());
                Assert.Equal(contentHash_2_Updated, (await ObjectAsync(npgsqlConnection, tableName, countyId_ContentHash_A, buildingModelRow_2.Id)).BuildingModelContentHash());

                // In a committed caller transaction.
                await using (NpgsqlTransaction npgsqlTransaction = await npgsqlConnection.BeginTransactionAsync())
                {
                    Assert.Single((await scratchConverter.UpdateObjectPropertiesAsync(npgsqlConnection, npgsqlTransaction, countyId_ContentHash_A, "BuildingInformation", [new KeyValuePair<long, JsonNode?>(buildingModelRow_1.Id, ScratchBuildingInformation(buildingModelRow_1, 51.5))]))!);
                    await npgsqlTransaction.CommitAsync();
                }

                string? contentHash_1_Committed = await ContentHashAsync(npgsqlConnection, tableName, countyId_ContentHash_A, buildingModelRow_1.Id);
                Assert.NotEqual(contentHash_1_Updated, contentHash_1_Committed);
                Assert.Equal(contentHash_1_Committed, (await ObjectAsync(npgsqlConnection, tableName, countyId_ContentHash_A, buildingModelRow_1.Id)).BuildingModelContentHash());

                // In a rolled back caller transaction: neither the object nor the hash moves.
                string json_Before = (await ObjectAsync(npgsqlConnection, tableName, countyId_ContentHash_A, buildingModelRow_1.Id))!.ToJsonString();
                await using (NpgsqlTransaction npgsqlTransaction = await npgsqlConnection.BeginTransactionAsync())
                {
                    Assert.Single((await scratchConverter.UpdateObjectPropertiesAsync(npgsqlConnection, npgsqlTransaction, countyId_ContentHash_A, "BuildingInformation", [new KeyValuePair<long, JsonNode?>(buildingModelRow_1.Id, ScratchBuildingInformation(buildingModelRow_1, 52.5))]))!);
                    Assert.NotEqual(contentHash_1_Committed, await ContentHashAsync(npgsqlConnection, tableName, countyId_ContentHash_A, buildingModelRow_1.Id));
                    await npgsqlTransaction.RollbackAsync();
                }

                Assert.Equal(json_Before, (await ObjectAsync(npgsqlConnection, tableName, countyId_ContentHash_A, buildingModelRow_1.Id))!.ToJsonString());
                Assert.Equal(contentHash_1_Committed, await ContentHashAsync(npgsqlConnection, tableName, countyId_ContentHash_A, buildingModelRow_1.Id));
            }
            finally
            {
                await DropAsync(scratchConverter);
            }
        }

        /// <summary>
        /// Verifies on the throwaway storage test database that a building model table of the old shape, without <c>content_hash</c>, gets the column from <c>TableAsync_BuildingModel</c> run twice with its rows kept and unhashed, that a partition created afterwards has it, and that the partial update adds it on its own (DiGi.GIS.PostgreSQL#186).
        /// <para>Medium test (a live database server): it writes two scratch tables and drops them in <c>finally</c>.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task TableAsync_BuildingModel_Migration()
        {
            (_, ConnectionData connectionData_Storage) = TestConnectionDatas();

            ScratchBuildingModelPostgreSQLConverter scratchConverter = new(connectionData_Storage);
            ScratchBuildingModelPostgreSQLConverter scratchConverter_Update = new(connectionData_Storage);
            try
            {
                await using NpgsqlConnection npgsqlConnection = await OpenAsync(connectionData_Storage);
                BuildingModelRow buildingModelRow = ScratchBuildingModelRow(BuildingModel_55417(), countyId_ContentHash_A);
                string json = buildingModelRow.Object!.ToJsonString();

                foreach (string tableName in new string[] { scratchConverter.TableName, scratchConverter_Update.TableName })
                {
                    Assert.True(await npgsqlConnection.TableAsync_Building2DReferencedObject(tableName));
                    Assert.True(await npgsqlConnection.TableAsync_Building2DReferencedObject_Partition(tableName, countyId_ContentHash_A));

                    await using NpgsqlCommand npgsqlCommand = new($"INSERT INTO {tableName} (county_id, unique_id, reference, object) VALUES ({countyId_ContentHash_A}, 'old', 'old', @object::jsonb);", npgsqlConnection);
                    npgsqlCommand.Parameters.AddWithValue("object", json);
                    Assert.Equal(1, await npgsqlCommand.ExecuteNonQueryAsync());

                    Assert.False(await HasColumnAsync(npgsqlConnection, tableName, "content_hash"));
                }

                string tableName_Migrated = scratchConverter.TableName;
                string rowText_Before = (await ScalarAsync(npgsqlConnection, $"SELECT concat_ws('|', id, unique_id, reference, md5(object::text), created_at) FROM {tableName_Migrated};"))!.ToString()!;

                Assert.True(await npgsqlConnection.TableAsync_BuildingModel(tableName_Migrated));
                Assert.True(await npgsqlConnection.TableAsync_BuildingModel(tableName_Migrated));

                Assert.True(await HasColumnAsync(npgsqlConnection, tableName_Migrated, "content_hash"));
                Assert.True(await HasColumnAsync(npgsqlConnection, $"{tableName_Migrated}_{countyId_ContentHash_A}", "content_hash"));
                Assert.Equal(rowText_Before, (await ScalarAsync(npgsqlConnection, $"SELECT concat_ws('|', id, unique_id, reference, md5(object::text), created_at) FROM {tableName_Migrated};"))!.ToString());
                Assert.Equal(1L, await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM {tableName_Migrated} WHERE content_hash IS NULL;"));

                Assert.True(await npgsqlConnection.TableAsync_Building2DReferencedObject_Partition(tableName_Migrated, countyId_ContentHash_B));
                Assert.True(await HasColumnAsync(npgsqlConnection, $"{tableName_Migrated}_{countyId_ContentHash_B}", "content_hash"));

                // The partial update on a table that was never migrated adds the column and writes the hash.
                long id = (long)(await ScalarAsync(npgsqlConnection, $"SELECT id FROM {scratchConverter_Update.TableName};"))!;
                Assert.Single((await scratchConverter_Update.UpdateObjectPropertiesAsync(countyId_ContentHash_A, "BuildingInformation", [new KeyValuePair<long, JsonNode?>(id, ScratchBuildingInformation(buildingModelRow, 50.5))]))!);
                Assert.True(await HasColumnAsync(npgsqlConnection, scratchConverter_Update.TableName, "content_hash"));

                string? contentHash = await ContentHashAsync(npgsqlConnection, scratchConverter_Update.TableName, countyId_ContentHash_A, id);
                Assert.NotNull(contentHash);
                Assert.Equal(contentHash, (await ObjectAsync(npgsqlConnection, scratchConverter_Update.TableName, countyId_ContentHash_A, id)).BuildingModelContentHash());
            }
            finally
            {
                await DropAsync(scratchConverter);
                await DropAsync(scratchConverter_Update);
            }
        }

        private static async Task<NpgsqlConnection> OpenAsync(ConnectionData connectionData)
        {
            NpgsqlConnection? result = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData);
            Assert.NotNull(result);
            await result.OpenAsync();

            return result;
        }

        private static BuildingModelRow ScratchBuildingModelRow(DiGi.Analytical.Building.Classes.BuildingModel buildingModel, int countyId)
        {
            Assert.True(buildingModel.TryGetValue(BuildingModelParameter.Reference, out string? reference) && !string.IsNullOrWhiteSpace(reference));

            BuildingModelRow? result = buildingModel.ToPostgreSQL(countyId);
            Assert.NotNull(result);

            return result;
        }

        private static JsonNode ScratchBuildingInformation(BuildingModelRow buildingModelRow, double latitude)
        {
            JsonNode result = buildingModelRow.Object!["BuildingInformation"]!.DeepClone();
            result["Coordinates"]!["Latitude"] = latitude;

            return result;
        }

        private static async Task<string?> ContentHashAsync(NpgsqlConnection npgsqlConnection, string tableName, int countyId, long id)
        {
            return (string?)await ScalarAsync(npgsqlConnection, $"SELECT content_hash FROM {tableName} WHERE county_id = {countyId} AND id = {id};");
        }

        private static async Task<JsonObject?> ObjectAsync(NpgsqlConnection npgsqlConnection, string tableName, int countyId, long id)
        {
            object? json = await ScalarAsync(npgsqlConnection, $"SELECT object::text FROM {tableName} WHERE county_id = {countyId} AND id = {id};");
            Assert.NotNull(json);

            return JsonNode.Parse((string)json) as JsonObject;
        }

        private static async Task<bool> HasColumnAsync(NpgsqlConnection npgsqlConnection, string tableName, string columnName)
        {
            return (long)(await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM pg_attribute WHERE attrelid = to_regclass('{tableName}') AND attname = '{columnName}' AND NOT attisdropped;"))! == 1;
        }
    }
}

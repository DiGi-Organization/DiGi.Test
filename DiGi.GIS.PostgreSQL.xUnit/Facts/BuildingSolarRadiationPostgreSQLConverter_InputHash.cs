using DiGi.GIS.PostgreSQL.Classes;
using DiGi.PostgreSQL.Classes;
using Npgsql;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DiGi.GIS.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies on the throwaway storage test database that a solar radiation write stores the input hash it is given, single and batch, and that any later write of the row without one - single, batch or transactional - clears it to NULL (DiGi.GIS.PostgreSQL#186).
        /// <para>Medium test (a live database server): it writes the scratch partition of 990301 and drops it before and after.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task BuildingSolarRadiationPostgreSQLConverter_InputHash()
        {
            (_, ConnectionData connectionData_Storage) = TestConnectionDatas();

            BuildingSolarRadiationPostgreSQLConverter buildingSolarRadiationPostgreSQLConverter = new(connectionData_Storage);

            await CleanupBuildingSolarRadiationScratchAsync(connectionData_Storage);
            try
            {
                GIS.Classes.BuildingSolarRadiationResult buildingSolarRadiationResult_1 = ScratchBuildingSolarRadiationResult("XUNIT-IH-1", 990301201L, "17", null, 1.0, 180);
                GIS.Classes.BuildingSolarRadiationResult buildingSolarRadiationResult_2 = ScratchBuildingSolarRadiationResult("XUNIT-IH-2", 990301202L, "17", null, 1.0, 90);
                GIS.Classes.BuildingSolarRadiationResult buildingSolarRadiationResult_3 = ScratchBuildingSolarRadiationResult("XUNIT-IH-3", 990301203L, "17", null, 1.0, 270);

                // Single write with a hash.
                Assert.NotNull(await buildingSolarRadiationPostgreSQLConverter.UpdateAsync(countyId_SolarRadiation_A, buildingSolarRadiationResult_1, "single"));

                await using NpgsqlConnection npgsqlConnection = await OpenAsync(connectionData_Storage);
                Assert.Equal("single", await InputHashAsync(npgsqlConnection, 990301201L));

                // Batch write with a hash per key; a result whose key has none is stored with NULL.
                Dictionary<(long BuildingModelId, double Radius, int SolverVersion), string?> inputHashes = new()
                {
                    [(990301201L, 50.0, 1)] = "batch-1",
                    [(990301202L, 50.0, 1)] = "batch-2",
                };
                Assert.Equal(3, await buildingSolarRadiationPostgreSQLConverter.UpdateAsync(countyId_SolarRadiation_A, [buildingSolarRadiationResult_1, buildingSolarRadiationResult_2, buildingSolarRadiationResult_3], inputHashes));
                Assert.Equal("batch-1", await InputHashAsync(npgsqlConnection, 990301201L));
                Assert.Equal("batch-2", await InputHashAsync(npgsqlConnection, 990301202L));
                Assert.Null(await InputHashAsync(npgsqlConnection, 990301203L));

                // A single write without a hash clears it.
                Assert.NotNull(await buildingSolarRadiationPostgreSQLConverter.UpdateAsync(countyId_SolarRadiation_A, buildingSolarRadiationResult_1));
                Assert.Null(await InputHashAsync(npgsqlConnection, 990301201L));

                // So does a batch write without hashes.
                Assert.Equal(1, await buildingSolarRadiationPostgreSQLConverter.UpdateAsync(countyId_SolarRadiation_A, [buildingSolarRadiationResult_2]));
                Assert.Null(await InputHashAsync(npgsqlConnection, 990301202L));

                // And the transactional write of several county parts.
                Assert.NotNull(await buildingSolarRadiationPostgreSQLConverter.UpdateAsync(countyId_SolarRadiation_A, buildingSolarRadiationResult_1, "again"));
                Assert.Equal("again", await InputHashAsync(npgsqlConnection, 990301201L));
                Assert.Equal(1, await buildingSolarRadiationPostgreSQLConverter.UpdateAsync(new Dictionary<int, List<GIS.Classes.BuildingSolarRadiationResult>>() { [countyId_SolarRadiation_A] = [buildingSolarRadiationResult_1] }));
                Assert.Null(await InputHashAsync(npgsqlConnection, 990301201L));
                Assert.Equal(3L, await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM {Constants.TableName.BuildingSolarRadiation} WHERE county_id = {countyId_SolarRadiation_A};"));
            }
            finally
            {
                await CleanupBuildingSolarRadiationScratchAsync(connectionData_Storage);
            }
        }

        /// <summary>
        /// Verifies on the throwaway storage test database that a solar radiation table of the old shape, without <c>input_hash</c>, gets the column from <c>TableAsync_BuildingSolarRadiation</c> run twice with its rows kept, and that a partition created afterwards has it (DiGi.GIS.PostgreSQL#186).
        /// <para>The old shape is made inside a transaction that is rolled back, so the table of the test database is left as it was.</para>
        /// <para>Medium test (a live database server).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task TableAsync_BuildingSolarRadiation_Migration()
        {
            (_, ConnectionData connectionData_Storage) = TestConnectionDatas();

            await CleanupBuildingSolarRadiationScratchAsync(connectionData_Storage);
            try
            {
                await using NpgsqlConnection npgsqlConnection = await OpenAsync(connectionData_Storage);
                Assert.True(await npgsqlConnection.TableAsync_BuildingSolarRadiation());

                await using NpgsqlTransaction npgsqlTransaction = await npgsqlConnection.BeginTransactionAsync();

                GIS.Classes.BuildingSolarRadiationResult buildingSolarRadiationResult = ScratchBuildingSolarRadiationResult("XUNIT-IH-M", 990301210L, "17", null, 1.0, 180);
                Assert.NotNull(await BuildingSolarRadiationPostgreSQLConverter.UpdateAsync(npgsqlConnection, countyId_SolarRadiation_A, buildingSolarRadiationResult, "before"));

                await ExecuteAsync(npgsqlConnection, $"ALTER TABLE {Constants.TableName.BuildingSolarRadiation} DROP COLUMN input_hash;");
                Assert.False(await HasColumnAsync(npgsqlConnection, Constants.TableName.BuildingSolarRadiation, "input_hash"));

                string rowText = $"SELECT concat_ws('|', id, reference, building_model_id, md5(object::text), md5(shading_factors), created_at) FROM {Constants.TableName.BuildingSolarRadiation} WHERE building_model_id = 990301210;";
                string rowText_Before = (await ScalarAsync(npgsqlConnection, rowText))!.ToString()!;

                Assert.True(await npgsqlConnection.TableAsync_BuildingSolarRadiation());
                Assert.True(await npgsqlConnection.TableAsync_BuildingSolarRadiation());

                Assert.True(await HasColumnAsync(npgsqlConnection, Constants.TableName.BuildingSolarRadiation, "input_hash"));
                Assert.True(await HasColumnAsync(npgsqlConnection, $"{Constants.TableName.BuildingSolarRadiation}_{countyId_SolarRadiation_A}", "input_hash"));
                Assert.Equal(rowText_Before, (await ScalarAsync(npgsqlConnection, rowText))!.ToString());
                Assert.Null(await InputHashAsync(npgsqlConnection, 990301210L));

                Assert.True(await npgsqlConnection.TableAsync_BuildingSolarRadiation_Partition(countyId_SolarRadiation_B));
                Assert.True(await HasColumnAsync(npgsqlConnection, $"{Constants.TableName.BuildingSolarRadiation}_{countyId_SolarRadiation_B}", "input_hash"));

                await npgsqlTransaction.RollbackAsync();
            }
            finally
            {
                await CleanupBuildingSolarRadiationScratchAsync(connectionData_Storage);
            }
        }

        private static async Task<string?> InputHashAsync(NpgsqlConnection npgsqlConnection, long buildingModelId)
        {
            return (string?)await ScalarAsync(npgsqlConnection, $"SELECT input_hash FROM {Constants.TableName.BuildingSolarRadiation} WHERE county_id = {countyId_SolarRadiation_A} AND building_model_id = {buildingModelId};");
        }
    }
}

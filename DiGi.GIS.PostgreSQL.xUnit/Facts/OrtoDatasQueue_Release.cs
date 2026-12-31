using DiGi.GIS.PostgreSQL.Classes;
using DiGi.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiGi.GIS.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a release reports a failure rather than a count when it cannot reach the queue.
        /// </summary>
        [Fact]
        public async Task ReleaseBuilding2DReferencesAsync_NoConnection_ReturnsFailure()
        {
            OrtoDatasPostgreSQLConverter ortoDatasPostgreSQLConverter = new(null);

            Assert.Equal(-1, await ortoDatasPostgreSQLConverter.ReleaseBuilding2DReferencesAsync(null, false));
            Assert.Equal(-1, await ortoDatasPostgreSQLConverter.ReleaseBuilding2DReferencesAsync([1L], true));
            Assert.Equal(-1, await OrtoDatasPostgreSQLConverter.ReleaseBuilding2DReferencesAsync(null, [1L], false));
            Assert.Equal(-1, await ortoDatasPostgreSQLConverter.GetNextBuilding2DReferencesCountAsync(1));
            Assert.Equal(-1, await OrtoDatasPostgreSQLConverter.GetNextBuilding2DReferencesCountAsync(null, 1));
        }

        /// <summary>
        /// Verifies that untried entries come back without a lost attempt, that tried ones keep it and stand behind the never-claimed, and that only a hopeless entry is retired.
        /// <para>A workflow run claims thousands of entries at once; without the release five cancelled runs retired entries nobody had ever fetched an image for (DiGi.GIS.PostgreSQL#193).</para>
        /// <para>Runs on the throwaway storage test database in a schema of its own, dropped before and in <c>finally</c>, so the queue table of that database is never touched. Medium test (a live database server).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task ReleaseBuilding2DReferencesAsync_Attempts()
        {
            const string schema = "xunit_release_building2dreferences";

            (_, ConnectionData connectionData_Storage) = TestConnectionDatas();

            await using NpgsqlConnection? npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_Storage);
            Assert.NotNull(npgsqlConnection);
            await npgsqlConnection.OpenAsync();

            await ExecuteAsync(npgsqlConnection, $"DROP SCHEMA IF EXISTS {schema} CASCADE; CREATE SCHEMA {schema}; SET search_path TO {schema};");
            try
            {
                Assert.True(await npgsqlConnection.TableAsync_Building2DReference(Constants.TableName.OrtoDatas_Building2DReference_Update));
                await ExecuteAsync(npgsqlConnection, $"INSERT INTO {schema}.{Constants.TableName.OrtoDatas_Building2DReference_Update} (county_id, reference, created_at) SELECT 5, 'R' || i, now() - interval '1 day' + i * interval '1 second' FROM generate_series(1, 4) i;");

                // Counting takes nothing, stops at the largest number asked for, and leaves out what is leased or tried too often.
                Assert.Equal(4, await CountAsync(10));
                Assert.Equal(3, await CountAsync(3));

                // Untried: claimed and released more often than the ceiling allows claims, and still handed out, in the old order.
                for (int i = 0; i < 6; i++)
                {
                    List<long> ids = await ClaimAsync(2, ["R1", "R2"]);
                    Assert.Equal(2, await OrtoDatasPostgreSQLConverter.ReleaseBuilding2DReferencesAsync(npgsqlConnection, ids, false));
                    Assert.Equal(0, await OrtoDatasPostgreSQLConverter.ReleaseBuilding2DReferencesAsync(npgsqlConnection, ids, false));
                }

                // Tried: claimable at once, but behind the entries never tried, and not turned into an untried one by a second release.
                List<long> ids_Tried = await ClaimAsync(1, ["R1"]);
                Assert.Equal(1, await OrtoDatasPostgreSQLConverter.ReleaseBuilding2DReferencesAsync(npgsqlConnection, ids_Tried, true));
                Assert.Equal(0, await OrtoDatasPostgreSQLConverter.ReleaseBuilding2DReferencesAsync(npgsqlConnection, ids_Tried, false));
                List<long> ids_Others = await ClaimAsync(3, ["R2", "R3", "R4"]);

                // Tried five times in all: retired by the next claim, the others are leased, so nothing is left to hand out.
                for (int i = 0; i < 4; i++)
                {
                    await ClaimAsync(10, ["R1"]);
                    Assert.Equal(1, await OrtoDatasPostgreSQLConverter.ReleaseBuilding2DReferencesAsync(npgsqlConnection, ids_Tried, true));
                }

                await ClaimAsync(10, []);
                Assert.Equal(0, await CountAsync(10));

                // A claim taken since the given moment belongs to somebody else and stays.
                Assert.Equal(0, await OrtoDatasPostgreSQLConverter.ReleaseBuilding2DReferencesAsync(npgsqlConnection, ids_Others, false, DateTimeOffset.UtcNow.AddDays(-1)));
                await ClaimAsync(10, []);

                // Unknown ids, an empty list and an entry that is not claimed change nothing.
                Assert.Equal(0, await OrtoDatasPostgreSQLConverter.ReleaseBuilding2DReferencesAsync(npgsqlConnection, [-1L, .. ids_Tried], false));
                Assert.Equal(0, await OrtoDatasPostgreSQLConverter.ReleaseBuilding2DReferencesAsync(npgsqlConnection, [], false));
                Assert.Equal(3, await OrtoDatasPostgreSQLConverter.ReleaseBuilding2DReferencesAsync(npgsqlConnection, ids_Others, false, DateTimeOffset.UtcNow.AddDays(1)));
                await ClaimAsync(10, ["R2", "R3", "R4"]);
            }
            finally
            {
                await ExecuteAsync(npgsqlConnection, $"DROP SCHEMA IF EXISTS {schema} CASCADE;");
            }

            Task<int> CountAsync(int countMax) => OrtoDatasPostgreSQLConverter.GetNextBuilding2DReferencesCountAsync(npgsqlConnection, countMax);

            async Task<List<long>> ClaimAsync(int count, List<string> references)
            {
                List<Building2DReference>? building2DReferences = await OrtoDatasPostgreSQLConverter.GetNextBuilding2DReferencesAsync(npgsqlConnection, count);
                Assert.NotNull(building2DReferences);
                Assert.Equal(references, building2DReferences.Select(x => x.Reference).Order());

                return building2DReferences.ConvertAll(x => x.Id);
            }
        }
    }
}

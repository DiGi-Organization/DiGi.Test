using DiGi.Geometry.Planar.Classes;
using DiGi.GIS.Enums;
using DiGi.GIS.PostgreSQL.Classes;
using DiGi.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace DiGi.GIS.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that the geometry source summary result and the options of the backfill task survive serialization (DiGi-Organization/DiGi.GIS.PostgreSQL#165).
        /// </summary>
        [Fact]
        public void Building2DGeometrySource_Serialization()
        {
            Core.xUnit.Query.SerializationCheck(new Building2DGeometrySourceSummaryResult(7, BuildingGeometrySource.Orthophoto, 12));
            Core.xUnit.Query.SerializationCheck(new PostgreSQLBuilding2DGeometrySourceUpdateOptions() { BatchSize = 10, CommandTimeout = 20, SourcePath = "package.zip" });
        }

        /// <summary>
        /// Tests that writing a building stores every geometry source in the column, NULL when none is stated, and that the summary counts them (DiGi-Organization/DiGi.GIS.PostgreSQL#165).
        /// <para>Needs the throwaway test databases.</para>
        /// </summary>
        [SkippableFact]
        public async Task Building2DGeometrySource_WriteAndRead()
        {
            (ConnectionData connectionData_Main, _) = TestConnectionDatas();

            (Building2DPostgreSQLConverter building2DPostgreSQLConverter, int countyId, _, string code) = await SplitCountyAsync(connectionData_Main);

            BuildingGeometrySource[] buildingGeometrySources = Enum.GetValues<BuildingGeometrySource>();
            List<Building2D> building2Ds = [.. buildingGeometrySources.Select(x => Building2D_GeometrySource($"SOURCE_{x}", code, countyId, 10 + (10 * (int)x), x))];

            PostgreSQLUpdateResult? postgreSQLUpdateResult = await building2DPostgreSQLConverter.UpdateAsync(building2Ds);
            Assert.Equal(buildingGeometrySources.Length, postgreSQLUpdateResult?.Ids.Count);

            Dictionary<string, (long Id, short? Column, BuildingGeometrySource Object)> rows = await RowsAsync(connectionData_Main, countyId);
            Assert.Equal(buildingGeometrySources.Length, rows.Count);
            foreach (BuildingGeometrySource buildingGeometrySource in buildingGeometrySources)
            {
                (long _, short? column, BuildingGeometrySource @object) = rows[$"SOURCE_{buildingGeometrySource}"];

                Assert.Equal(buildingGeometrySource == BuildingGeometrySource.Undefined ? null : (short?)buildingGeometrySource, column);
                Assert.Equal(buildingGeometrySource, @object);
            }

            // Writing the same row again replaces the value, including by none.
            await building2DPostgreSQLConverter.UpdateAsync([Building2D_GeometrySource("SOURCE_EGiB", code, countyId, 20, BuildingGeometrySource.Undefined)]);
            Assert.Null((await RowsAsync(connectionData_Main, countyId))["SOURCE_EGiB"].Column);

            List<Building2DGeometrySourceSummaryResult>? building2DGeometrySourceSummaryResults = await building2DPostgreSQLConverter.GetGeometrySourceSummariesByCountyIdsAsync([countyId]);
            Assert.NotNull(building2DGeometrySourceSummaryResults);
            Assert.Equal(2, building2DGeometrySourceSummaryResults.Single(x => x.GeometrySource == BuildingGeometrySource.Undefined).Count);
            Assert.Equal(buildingGeometrySources.Length, building2DGeometrySourceSummaryResults.Sum(x => x.Count));
            Assert.DoesNotContain(building2DGeometrySourceSummaryResults, x => x.GeometrySource == BuildingGeometrySource.EGiB);
        }

        /// <summary>
        /// Tests that the backfill write keeps identifiers, inserts nothing and touches only the county part it is given, and that the summary counts the parts of a split county apart (DiGi-Organization/DiGi.GIS.PostgreSQL#165).
        /// <para>Needs the throwaway test databases.</para>
        /// </summary>
        [SkippableFact]
        public async Task Building2DGeometrySource_Backfill_TargetPartOnly()
        {
            (ConnectionData connectionData_Main, _) = TestConnectionDatas();

            (Building2DPostgreSQLConverter building2DPostgreSQLConverter, int countyId_1, int countyId_2, string code) = await SplitCountyAsync(connectionData_Main);

            // One reference filed under both parts, as the duplicated rows of a split county are.
            await building2DPostgreSQLConverter.UpdateAsync([
                Building2D_GeometrySource("BOTH", code, countyId_1, 10, BuildingGeometrySource.Undefined),
                Building2D_GeometrySource("FIRST", code, countyId_1, 30, BuildingGeometrySource.Undefined),
                Building2D_GeometrySource("BOTH", code, countyId_2, 1010, BuildingGeometrySource.Undefined)]);

            Dictionary<string, (long Id, short? Column, BuildingGeometrySource Object)> rows_1 = await RowsAsync(connectionData_Main, countyId_1);
            Dictionary<string, (long Id, short? Column, BuildingGeometrySource Object)> rows_2 = await RowsAsync(connectionData_Main, countyId_2);
            string object_Before = await ObjectWithoutGeometrySourceAsync(connectionData_Main, countyId_1, "BOTH");

            Dictionary<string, BuildingGeometrySource> geometrySources_ByReference = new()
            {
                ["BOTH"] = BuildingGeometrySource.Orthophoto,
                ["FIRST"] = BuildingGeometrySource.Undefined,
                ["ABSENT"] = BuildingGeometrySource.EGiB,
            };

            Assert.Equal(1, await building2DPostgreSQLConverter.UpdateGeometrySourcesAsync(countyId_1, geometrySources_ByReference, batchSize: 1));
            Assert.Equal(0, await building2DPostgreSQLConverter.UpdateGeometrySourcesAsync(countyId_1, geometrySources_ByReference, batchSize: 1));

            Dictionary<string, (long Id, short? Column, BuildingGeometrySource Object)> rows_1_After = await RowsAsync(connectionData_Main, countyId_1);
            Assert.Equal(2, rows_1_After.Count);
            Assert.Equal((rows_1["BOTH"].Id, (short?)BuildingGeometrySource.Orthophoto, BuildingGeometrySource.Orthophoto), rows_1_After["BOTH"]);
            Assert.Equal(rows_1["FIRST"], rows_1_After["FIRST"]);
            Assert.Equal(object_Before, await ObjectWithoutGeometrySourceAsync(connectionData_Main, countyId_1, "BOTH"));
            Assert.Equal(rows_2["BOTH"], (await RowsAsync(connectionData_Main, countyId_2))["BOTH"]);

            List<Building2DGeometrySourceSummaryResult>? building2DGeometrySourceSummaryResults = await building2DPostgreSQLConverter.GetGeometrySourceSummariesByCountyIdsAsync([countyId_2, countyId_1]);
            Assert.NotNull(building2DGeometrySourceSummaryResults);
            Assert.Equal(
                [(countyId_1, BuildingGeometrySource.Undefined, 1L), (countyId_1, BuildingGeometrySource.Orthophoto, 1L), (countyId_2, BuildingGeometrySource.Undefined, 1L)],
                building2DGeometrySourceSummaryResults.Select(x => (x.CountyId, x.GeometrySource, x.Count)));
        }

        /// <summary>
        /// Tests that a <c>building_2d</c> table created before the column existed gets it on the first use (DiGi-Organization/DiGi.GIS.PostgreSQL#165).
        /// <para>Needs the throwaway test databases.</para>
        /// </summary>
        [SkippableFact]
        public async Task Building2DGeometrySource_ColumnAdded()
        {
            (ConnectionData connectionData_Main, _) = TestConnectionDatas();

            (Building2DPostgreSQLConverter building2DPostgreSQLConverter, int countyId, _, string code) = await SplitCountyAsync(connectionData_Main);
            await building2DPostgreSQLConverter.UpdateAsync([Building2D_GeometrySource("OLD", code, countyId, 10, BuildingGeometrySource.PRG)]);

            await ExecuteAsync(connectionData_Main, "ALTER TABLE building_2d DROP COLUMN geometry_source;");

            List<Building2DGeometrySourceSummaryResult>? building2DGeometrySourceSummaryResults = await building2DPostgreSQLConverter.GetGeometrySourceSummariesByCountyIdsAsync([countyId]);
            Assert.NotNull(building2DGeometrySourceSummaryResults);
            Assert.Equal(BuildingGeometrySource.Undefined, Assert.Single(building2DGeometrySourceSummaryResults).GeometrySource);

            await ExecuteAsync(connectionData_Main, "ALTER TABLE building_2d DROP COLUMN geometry_source;");

            PostgreSQLUpdateResult? postgreSQLUpdateResult = await building2DPostgreSQLConverter.UpdateAsync([Building2D_GeometrySource("NEW", code, countyId, 30, BuildingGeometrySource.DTM)]);
            Assert.Equal(1, postgreSQLUpdateResult?.Ids.Count);
        }

        /// <summary>
        /// Tests the backfill task on a package nested as the national one is (DiGi-Organization/DiGi.GIS.PostgreSQL#165): the rows stored without a source get it from the GML and keep their identifiers, and a second run does not read the county again.
        /// <para>Needs the throwaway test databases. The fixture <c>BDOT10k_BuildingGeometrySource.xml</c> holds three buildings: <c>EGiB</c>, <c>ortofotomapa</c> and one without the element.</para>
        /// </summary>
        [SkippableFact]
        public async Task Building2DGeometrySource_UpdateTask()
        {
            (ConnectionData connectionData_Main, _) = TestConnectionDatas();

            string? path_GML = Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), "BDOT10k_BuildingGeometrySource.xml");
            Assert.False(string.IsNullOrWhiteSpace(path_GML));

            // Around the footprints of the fixture, so that the rows are filed under this part.
            (Building2DPostgreSQLConverter building2DPostgreSQLConverter, int countyId, _, string code) = await SplitCountyAsync(connectionData_Main, 301000, 376000, 2000);

            GIS.Classes.GISModel gISModel = new();
            using (FileStream fileStream = File.OpenRead(path_GML))
            {
                GIS.Modify.AddRange(gISModel, fileStream);
            }

            List<GIS.Classes.Building2D> building2Ds_GIS = [.. gISModel.GetObjects<GIS.Classes.Building2D>()!.OrderBy(x => x.Reference, StringComparer.Ordinal)];
            Assert.Equal(3, building2Ds_GIS.Count);

            // Stored as before the feature: the same buildings, stating no source.
            List<Building2D> building2Ds = [];
            foreach (GIS.Classes.Building2D building2D_GIS in building2Ds_GIS)
            {
                Building2D building2D = new GIS.Classes.Building2D(building2D_GIS.Guid, building2D_GIS.Reference, building2D_GIS.PolygonalFace2D, building2D_GIS.Storeys, building2D_GIS.BuildingPhase, building2D_GIS.BuildingGeneralFunction, building2D_GIS.BuildingSpecificFunctions).ToPostgreSQL(code)!;
                building2D.CountyId = countyId;
                building2Ds.Add(building2D);
            }

            await building2DPostgreSQLConverter.UpdateAsync(building2Ds);
            Dictionary<string, (long Id, short? Column, BuildingGeometrySource Object)> rows = await RowsAsync(connectionData_Main, countyId);
            Assert.All(rows.Values, x => Assert.Null(x.Column));

            string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                string path = Path.Combine(directory, "package.zip");
                File.WriteAllBytes(path, Zip("county.zip", Zip($"{code}_GML.zip", Zip($"PL.PZGiK.337.{code}__OT_BUBD_A.xml", File.ReadAllBytes(path_GML)))));

                GISPostgreSQLConverterManager? gISPostgreSQLConverterManager = PostgreSQL.Create.GISPostgreSQLConverterManager(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), fileName_PostgreSQL_Main_Test, fileName_PostgreSQL_Storage_Test);
                Assert.NotNull(gISPostgreSQLConverterManager);

                PostgreSQLBuilding2DGeometrySourceUpdateTask postgreSQLBuilding2DGeometrySourceUpdateTask = new(gISPostgreSQLConverterManager);
                postgreSQLBuilding2DGeometrySourceUpdateTask.PostgreSQLBuilding2DGeometrySourceUpdateOptions.SourcePath = path;

                Assert.True(await RunAsync(postgreSQLBuilding2DGeometrySourceUpdateTask), postgreSQLBuilding2DGeometrySourceUpdateTask.Exception?.ToString());
                Assert.Equal(1, postgreSQLBuilding2DGeometrySourceUpdateTask.CountyCount);
                Assert.Equal(3, postgreSQLBuilding2DGeometrySourceUpdateTask.UpdatedCount);
                Assert.Empty(postgreSQLBuilding2DGeometrySourceUpdateTask.FailedCodes);

                Dictionary<string, (long Id, short? Column, BuildingGeometrySource Object)> rows_After = await RowsAsync(connectionData_Main, countyId);
                Assert.Equal(3, rows_After.Count);

                BuildingGeometrySource[] buildingGeometrySources = [BuildingGeometrySource.EGiB, BuildingGeometrySource.Orthophoto, BuildingGeometrySource.Other];
                for (int i = 0; i < buildingGeometrySources.Length; i++)
                {
                    string reference = building2Ds_GIS[i].Reference!;
                    Assert.Equal((rows[reference].Id, (short?)buildingGeometrySources[i], buildingGeometrySources[i]), rows_After[reference]);
                }

                Assert.True(await RunAsync(postgreSQLBuilding2DGeometrySourceUpdateTask), postgreSQLBuilding2DGeometrySourceUpdateTask.Exception?.ToString());
                Assert.Equal(0, postgreSQLBuilding2DGeometrySourceUpdateTask.UpdatedCount);
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        private static async Task<(Building2DPostgreSQLConverter Building2DPostgreSQLConverter, int CountyId_1, int CountyId_2, string Code)> SplitCountyAsync(ConnectionData connectionData, double x = 0, double y = 0, double size = 500)
        {
            AdministrativeAreal2DPostgreSQLConverter administrativeAreal2DPostgreSQLConverter = new(connectionData);
            Building2DPostgreSQLConverter building2DPostgreSQLConverter = new(connectionData);
            Assert.True(await building2DPostgreSQLConverter.CreateTableAsync());

            // A code of its own, so that a run is not affected by the rows an earlier one left.
            string code = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

            // A stored county is read back whole when a building is written, and reading it needs a name. A county is stored by its reference, so each part gets one of its own.
            AdministrativeAreal2D administrativeAreal2D_1 = AdministrativeAreal2D_SquareWithBoundingBox2D(0, code, x, y, size);
            administrativeAreal2D_1.Name = "part 1";
            administrativeAreal2D_1.AdministrativeArealType = Enums.AdministrativeArealType.County;
            administrativeAreal2D_1.Reference = $"{code}_1";

            AdministrativeAreal2D administrativeAreal2D_2 = AdministrativeAreal2D_SquareWithBoundingBox2D(0, code, x + 1000 + size, y, size);
            administrativeAreal2D_2.Name = "part 2";
            administrativeAreal2D_2.AdministrativeArealType = Enums.AdministrativeArealType.County;
            administrativeAreal2D_2.Reference = $"{code}_2";

            HashSet<int>? ids_1 = await administrativeAreal2DPostgreSQLConverter.UpdateAsync([administrativeAreal2D_1]);
            HashSet<int>? ids_2 = await administrativeAreal2DPostgreSQLConverter.UpdateAsync([administrativeAreal2D_2]);

            int countyId_1 = Assert.Single(ids_1!);
            int countyId_2 = Assert.Single(ids_2!);
            Assert.NotEqual(countyId_1, countyId_2);

            return (building2DPostgreSQLConverter, countyId_1, countyId_2, code);
        }

        private static Building2D Building2D_GeometrySource(string reference, string code, int countyId, double x, BuildingGeometrySource buildingGeometrySource)
        {
            // The second part of SplitCountyAsync starts at 1500; a footprint at 1010 is moved onto it.
            double x_Footprint = x == 1010 ? 1510 : x;

            IPolygonal2D_Square(x_Footprint, 10, 5, out Polygon2D polygon2D);
            PolygonalFace2D? polygonalFace2D = Geometry.Planar.Create.PolygonalFace2D(polygon2D);

            Building2D building2D = new GIS.Classes.Building2D(Guid.NewGuid(), reference, polygonalFace2D, 1, null, null, [], buildingGeometrySource).ToPostgreSQL(code)!;
            building2D.CountyId = countyId;

            return building2D;
        }

        private static async Task<Dictionary<string, (long Id, short? Column, BuildingGeometrySource Object)>> RowsAsync(ConnectionData connectionData, int countyId)
        {
            await using NpgsqlConnection npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData)!;
            await npgsqlConnection.OpenAsync();

            await using NpgsqlCommand npgsqlCommand = new("SELECT reference, id, geometry_source, (object->>'GeometrySource')::int FROM building_2d WHERE county_id = @county_id;", npgsqlConnection);
            npgsqlCommand.Parameters.AddWithValue("county_id", countyId);

            Dictionary<string, (long Id, short? Column, BuildingGeometrySource Object)> result = [];

            await using NpgsqlDataReader npgsqlDataReader = await npgsqlCommand.ExecuteReaderAsync();
            while (await npgsqlDataReader.ReadAsync())
            {
                result.Add(npgsqlDataReader.GetString(0), (npgsqlDataReader.GetInt64(1), npgsqlDataReader.IsDBNull(2) ? null : npgsqlDataReader.GetInt16(2), (BuildingGeometrySource)npgsqlDataReader.GetInt32(3)));
            }

            return result;
        }

        private static async Task<string> ObjectWithoutGeometrySourceAsync(ConnectionData connectionData, int countyId, string reference)
        {
            await using NpgsqlConnection npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData)!;
            await npgsqlConnection.OpenAsync();

            await using NpgsqlCommand npgsqlCommand = new("SELECT (object - 'GeometrySource')::text FROM building_2d WHERE county_id = @county_id AND reference = @reference;", npgsqlConnection);
            npgsqlCommand.Parameters.AddWithValue("county_id", countyId);
            npgsqlCommand.Parameters.AddWithValue("reference", reference);

            return (string)(await npgsqlCommand.ExecuteScalarAsync())!;
        }

        private static async Task ExecuteAsync(ConnectionData connectionData, string commandText)
        {
            await using NpgsqlConnection npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData)!;
            await npgsqlConnection.OpenAsync();

            await using NpgsqlCommand npgsqlCommand = new(commandText, npgsqlConnection);
            await npgsqlCommand.ExecuteNonQueryAsync();
        }

        private static async Task<bool> RunAsync(DiGi.Core.Classes.BackgroundTask backgroundTask)
        {
            TaskCompletionSource taskCompletionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);

            void BackgroundTask_Stopped(object? sender, EventArgs e) => taskCompletionSource.TrySetResult();

            backgroundTask.Stopped += BackgroundTask_Stopped;
            try
            {
                backgroundTask.Start();
                await taskCompletionSource.Task.WaitAsync(TimeSpan.FromMinutes(2));
            }
            finally
            {
                backgroundTask.Stopped -= BackgroundTask_Stopped;
            }

            return backgroundTask.IsSucceeded && backgroundTask.Exception is null;
        }

        private static byte[] Zip(string name, byte[] bytes)
        {
            using MemoryStream memoryStream = new();
            using (ZipArchive zipArchive = new(memoryStream, ZipArchiveMode.Create, true))
            {
                using Stream stream = zipArchive.CreateEntry(name).Open();
                stream.Write(bytes, 0, bytes.Length);
            }

            return memoryStream.ToArray();
        }
    }
}

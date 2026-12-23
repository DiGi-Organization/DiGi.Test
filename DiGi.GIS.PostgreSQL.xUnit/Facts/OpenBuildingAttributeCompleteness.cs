using DiGi.Geometry.Planar.Classes;
using DiGi.Geometry.Spatial.Classes;
using DiGi.GIS.IO.Classes;
using DiGi.GIS.PostgreSQL.Classes;
using DiGi.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.GIS.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that an attribute completeness result carries every member through the constructor, a JSON round trip and the copy constructor, for a flagged attribute and for an unflagged one (DiGi.GIS.PostgreSQL#160).
        /// <para>The three flag counts are the members a reader must tell apart from a zero, so both instances are asserted member by member and the identity members are asserted a second time under the pl-PL culture.</para>
        /// </summary>
        [Fact]
        public void OpenBuildingAttributeCompletenessResult_Serialization()
        {
            OpenBuildingAttributeCompletenessResult openBuildingAttributeCompletenessResult_Flagged = new(29861, "register", "height", Constants.OpenBuildingAttributeRole.Height, 5, 3, 1, 1, 1);
            OpenBuildingAttributeCompletenessResult openBuildingAttributeCompletenessResult_Unflagged = new(29861, "register", "fid", null, 5, 2, null, null, null);

            foreach ((OpenBuildingAttributeCompletenessResult openBuildingAttributeCompletenessResult, int countyId, string? primarySource, string? attributeKey, string? attributeRole, long rowCount, long nonNullCount, long? measuredCount, long? estimatedCount, long? unknownCount) in new[]
            {
                (openBuildingAttributeCompletenessResult_Flagged, 29861, "register", "height", Constants.OpenBuildingAttributeRole.Height, 5L, 3L, (long?)1, (long?)1, (long?)1),
                (openBuildingAttributeCompletenessResult_Unflagged, 29861, "register", "fid", null, 5L, 2L, (long?)null, (long?)null, (long?)null),
            })
            {
                string? json = Core.Convert.ToSystem_String(openBuildingAttributeCompletenessResult);
                Assert.NotNull(json);

                OpenBuildingAttributeCompletenessResult? openBuildingAttributeCompletenessResult_Json = Core.Convert.ToDiGi<OpenBuildingAttributeCompletenessResult>(json)?.FirstOrDefault();
                Assert.NotNull(openBuildingAttributeCompletenessResult_Json);

                OpenBuildingAttributeCompletenessResult openBuildingAttributeCompletenessResult_Copy = new(openBuildingAttributeCompletenessResult);

                foreach (OpenBuildingAttributeCompletenessResult openBuildingAttributeCompletenessResult_Temp in new[] { openBuildingAttributeCompletenessResult, openBuildingAttributeCompletenessResult_Json, openBuildingAttributeCompletenessResult_Copy })
                {
                    Assert.Equal(countyId, openBuildingAttributeCompletenessResult_Temp.CountyId);
                    Assert.Equal(primarySource, openBuildingAttributeCompletenessResult_Temp.PrimarySource);
                    Assert.Equal(attributeKey, openBuildingAttributeCompletenessResult_Temp.AttributeKey);
                    Assert.Equal(attributeRole, openBuildingAttributeCompletenessResult_Temp.AttributeRole);
                    Assert.Equal(rowCount, openBuildingAttributeCompletenessResult_Temp.RowCount);
                    Assert.Equal(nonNullCount, openBuildingAttributeCompletenessResult_Temp.NonNullCount);
                    Assert.Equal(measuredCount, openBuildingAttributeCompletenessResult_Temp.MeasuredCount);
                    Assert.Equal(estimatedCount, openBuildingAttributeCompletenessResult_Temp.EstimatedCount);
                    Assert.Equal(unknownCount, openBuildingAttributeCompletenessResult_Temp.UnknownCount);
                }

                Core.xUnit.Query.SerializationCheck(openBuildingAttributeCompletenessResult);
            }

            CultureInfo cultureInfo_Current = CultureInfo.CurrentCulture;

            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("pl-PL");

                string? json = Core.Convert.ToSystem_String(openBuildingAttributeCompletenessResult_Flagged);
                Assert.NotNull(json);

                OpenBuildingAttributeCompletenessResult? openBuildingAttributeCompletenessResult_Json = Core.Convert.ToDiGi<OpenBuildingAttributeCompletenessResult>(json)?.FirstOrDefault();
                Assert.NotNull(openBuildingAttributeCompletenessResult_Json);

                Assert.Equal("height", openBuildingAttributeCompletenessResult_Json.AttributeKey);
                Assert.Equal("register", openBuildingAttributeCompletenessResult_Json.PrimarySource);
                Assert.Equal(5L, openBuildingAttributeCompletenessResult_Json.RowCount);
                Assert.Equal(3L, openBuildingAttributeCompletenessResult_Json.NonNullCount);
                Assert.Equal((long?)1, openBuildingAttributeCompletenessResult_Json.MeasuredCount);
                Assert.Equal((long?)1, openBuildingAttributeCompletenessResult_Json.EstimatedCount);
                Assert.Equal((long?)1, openBuildingAttributeCompletenessResult_Json.UnknownCount);
            }
            finally
            {
                CultureInfo.CurrentCulture = cultureInfo_Current;
            }
        }

        /// <summary>
        /// Verifies that the attribute map answers null for an unusable dataset key and, for every served dataset, holds a non-empty list of attributes with unique keys, a known role and a flag whose value sets follow from the flag (DiGi.GIS.PostgreSQL#160).
        /// <para>Entries are pinned by name - the flagged height of eubucco, the unflagged building of osm, both year built keys of osm (the standard start_date tag and building:start_date), the height of osm and the role-less confidence of microsoft - so a re-ordered or re-keyed map cannot pass unnoticed. A flag implies both value sets; the absence of a flag implies both are null even where a role is set, because a role without a flag counts values only.</para>
        /// </summary>
        [Fact]
        public void OpenBuildingAttributes_MapCoversEveryDataset()
        {
            Assert.Null(Query.OpenBuildingAttributes(null));
            Assert.Null(Query.OpenBuildingAttributes("zzz"));

            string[] attributeRoles = [Constants.OpenBuildingAttributeRole.Height, Constants.OpenBuildingAttributeRole.Levels, Constants.OpenBuildingAttributeRole.Function, Constants.OpenBuildingAttributeRole.YearBuilt];

            foreach (string datasetKey in new[] { "eubucco", "overture", "osm", "dbsm", "microsoft", "ghs_obat" })
            {
                List<OpenBuildingAttribute>? openBuildingAttributes = Query.OpenBuildingAttributes(datasetKey);
                Assert.NotNull(openBuildingAttributes);
                Assert.NotEmpty(openBuildingAttributes);

                List<string> attributeKeys = [];

                foreach (OpenBuildingAttribute openBuildingAttribute_Temp in openBuildingAttributes)
                {
                    Assert.False(string.IsNullOrWhiteSpace(openBuildingAttribute_Temp.Key));
                    Assert.DoesNotContain(openBuildingAttribute_Temp.Key, attributeKeys);
                    attributeKeys.Add(openBuildingAttribute_Temp.Key);

                    Assert.True(openBuildingAttribute_Temp.Role is null || attributeRoles.Contains(openBuildingAttribute_Temp.Role), $"the attribute {openBuildingAttribute_Temp.Key} of {datasetKey} carries the unknown role {openBuildingAttribute_Temp.Role}.");

                    if (openBuildingAttribute_Temp.FlagKey is not null)
                    {
                        Assert.NotNull(openBuildingAttribute_Temp.MeasuredValues);
                        Assert.NotNull(openBuildingAttribute_Temp.EstimatedValues);
                    }
                    else
                    {
                        Assert.Null(openBuildingAttribute_Temp.MeasuredValues);
                        Assert.Null(openBuildingAttribute_Temp.EstimatedValues);
                    }
                }
            }

            List<OpenBuildingAttribute>? eubuccoAttributes = Query.OpenBuildingAttributes("eubucco");
            Assert.NotNull(eubuccoAttributes);

            OpenBuildingAttribute openBuildingAttribute = Assert.Single(eubuccoAttributes, x => x.Key == "height");
            Assert.Equal(Constants.OpenBuildingAttributeRole.Height, openBuildingAttribute.Role);
            Assert.Equal("height_source", openBuildingAttribute.FlagKey);

            List<OpenBuildingAttribute>? osmAttributes = Query.OpenBuildingAttributes("osm");
            Assert.NotNull(osmAttributes);

            openBuildingAttribute = Assert.Single(osmAttributes, x => x.Key == "building");
            Assert.Equal(Constants.OpenBuildingAttributeRole.Function, openBuildingAttribute.Role);
            Assert.Null(openBuildingAttribute.FlagKey);

            foreach (string attributeKey in new[] { "start_date", "building:start_date" })
            {
                openBuildingAttribute = Assert.Single(osmAttributes, x => x.Key == attributeKey);
                Assert.Equal(Constants.OpenBuildingAttributeRole.YearBuilt, openBuildingAttribute.Role);
                Assert.Null(openBuildingAttribute.FlagKey);
            }

            openBuildingAttribute = Assert.Single(osmAttributes, x => x.Key == "height");
            Assert.Equal(Constants.OpenBuildingAttributeRole.Height, openBuildingAttribute.Role);
            Assert.Null(openBuildingAttribute.FlagKey);

            List<OpenBuildingAttribute>? microsoftAttributes = Query.OpenBuildingAttributes("microsoft");
            Assert.NotNull(microsoftAttributes);

            openBuildingAttribute = Assert.Single(microsoftAttributes, x => x.Key == "confidence");
            Assert.Null(openBuildingAttribute.Role);
        }

        /// <summary>
        /// Verifies that the attribute completeness read refuses a missing connection with null, for a known and for an unknown dataset key alike, so the endpoint can tell "nothing to measure" from an empty measurement (DiGi.GIS.PostgreSQL#160).
        /// </summary>
        [Fact]
        public async Task OpenBuilding_GetAttributeCompleteness_RefusesWithoutAConnection()
        {
            Assert.Null(await OpenBuildingPostgreSQLConverter.GetAttributeCompletenessByCountyIdsAsync(null, "eubucco", [1]));
            Assert.Null(await OpenBuildingPostgreSQLConverter.GetAttributeCompletenessByCountyIdsAsync(null, "zzz", [1]));
        }

        /// <summary>
        /// Verifies, on the throwaway test databases (the scratch county on Main, every open building table on Storage), that the attribute completeness read counts the scope once per county part, primary source and mapped attribute key (DiGi.GIS.PostgreSQL#160).
        /// <para>Six footprints are imported into one guid-based scratch county part of <c>eubucco_building_2d</c>: five carry the register provenance, the sixth the osm one, and their attribute bags cover a measured height, an estimated one, a <c>nan</c> one, an absent height key, a JSON-null height key and the osm height. Scoped to that part the read answers exactly 60 rows - the 30 mapped eubucco keys against the two primary sources - and the flag counts of the height, floors, fid and height_source rows are asserted exactly; every row obeys <c>measured + estimated + unknown == non-null</c> whenever the flag is defined. A wider scope answers the same rows, an absent county part answers an empty list, an unscoped read still holds the row, <c>ghs_obat</c> answers an empty list rather than null and an unknown key answers null. The scratch county, its partition and the register row are removed in <c>finally</c>. Medium test (a live database server).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task OpenBuilding_GetAttributeCompleteness_CountsTheScopeByAttribute()
        {
            (ConnectionData connectionData_Main, ConnectionData connectionData_Storage) = TestConnectionDatas();

            await using NpgsqlConnection? npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_Main);
            Assert.NotNull(npgsqlConnection);
            await npgsqlConnection.OpenAsync();

            await using NpgsqlConnection? npgsqlConnection_Storage = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_Storage);
            Assert.NotNull(npgsqlConnection_Storage);
            await npgsqlConnection_Storage.OpenAsync();

            string reference = $"xunit-open-building-{Guid.NewGuid():N}";
            string code = $"TST{Guid.NewGuid():N}";
            string version = $"TST-{Guid.NewGuid():N}";
            int? countyId = null;

            try
            {
                countyId = await OpenBuilding_ScratchCountyIdAsync(npgsqlConnection, reference, code);
                Assert.True(await OpenBuildingPostgreSQLConverter.CreateTablesAsync(npgsqlConnection_Storage), "the open building tables could not be created on the throwaway Storage test database.");
                List<AdministrativeAreal2D> counties = await OpenBuilding_CountiesAsync(npgsqlConnection);

                JsonObject attributes_A = new() { ["height"] = 12.5, ["height_source"] = "gov-poland" };
                JsonObject attributes_B = new() { ["height"] = 9.5, ["height_source"] = "estimated" };
                JsonObject attributes_C = new() { ["height"] = 8.0, ["height_source"] = "nan" };
                JsonObject attributes_D = new() { ["name"] = "xunit-d" };
                JsonObject attributes_E = new() { ["height"] = null };
                JsonObject attributes_F = new() { ["height"] = 7.0, ["height_source"] = "osm" };

                // The JSON-null fixture: the height key of the fifth footprint is present and holds a JSON null,
                // which is what separates it from the absent key of the fourth one.
                Assert.True(attributes_E.ContainsKey("height"));
                Assert.Equal("{\"height\":null}", attributes_E.ToJsonString());

                JsonObject provenance_Register = new() { ["geometry_source"] = "gov-poland-xunit" };
                JsonObject provenance_Osm = new() { ["geometry_source"] = "osm" };

                Footprint[] footprints =
                [
                    OpenBuilding_AttributeFootprint("xunit-attribute-a", attributes_A, provenance_Register),
                    OpenBuilding_AttributeFootprint("xunit-attribute-b", attributes_B, provenance_Register),
                    OpenBuilding_AttributeFootprint("xunit-attribute-c", attributes_C, provenance_Register),
                    OpenBuilding_AttributeFootprint("xunit-attribute-d", attributes_D, provenance_Register),
                    OpenBuilding_AttributeFootprint("xunit-attribute-e", attributes_E, provenance_Register),
                    OpenBuilding_AttributeFootprint("xunit-attribute-f", attributes_F, provenance_Osm),
                ];

                OpenBuildingPostgreSQLConverter openBuildingPostgreSQLConverter = new(connectionData_Storage);

                OpenBuildingImportResult? openBuildingImportResult = await openBuildingPostgreSQLConverter.ImportAsync(
                    OpenBuilding_Stream(footprints, default),
                    new BuildingDatasetRelease("eubucco", version, DateTime.Today),
                    [countyId.Value],
                    counties,
                    cancellationToken: default);

                Assert.NotNull(openBuildingImportResult);
                Assert.Equal(6L, openBuildingImportResult.RowCount);

                List<OpenBuildingAttributeCompletenessResult>? openBuildingAttributeCompletenessResults = await OpenBuildingPostgreSQLConverter.GetAttributeCompletenessByCountyIdsAsync(npgsqlConnection_Storage, "eubucco", [countyId.Value]);
                Assert.NotNull(openBuildingAttributeCompletenessResults);
                Assert.All(openBuildingAttributeCompletenessResults, x => Assert.Equal(countyId.Value, x.CountyId));
                Assert.Equal(60, openBuildingAttributeCompletenessResults.Count);

                OpenBuildingAttributeCompletenessResult openBuildingAttributeCompletenessResult = Assert.Single(openBuildingAttributeCompletenessResults, x => x.AttributeKey == "height" && x.PrimarySource == "register");
                Assert.Equal(Constants.OpenBuildingAttributeRole.Height, openBuildingAttributeCompletenessResult.AttributeRole);
                Assert.Equal(5L, openBuildingAttributeCompletenessResult.RowCount);
                Assert.Equal(3L, openBuildingAttributeCompletenessResult.NonNullCount);
                Assert.Equal((long?)1, openBuildingAttributeCompletenessResult.MeasuredCount);
                Assert.Equal((long?)1, openBuildingAttributeCompletenessResult.EstimatedCount);
                Assert.Equal((long?)1, openBuildingAttributeCompletenessResult.UnknownCount);

                openBuildingAttributeCompletenessResult = Assert.Single(openBuildingAttributeCompletenessResults, x => x.AttributeKey == "height" && x.PrimarySource == "osm");
                Assert.Equal(1L, openBuildingAttributeCompletenessResult.RowCount);
                Assert.Equal(1L, openBuildingAttributeCompletenessResult.NonNullCount);
                Assert.Equal((long?)1, openBuildingAttributeCompletenessResult.MeasuredCount);
                Assert.Equal((long?)0L, openBuildingAttributeCompletenessResult.EstimatedCount);
                Assert.Equal((long?)0L, openBuildingAttributeCompletenessResult.UnknownCount);

                openBuildingAttributeCompletenessResult = Assert.Single(openBuildingAttributeCompletenessResults, x => x.AttributeKey == "floors" && x.PrimarySource == "register");
                Assert.Equal(5L, openBuildingAttributeCompletenessResult.RowCount);
                Assert.Equal(0L, openBuildingAttributeCompletenessResult.NonNullCount);
                Assert.Equal((long?)0L, openBuildingAttributeCompletenessResult.MeasuredCount);
                Assert.Equal((long?)0L, openBuildingAttributeCompletenessResult.EstimatedCount);
                Assert.Equal((long?)0L, openBuildingAttributeCompletenessResult.UnknownCount);

                openBuildingAttributeCompletenessResult = Assert.Single(openBuildingAttributeCompletenessResults, x => x.AttributeKey == "fid" && x.PrimarySource == "register");
                Assert.Equal(5L, openBuildingAttributeCompletenessResult.RowCount);
                Assert.Equal(0L, openBuildingAttributeCompletenessResult.NonNullCount);
                Assert.Null(openBuildingAttributeCompletenessResult.MeasuredCount);

                openBuildingAttributeCompletenessResult = Assert.Single(openBuildingAttributeCompletenessResults, x => x.AttributeKey == "height_source" && x.PrimarySource == "register");
                Assert.Null(openBuildingAttributeCompletenessResult.AttributeRole);
                Assert.Equal(3L, openBuildingAttributeCompletenessResult.NonNullCount);
                Assert.Null(openBuildingAttributeCompletenessResult.MeasuredCount);

                foreach (OpenBuildingAttributeCompletenessResult openBuildingAttributeCompletenessResult_Temp in openBuildingAttributeCompletenessResults)
                {
                    if (openBuildingAttributeCompletenessResult_Temp.MeasuredCount is not null)
                    {
                        Assert.Equal(openBuildingAttributeCompletenessResult_Temp.NonNullCount, openBuildingAttributeCompletenessResult_Temp.MeasuredCount.Value + openBuildingAttributeCompletenessResult_Temp.EstimatedCount!.Value + openBuildingAttributeCompletenessResult_Temp.UnknownCount!.Value);
                        Assert.True(openBuildingAttributeCompletenessResult_Temp.NonNullCount <= openBuildingAttributeCompletenessResult_Temp.RowCount);
                    }
                    else
                    {
                        Assert.Null(openBuildingAttributeCompletenessResult_Temp.EstimatedCount);
                        Assert.Null(openBuildingAttributeCompletenessResult_Temp.UnknownCount);
                    }
                }

                // An id no county part can have (the scratch id is a fresh identity value, far below it).
                int countyId_Absent = int.MaxValue;

                List<OpenBuildingAttributeCompletenessResult>? openBuildingAttributeCompletenessResults_Wider = await OpenBuildingPostgreSQLConverter.GetAttributeCompletenessByCountyIdsAsync(npgsqlConnection_Storage, "eubucco", [countyId.Value, countyId_Absent]);
                Assert.NotNull(openBuildingAttributeCompletenessResults_Wider);
                Assert.Equal(60, openBuildingAttributeCompletenessResults_Wider.Count);

                List<OpenBuildingAttributeCompletenessResult>? openBuildingAttributeCompletenessResults_Absent = await OpenBuildingPostgreSQLConverter.GetAttributeCompletenessByCountyIdsAsync(npgsqlConnection_Storage, "eubucco", [countyId_Absent]);
                Assert.NotNull(openBuildingAttributeCompletenessResults_Absent);
                Assert.Empty(openBuildingAttributeCompletenessResults_Absent);

                List<OpenBuildingAttributeCompletenessResult>? openBuildingAttributeCompletenessResults_Unscoped = await OpenBuildingPostgreSQLConverter.GetAttributeCompletenessByCountyIdsAsync(npgsqlConnection_Storage, "eubucco");
                Assert.NotNull(openBuildingAttributeCompletenessResults_Unscoped);
                Assert.Contains(openBuildingAttributeCompletenessResults_Unscoped, x => x.CountyId == countyId.Value && x.AttributeKey == "height" && x.PrimarySource == "register");

                List<OpenBuildingAttributeCompletenessResult>? openBuildingAttributeCompletenessResults_GHSOBAT = await OpenBuildingPostgreSQLConverter.GetAttributeCompletenessByCountyIdsAsync(npgsqlConnection_Storage, "ghs_obat", [countyId.Value]);
                Assert.NotNull(openBuildingAttributeCompletenessResults_GHSOBAT);
                Assert.Empty(openBuildingAttributeCompletenessResults_GHSOBAT);

                Assert.Null(await OpenBuildingPostgreSQLConverter.GetAttributeCompletenessByCountyIdsAsync(npgsqlConnection_Storage, "zzz", [countyId.Value]));
            }
            finally
            {
                await OpenBuilding_CleanupAsync(npgsqlConnection, npgsqlConnection_Storage, [reference], [version], countyId);
            }
        }

        /// <summary>
        /// Verifies that the attribute completeness read answers null when the dataset table does not exist, so the endpoint can tell "nothing to measure" from an empty measurement (DiGi.GIS.PostgreSQL#160).
        /// <para>The <c>microsoft_building_2d</c> table is dropped on the throwaway Storage test database and the read is scoped to a county id; the converter's idempotent <c>CreateTablesAsync</c> restores the table in <c>finally</c>, so the other facts keep their precondition. Medium test (a live database server).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task OpenBuilding_GetAttributeCompleteness_MissingTableAnswersNull()
        {
            (ConnectionData connectionData_Main, ConnectionData connectionData_Storage) = TestConnectionDatas();

            await using NpgsqlConnection? npgsqlConnection_Storage = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_Storage);
            Assert.NotNull(npgsqlConnection_Storage);
            await npgsqlConnection_Storage.OpenAsync();

            try
            {
                await ExecuteAsync(npgsqlConnection_Storage, "DROP TABLE IF EXISTS microsoft_building_2d;");

                Assert.Null(await OpenBuildingPostgreSQLConverter.GetAttributeCompletenessByCountyIdsAsync(npgsqlConnection_Storage, "microsoft", [1]));
            }
            finally
            {
                Assert.True(await OpenBuildingPostgreSQLConverter.CreateTablesAsync(npgsqlConnection_Storage), "the open building tables could not be restored on the throwaway Storage test database.");
            }
        }

        /// <summary>
        /// Builds a small square footprint centred on the scratch centre, carrying the given attribute bag and provenance, for the attribute completeness facts.
        /// </summary>
        /// <param name="sourceId">The source identity of the footprint.</param>
        /// <param name="attributes">The attribute bag written next to the footprint.</param>
        /// <param name="provenance">The provenance bag deciding the primary source of the row.</param>
        /// <returns>The footprint.</returns>
        private static Footprint OpenBuilding_AttributeFootprint(string sourceId, JsonObject attributes, JsonObject provenance)
        {
            Point3D? point3D = GIS.Convert.ToEPSG4326(new Point2D(openBuilding_ScratchX, openBuilding_ScratchY));
            Assert.NotNull(point3D);

            Polygon2D polygon2D = new(
            [
                new Point2D(point3D.X - 0.0001, point3D.Y - 0.0001),
                new Point2D(point3D.X + 0.0001, point3D.Y - 0.0001),
                new Point2D(point3D.X + 0.0001, point3D.Y + 0.0001),
                new Point2D(point3D.X - 0.0001, point3D.Y + 0.0001),
            ]);

            PolygonalFace2D? polygonalFace2D = Geometry.Planar.Create.PolygonalFace2D(polygon2D);
            Assert.NotNull(polygonalFace2D);

            return new Footprint(sourceId, 4326, polygonalFace2D, attributes, provenance, null);
        }
    }
}

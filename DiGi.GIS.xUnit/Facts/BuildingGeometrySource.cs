using DiGi.BDOT10k.Classes;
using DiGi.BDOT10k.Enums;
using DiGi.Geometry.Planar.Classes;
using DiGi.GIS.Classes;
using DiGi.GIS.Enums;
using DiGi.GML.Classes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;

namespace DiGi.GIS.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the mapping of every BDOT10k geometry source (DiGi-Organization/DiGi.GIS#24): none falls through to <see cref="BuildingGeometrySource.Undefined"/>, no two share a value, and each keeps the text of the code list.
        /// </summary>
        [Fact]
        public void Convert_ToDiGi_BuildingGeometrySource()
        {
            List<BuildingGeometrySource> buildingGeometrySources = [];
            foreach (OT_ZrodloDanych oT_ZrodloDanych in Enum.GetValues<OT_ZrodloDanych>())
            {
                BuildingGeometrySource buildingGeometrySource = oT_ZrodloDanych.ToDiGi();

                Assert.NotEqual(BuildingGeometrySource.Undefined, buildingGeometrySource);
                Assert.Equal(GML.Query.Description(oT_ZrodloDanych), GML.Query.Description(buildingGeometrySource));

                buildingGeometrySources.Add(buildingGeometrySource);
            }

            Assert.Equal(Enum.GetValues<BuildingGeometrySource>().Length - 1, buildingGeometrySources.Distinct().Count());
        }

        /// <summary>
        /// Tests that the geometry source of a <see cref="Building2D"/> survives a copy and a serialization round trip, and that JSON written before it was carried reads back as <see cref="BuildingGeometrySource.Undefined"/> (DiGi-Organization/DiGi.GIS#24).
        /// </summary>
        [Fact]
        public void Building2D_GeometrySource()
        {
            PolygonalFace2D? polygonalFace2D = Geometry.Planar.Create.PolygonalFace2D(new Point2D(0, 0), new Point2D(10, 0), new Point2D(10, 8), new Point2D(0, 8));
            Assert.NotNull(polygonalFace2D);

            Building2D building2D = new(Guid.NewGuid(), "B", polygonalFace2D, 2, null, null, [BuildingSpecificFunction.single_family_building], BuildingGeometrySource.Orthophoto);

            Assert.Equal(BuildingGeometrySource.Orthophoto, new Building2D(building2D).GeometrySource);
            Core.xUnit.Query.SerializationCheck(building2D);

            string? json = Core.Convert.ToSystem_String(building2D);
            Assert.NotNull(json);
            Assert.Equal(BuildingGeometrySource.Orthophoto, Core.Convert.ToDiGi<Building2D>(json)?.FirstOrDefault()?.GeometrySource);

            JsonObject jsonObject = JsonNode.Parse(json)!.AsObject();
            Assert.True(jsonObject.Remove(nameof(building2D.GeometrySource)));

            Building2D? building2D_Old = Core.Convert.ToDiGi<Building2D>(jsonObject.ToJsonString())?.FirstOrDefault();
            Assert.NotNull(building2D_Old);
            Assert.Equal(BuildingGeometrySource.Undefined, building2D_Old.GeometrySource);

            // The constructor without a source is the one existing callers use.
            Assert.Equal(BuildingGeometrySource.Undefined, new Building2D(Guid.NewGuid(), "B", polygonalFace2D, 2, null, null, [BuildingSpecificFunction.single_family_building]).GeometrySource);
        }

        /// <summary>
        /// Tests the geometry source read from BDOT10k GML (DiGi-Organization/DiGi.GIS#24).
        /// <para>The fixture <c>BDOT10k_BuildingGeometrySource.xml</c> holds one real <c>OT_BUBD_A</c> three times: stating <c>EGiB</c>, stating <c>ortofotomapa</c>, and without the element.</para>
        /// <para>The known limitation: the reader starts every object from <c>inne</c>, so the building without the element reads as <see cref="BuildingGeometrySource.Other"/>, not as <see cref="BuildingGeometrySource.Undefined"/>.</para>
        /// </summary>
        [Fact]
        public void Convert_ToDiGi_Building2D_GeometrySource()
        {
            string? path = Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), "BDOT10k_BuildingGeometrySource.xml");
            Assert.False(string.IsNullOrWhiteSpace(path));

            using FileStream fileStream = File.OpenRead(path);
            FeatureCollection? featureCollection = GML.Convert.ToGML<FeatureCollection>(fileStream)?.FirstOrDefault();
            Assert.NotNull(featureCollection);

            List<Building2D?> building2Ds = [.. featureCollection.featureMember!.OfType<OT_BUBD_A>().OrderBy(x => x.lokalnyId, StringComparer.Ordinal).Select(x => x.ToDiGi())];

            Assert.Equal([BuildingGeometrySource.EGiB, BuildingGeometrySource.Orthophoto, BuildingGeometrySource.Other], building2Ds.Select(x => x!.GeometrySource));
        }
    }
}

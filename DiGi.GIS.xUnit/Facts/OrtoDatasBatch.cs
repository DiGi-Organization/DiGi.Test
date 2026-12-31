using DiGi.Core;
using System.Linq;

namespace DiGi.GIS.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Builds an update queue entry with every member populated, asserts each property, round-trips the string form, asserts a direct copy, and runs the serialization check.
        /// </summary>
        [Fact]
        public void OrtoDatasBatchItem_Serialization()
        {
            Classes.Building2D building2D = new(System.Guid.NewGuid(), "B1", Geometry.Planar.Create.PolygonalFace2D(new Geometry.Planar.Classes.Polygon2D([new Geometry.Planar.Classes.Point2D(0, 0), new Geometry.Planar.Classes.Point2D(20, 0), new Geometry.Planar.Classes.Point2D(20, 10), new Geometry.Planar.Classes.Point2D(0, 10)]), null), 1, null, null, []);

            Classes.OrtoDatasBatchItem ortoDatasBatchItem = new(17, 1465, building2D);

            Assert.Equal(17, ortoDatasBatchItem.Id);
            Assert.Equal(1465, ortoDatasBatchItem.CountyId);
            Assert.NotNull(ortoDatasBatchItem.Building2D);

            //The building is handed out as a clone, never as the instance that went in.
            Assert.NotSame(building2D, ortoDatasBatchItem.Building2D);
            Assert.Equal(building2D.Reference, ortoDatasBatchItem.Building2D?.Reference);

            string? json = ortoDatasBatchItem.ToSystem_String();
            Assert.NotNull(json);

            Classes.OrtoDatasBatchItem? ortoDatasBatchItem_RoundTripped = Core.Convert.ToDiGi<Classes.OrtoDatasBatchItem>(json)?.FirstOrDefault();
            Assert.NotNull(ortoDatasBatchItem_RoundTripped);

            Assert.Equal(ortoDatasBatchItem.Id, ortoDatasBatchItem_RoundTripped.Id);
            Assert.Equal(ortoDatasBatchItem.CountyId, ortoDatasBatchItem_RoundTripped.CountyId);
            Assert.NotNull(ortoDatasBatchItem_RoundTripped.Building2D);
            Assert.Equal(ortoDatasBatchItem.Building2D?.Reference, ortoDatasBatchItem_RoundTripped.Building2D?.Reference);

            //Copy constructor: Clone() (used by SerializationCheck) is a JSON round-trip, not the copy constructor, so the copy leg needs its own direct assertion.
            Classes.OrtoDatasBatchItem ortoDatasBatchItem_Copy = new(ortoDatasBatchItem);

            Assert.Equal(ortoDatasBatchItem.Id, ortoDatasBatchItem_Copy.Id);
            Assert.Equal(ortoDatasBatchItem.CountyId, ortoDatasBatchItem_Copy.CountyId);
            Assert.NotNull(ortoDatasBatchItem_Copy.Building2D);
            Assert.NotSame(ortoDatasBatchItem.Building2D, ortoDatasBatchItem_Copy.Building2D);
            Assert.Equal(ortoDatasBatchItem.Building2D?.Reference, ortoDatasBatchItem_Copy.Building2D?.Reference);

            Core.xUnit.Query.SerializationCheck(ortoDatasBatchItem);
        }

        /// <summary>
        /// Builds a batch with every member off the constructor default, asserts each property, round-trips the string form, asserts a direct copy, and runs the serialization check.
        /// </summary>
        [Fact]
        public void OrtoDatasBatch_Serialization()
        {
            Classes.Building2D building2D = new(System.Guid.NewGuid(), "B1", Geometry.Planar.Create.PolygonalFace2D(new Geometry.Planar.Classes.Polygon2D([new Geometry.Planar.Classes.Point2D(0, 0), new Geometry.Planar.Classes.Point2D(20, 0), new Geometry.Planar.Classes.Point2D(20, 10), new Geometry.Planar.Classes.Point2D(0, 10)]), null), 1, null, null, []);

            Classes.OrtoDatasBatchItem ortoDatasBatchItem = new(17, 1465, building2D);

            Classes.OrtoDatasBatch ortoDatasBatch = new([ortoDatasBatchItem], new DiGi.Core.Classes.Range<int>(2010, 2015), 7, 256, false, false);

            Assert.Equal(7, ortoDatasBatch.Offset);
            Assert.Equal(256, ortoDatasBatch.Width);
            Assert.False(ortoDatasBatch.Reduce);
            Assert.False(ortoDatasBatch.Squared);
            Assert.Equal(new DiGi.Core.Classes.Range<int>(2010, 2015), ortoDatasBatch.Years);
            Assert.NotNull(ortoDatasBatch.OrtoDatasBatchItems);
            Assert.Single(ortoDatasBatch.OrtoDatasBatchItems);

            Classes.OrtoDatasBatchItem? ortoDatasBatchItem_Asserted = ortoDatasBatch.OrtoDatasBatchItems.FirstOrDefault();
            Assert.NotNull(ortoDatasBatchItem_Asserted);
            Assert.Equal(ortoDatasBatchItem.Id, ortoDatasBatchItem_Asserted.Id);
            Assert.Equal(ortoDatasBatchItem.CountyId, ortoDatasBatchItem_Asserted.CountyId);
            Assert.NotNull(ortoDatasBatchItem_Asserted.Building2D);
            Assert.Equal(ortoDatasBatchItem.Building2D?.Reference, ortoDatasBatchItem_Asserted.Building2D?.Reference);

            string? json = ortoDatasBatch.ToSystem_String();
            Assert.NotNull(json);

            Classes.OrtoDatasBatch? ortoDatasBatch_RoundTripped = Core.Convert.ToDiGi<Classes.OrtoDatasBatch>(json)?.FirstOrDefault();
            Assert.NotNull(ortoDatasBatch_RoundTripped);

            Assert.Equal(ortoDatasBatch.Offset, ortoDatasBatch_RoundTripped.Offset);
            Assert.Equal(ortoDatasBatch.Width, ortoDatasBatch_RoundTripped.Width);
            Assert.Equal(ortoDatasBatch.Reduce, ortoDatasBatch_RoundTripped.Reduce);
            Assert.Equal(ortoDatasBatch.Squared, ortoDatasBatch_RoundTripped.Squared);
            Assert.Equal(ortoDatasBatch.Years, ortoDatasBatch_RoundTripped.Years);
            Assert.NotNull(ortoDatasBatch_RoundTripped.OrtoDatasBatchItems);
            Assert.Single(ortoDatasBatch_RoundTripped.OrtoDatasBatchItems);

            Classes.OrtoDatasBatchItem? ortoDatasBatchItem_RoundTripped_Asserted = ortoDatasBatch_RoundTripped.OrtoDatasBatchItems.FirstOrDefault();
            Assert.NotNull(ortoDatasBatchItem_RoundTripped_Asserted);
            Assert.Equal(ortoDatasBatchItem.Id, ortoDatasBatchItem_RoundTripped_Asserted.Id);
            Assert.Equal(ortoDatasBatchItem.CountyId, ortoDatasBatchItem_RoundTripped_Asserted.CountyId);
            Assert.NotNull(ortoDatasBatchItem_RoundTripped_Asserted.Building2D);
            Assert.Equal(ortoDatasBatchItem.Building2D?.Reference, ortoDatasBatchItem_RoundTripped_Asserted.Building2D?.Reference);

            //Copy constructor: Clone() (used by SerializationCheck) is a JSON round-trip, not the copy constructor, so the copy leg needs its own direct assertion.
            Classes.OrtoDatasBatch ortoDatasBatch_Copy = new(ortoDatasBatch);

            Assert.Equal(ortoDatasBatch.Offset, ortoDatasBatch_Copy.Offset);
            Assert.Equal(ortoDatasBatch.Width, ortoDatasBatch_Copy.Width);
            Assert.Equal(ortoDatasBatch.Reduce, ortoDatasBatch_Copy.Reduce);
            Assert.Equal(ortoDatasBatch.Squared, ortoDatasBatch_Copy.Squared);
            Assert.Equal(ortoDatasBatch.Years, ortoDatasBatch_Copy.Years);
            Assert.NotNull(ortoDatasBatch_Copy.OrtoDatasBatchItems);
            Assert.Single(ortoDatasBatch_Copy.OrtoDatasBatchItems);

            Classes.OrtoDatasBatchItem? ortoDatasBatchItem_Copy_Asserted = ortoDatasBatch_Copy.OrtoDatasBatchItems.FirstOrDefault();
            Assert.NotNull(ortoDatasBatchItem_Copy_Asserted);
            Assert.Equal(ortoDatasBatchItem.Id, ortoDatasBatchItem_Copy_Asserted.Id);
            Assert.Equal(ortoDatasBatchItem.CountyId, ortoDatasBatchItem_Copy_Asserted.CountyId);
            Assert.NotNull(ortoDatasBatchItem_Copy_Asserted.Building2D);
            Assert.Equal(ortoDatasBatchItem.Building2D?.Reference, ortoDatasBatchItem_Copy_Asserted.Building2D?.Reference);

            Core.xUnit.Query.SerializationCheck(ortoDatasBatch);
        }

        /// <summary>
        /// Builds a result with every member populated, asserts each property, round-trips the string form, asserts a direct copy, and runs the serialization check.
        /// </summary>
        [Fact]
        public void OrtoDatasBatchResult_Serialization()
        {
            Classes.OrtoDatas ortoDatas = new("B1", [new Classes.OrtoData(new System.DateTime(2011, 1, 1), [255, 216, 1], 2, new Geometry.Planar.Classes.Point2D(1, 2))]);

            Classes.OrtoDatasBatchResult ortoDatasBatchResult = new([ortoDatas], ["B1"], ["B2"]);

            Assert.NotNull(ortoDatasBatchResult.OrtoDatasList);
            Assert.Single(ortoDatasBatchResult.OrtoDatasList);
            Assert.NotNull(ortoDatasBatchResult.References_Empty);
            Assert.Equal(["B1"], ortoDatasBatchResult.References_Empty);
            Assert.NotNull(ortoDatasBatchResult.References_Failed);
            Assert.Equal(["B2"], ortoDatasBatchResult.References_Failed);

            Classes.OrtoDatas? ortoDatas_Asserted = ortoDatasBatchResult.OrtoDatasList.FirstOrDefault();
            Assert.NotNull(ortoDatas_Asserted);
            Assert.Equal(ortoDatas.Reference, ortoDatas_Asserted.Reference);

            string? json = ortoDatasBatchResult.ToSystem_String();
            Assert.NotNull(json);

            Classes.OrtoDatasBatchResult? ortoDatasBatchResult_RoundTripped = Core.Convert.ToDiGi<Classes.OrtoDatasBatchResult>(json)?.FirstOrDefault();
            Assert.NotNull(ortoDatasBatchResult_RoundTripped);

            Assert.NotNull(ortoDatasBatchResult_RoundTripped.OrtoDatasList);
            Assert.Single(ortoDatasBatchResult_RoundTripped.OrtoDatasList);
            Assert.NotNull(ortoDatasBatchResult_RoundTripped.References_Empty);
            Assert.Equal(ortoDatasBatchResult.References_Empty, ortoDatasBatchResult_RoundTripped.References_Empty);
            Assert.NotNull(ortoDatasBatchResult_RoundTripped.References_Failed);
            Assert.Equal(ortoDatasBatchResult.References_Failed, ortoDatasBatchResult_RoundTripped.References_Failed);

            Classes.OrtoDatas? ortoDatas_RoundTripped_Asserted = ortoDatasBatchResult_RoundTripped.OrtoDatasList.FirstOrDefault();
            Assert.NotNull(ortoDatas_RoundTripped_Asserted);
            Assert.Equal(ortoDatas.Reference, ortoDatas_RoundTripped_Asserted.Reference);

            //Copy constructor: Clone() (used by SerializationCheck) is a JSON round-trip, not the copy constructor, so the copy leg needs its own direct assertion.
            Classes.OrtoDatasBatchResult ortoDatasBatchResult_Copy = new(ortoDatasBatchResult);

            Assert.NotNull(ortoDatasBatchResult_Copy.OrtoDatasList);
            Assert.Single(ortoDatasBatchResult_Copy.OrtoDatasList);
            Assert.NotNull(ortoDatasBatchResult_Copy.References_Empty);
            Assert.Equal(ortoDatasBatchResult.References_Empty, ortoDatasBatchResult_Copy.References_Empty);
            Assert.NotNull(ortoDatasBatchResult_Copy.References_Failed);
            Assert.Equal(ortoDatasBatchResult.References_Failed, ortoDatasBatchResult_Copy.References_Failed);

            Classes.OrtoDatas? ortoDatas_Copy_Asserted = ortoDatasBatchResult_Copy.OrtoDatasList.FirstOrDefault();
            Assert.NotNull(ortoDatas_Copy_Asserted);
            Assert.Equal(ortoDatas.Reference, ortoDatas_Copy_Asserted.Reference);

            Core.xUnit.Query.SerializationCheck(ortoDatasBatchResult);
        }
    }
}
using DiGi.Geometry.Planar.Classes;
using DiGi.GIS.PostgreSQL.Classes;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace DiGi.GIS.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies <see cref="Create.OrtoAreaLabelCsvRows"/> column for column against the Orto Data page's own export (DiGi.GIS.WebAPI.UI#84): a drawn object's row carries its sampled cell and its closed polygon, a footprint row the closed outline of the footprint with the same reference and no cell, a note holding a comma and a quote is quoted with the quote doubled, and the <c>+</c> of a time offset is written as <c>+</c>, not as the JSON escape <c>+</c>.
        /// <para>Run under the invariant culture and under <c>pl-PL</c> (a decimal comma): every number must still be written with a point, or the bounding box and the polygon would split into extra columns.</para>
        /// </summary>
        [Fact]
        public void Create_OrtoAreaLabelCsvRows()
        {
            CultureInfo cultureInfo = CultureInfo.CurrentCulture;
            try
            {
                foreach (string name in new string[] { string.Empty, "pl-PL" })
                {
                    CultureInfo.CurrentCulture = new CultureInfo(name);

                    BoundingBox2D boundingBox2D = new(new Point2D(500000.5, 300000), new Point2D(500100, 300100));
                    OrtoArea ortoArea = new("area-1", boundingBox2D, null, null, 50, 1, 7, [new OrtoAreaCell(0, boundingBox2D)]);

                    OrtoAreaObject ortoAreaObject = new("object-1", "area-1", 3, new Polygon2D([new Point2D(500010, 300010), new Point2D(500020.25, 300010), new Point2D(500020.25, 300020)]), "reviewer@example.com", DateTimeOffset.UnixEpoch);

                    GIS.Classes.Building2D building2D_DiGi = new(Guid.NewGuid(), "reference-1", Geometry.Planar.Create.PolygonalFace2D(new Point2D(500030, 300030), new Point2D(500040, 300030), new Point2D(500040, 300040), new Point2D(500030, 300040)), 1, null, null, []);
                    Building2D building2D = new() { Reference = "reference-1" };
                    building2D.FromDiGi(building2D_DiGi);

                    DateTimeOffset updatedAt = new(2026, 12, 14, 10, 32, 50, TimeSpan.FromHours(1));

                    List<OrtoAreaLabel> ortoAreaLabels =
                    [
                        new("area-1", null, null, "object-1", 2023, 0, new DateOnly(2023, 5, 3), new DateOnly(2023, 6, 1), "reviewer@example.com", "roof, \"maybe\"", updatedAt),
                        new("area-1", 1465, "reference-1", null, 2023, 1, null, null, "other@example.com", null, updatedAt),
                        new("area-1", 1465, "reference-unknown", null, 2021, 2, null, null, "other@example.com", null, updatedAt),
                    ];

                    List<string> rows = Create.OrtoAreaLabelCsvRows(ortoArea, ortoAreaLabels, [ortoAreaObject], [building2D]);

                    Assert.Equal(3, rows.Count);
                    Assert.Equal("area-1,\"500000.5,300000,500100,300100\",3,drawn,,,object-1,\"POLYGON((500010 300010,500020.25 300010,500020.25 300020,500010 300010))\",2023,2023-05-03,2023-06-01,0,reviewer@example.com,\"roof, \"\"maybe\"\"\",2026-12-14T10:32:50+01:00", rows[0]);
                    Assert.Equal("area-1,\"500000.5,300000,500100,300100\",,footprint,1465,reference-1,,\"POLYGON((500030 300030,500040 300030,500040 300040,500030 300040,500030 300030))\",2023,,,1,other@example.com,,2026-12-14T10:32:50+01:00", rows[1]);

                    // A footprint the area's read did not return keeps its other columns with an empty polygon.
                    Assert.Equal("area-1,\"500000.5,300000,500100,300100\",,footprint,1465,reference-unknown,,,2021,,,2,other@example.com,,2026-12-14T10:32:50+01:00", rows[2]);

                    Assert.Empty(Create.OrtoAreaLabelCsvRows(null, ortoAreaLabels, null, null));
                    Assert.Empty(Create.OrtoAreaLabelCsvRows(ortoArea, null, null, null));
                }
            }
            finally
            {
                CultureInfo.CurrentCulture = cultureInfo;
            }
        }
    }
}

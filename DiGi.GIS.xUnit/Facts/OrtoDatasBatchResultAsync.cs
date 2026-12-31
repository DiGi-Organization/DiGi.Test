using DiGi.Core.Classes;
using DiGi.Geometry.Planar.Classes;
using DiGi.GIS.Classes;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.GIS.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that a batch gives, building by building, the series the tray task gets from <c>Create.OrtoDatas</c>, and that its buildings share one limit of requests.
        /// </summary>
        [Fact]
        public async Task OrtoDatasBatchResultAsync_Parity()
        {
            byte[] bytes_Content = OrtoImageBytes("OrtoImage_Warszawa_2023_Content.jpg");

            // Every year is a picture of its own, so a year that is lost or filed wrongly shows; 2010 repeats 2009 and is reduced away.
            HttpResponseMessage Answer(string url, int attempt)
            {
                int year = OrtoDataYear(url);
                byte[] bytes = [.. bytes_Content, (byte)(year == 2010 ? 9 : year - 2000)];
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            }

            OrtoDatasBatch ortoDatasBatch = OrtoDatasBatch(6, new Range<int>(2008, 2012));

            using HttpClient httpClient_Task = new(new ElevationHttpMessageHandler(Answer));
            List<string> expected = [];
            foreach (OrtoDatasBatchItem ortoDatasBatchItem in ortoDatasBatch.OrtoDatasBatchItems!)
            {
                OrtoDatas? ortoDatas = await Create.OrtoDatas(httpClient_Task, ortoDatasBatchItem.Building2D, ortoDatasBatch.Years, 5, 320, true, squared: true);
                Assert.NotNull(ortoDatas);
                Assert.Equal(4, ortoDatas.Count());
                expected.Add(OrtoDatasText(ortoDatas));
            }

            ElevationHttpMessageHandler elevationHttpMessageHandler = new(Answer, TimeSpan.FromMilliseconds(20));
            using HttpClient httpClient = new(elevationHttpMessageHandler);
            List<int> counts = [];
            OrtoDatasBatchResult? ortoDatasBatchResult = await httpClient.OrtoDatasBatchResultAsync(ortoDatasBatch, 4, progress: new CountProgress(counts));

            Assert.NotNull(ortoDatasBatchResult);
            Assert.Equal(expected, ortoDatasBatchResult.OrtoDatasList!.ConvertAll(OrtoDatasText));
            Assert.Empty(ortoDatasBatchResult.References_Empty!);
            Assert.Empty(ortoDatasBatchResult.References_Failed!);
            Assert.Equal(30, elevationHttpMessageHandler.Count);

            // Five years a building: only an overlap of buildings keeps the limit of four full, and it is never passed.
            Assert.Equal(4, elevationHttpMessageHandler.CountInFlightMax);
            Assert.Equal([1, 2, 3, 4, 5, 6], counts);

            Assert.Null(await Create.OrtoDatasBatchResultAsync(null, ortoDatasBatch));
            Assert.Null(await httpClient.OrtoDatasBatchResultAsync(null));
            Assert.Null(await httpClient.OrtoDatasBatchResultAsync(new OrtoDatasBatch(ortoDatasBatch.OrtoDatasBatchItems, null)));
        }

        /// <summary>
        /// Tests that a building with a lost year and one without imagery are reported and never returned as a series, and that a service that gives nothing ends the batch early.
        /// <para>Medium test (waits through the real retry delays): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task OrtoDatasBatchResultAsync_Failures()
        {
            byte[] bytes_Content = OrtoImageBytes("OrtoImage_Warszawa_2023_Content.jpg");
            byte[] bytes_Blank = OrtoImageBytes("OrtoImage_Warszawa_1995_Blank.jpg");

            OrtoDatasBatch ortoDatasBatch = OrtoDatasBatch(3, new Range<int>(2020, 2021));

            // Building i stands at x = 1000 * (i + 1): the second loses 2021, the third is blank in every year.
            ElevationHttpMessageHandler elevationHttpMessageHandler = new((url, attempt) =>
            {
                if (OrtoDataIndex(url) == 1 && OrtoDataYear(url) == 2021)
                {
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                }

                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(OrtoDataIndex(url) == 2 ? bytes_Blank : bytes_Content) };
            });
            using HttpClient httpClient = new(elevationHttpMessageHandler);

            OrtoDatasBatchResult? ortoDatasBatchResult = await httpClient.OrtoDatasBatchResultAsync(ortoDatasBatch);

            Assert.Equal(["B0"], ortoDatasBatchResult!.OrtoDatasList!.ConvertAll(x => x.Reference));
            Assert.Equal(["B1"], ortoDatasBatchResult.References_Failed);
            Assert.Equal(["B2"], ortoDatasBatchResult.References_Empty);

            // A dead service: three buildings fail, the other seventeen are not tried and are named nowhere.
            ElevationHttpMessageHandler elevationHttpMessageHandler_Dead = new((url, attempt) => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            using HttpClient httpClient_Dead = new(elevationHttpMessageHandler_Dead);

            OrtoDatasBatchResult? ortoDatasBatchResult_Dead = await httpClient_Dead.OrtoDatasBatchResultAsync(OrtoDatasBatch(20, new Range<int>(2008, 2026)));

            Assert.Empty(ortoDatasBatchResult_Dead!.OrtoDatasList!);
            Assert.Empty(ortoDatasBatchResult_Dead.References_Empty!);
            Assert.InRange(ortoDatasBatchResult_Dead.References_Failed!.Count, 3, 8);
            Assert.InRange(elevationHttpMessageHandler_Dead.Count, 1, 8 * 3 * 4);
        }

        /// <summary>
        /// Tests that a cancel stops the requests that run instead of waiting for them, for a batch and for a single building.
        /// </summary>
        [Fact]
        public async Task OrtoDatasBatchResultAsync_Cancel()
        {
            ElevationHttpMessageHandler elevationHttpMessageHandler = new((url, attempt) => new HttpResponseMessage(HttpStatusCode.OK), TimeSpan.FromMinutes(1));
            using HttpClient httpClient = new(elevationHttpMessageHandler);
            OrtoDatasBatch ortoDatasBatch = OrtoDatasBatch(20, new Range<int>(2008, 2026));

            Stopwatch stopwatch = Stopwatch.StartNew();

            using CancellationTokenSource cancellationTokenSource_1 = new(TimeSpan.FromMilliseconds(100));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => httpClient.OrtoDatasBatchResultAsync(ortoDatasBatch, cancellationToken: cancellationTokenSource_1.Token));

            using CancellationTokenSource cancellationTokenSource_2 = new(TimeSpan.FromMilliseconds(100));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => httpClient.OrtoDatas(ortoDatasBatch.OrtoDatasBatchItems![0].Building2D, ortoDatasBatch.Years, cancellationToken: cancellationTokenSource_2.Token));

            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), stopwatch.Elapsed.ToString());
            Assert.Equal(16, elevationHttpMessageHandler.Count);
        }

        private static OrtoDatasBatch OrtoDatasBatch(int count, Range<int> years)
        {
            List<OrtoDatasBatchItem> ortoDatasBatchItems = [];
            for (int i = 0; i < count; i++)
            {
                double x = 1000 * (i + 1);
                PolygonalFace2D? polygonalFace2D = Geometry.Planar.Create.PolygonalFace2D(new Polygon2D([new Point2D(x, 0), new Point2D(x + 20, 0), new Point2D(x + 20, 10), new Point2D(x, 10)]), null);
                ortoDatasBatchItems.Add(new OrtoDatasBatchItem(i + 1, 5, new Building2D(Guid.NewGuid(), "B" + i, polygonalFace2D, 1, null, null, [])));
            }

            return new OrtoDatasBatch(ortoDatasBatchItems, years);
        }

        private static int OrtoDataIndex(string url)
        {
            string value = url[(url.IndexOf("BBOX=", StringComparison.Ordinal) + 5)..];
            return (int)Math.Round(double.Parse(value[..value.IndexOf(',', StringComparison.Ordinal)], System.Globalization.CultureInfo.InvariantCulture) / 1000) - 1;
        }

        private static int OrtoDataYear(string url)
        {
            return int.Parse(url.AsSpan(url.IndexOf("TIME=", StringComparison.Ordinal) + 5, 4), System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string OrtoDatasText(OrtoDatas ortoDatas)
        {
            // The Guid is new for every series, so it stays out of the comparison.
            return ortoDatas.Reference + "|" + string.Join("|", ortoDatas.Select(x => Core.Convert.ToSystem_String(x)));
        }

        private static byte[] OrtoImageBytes(string fileName)
        {
            return File.ReadAllBytes(Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), fileName)!);
        }

        private sealed class CountProgress(List<int> counts) : IProgress<int>
        {
            public void Report(int value)
            {
                counts.Add(value);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace DiGi.GIS.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that the orthophoto download keeps only pictures: a failed year is asked for again, a blank tile is left out, and a year that never answers with a picture fails the whole read.
        /// <para>Before the check a failed year was silently dropped and a service exception or blank tile was returned as an image, so an incomplete series was stored and its queue entry acknowledged.</para>
        /// <para>Medium test (waits through the real retry delays): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task BytesDictionary_Validation()
        {
            Assembly assembly = Assembly.GetExecutingAssembly();

            byte[] bytes_Blank = File.ReadAllBytes(Core.xUnit.Query.FilePath(assembly, "OrtoImage_Warszawa_1995_Blank.jpg")!);
            byte[] bytes_Content = File.ReadAllBytes(Core.xUnit.Query.FilePath(assembly, "OrtoImage_Warszawa_2023_Content.jpg")!);
            byte[] bytes_Exception = Encoding.UTF8.GetBytes("<ServiceExceptionReport/>");

            static HttpResponseMessage Answer(byte[] bytes)
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            }

            // Every year recovers or is a genuine gap: 2001 at once, 2002 after a 503, 2003 after a service exception, 2004 after a blank. 2000 stays blank, as years before the first imagery do.
            ElevationHttpMessageHandler elevationHttpMessageHandler = new((url, attempt) =>
            {
                if (url.EndsWith("2002", StringComparison.Ordinal) && attempt == 1)
                {
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                }

                if (url.EndsWith("2003", StringComparison.Ordinal) && attempt == 1)
                {
                    return Answer(bytes_Exception);
                }

                if (url.EndsWith("2000", StringComparison.Ordinal) || (url.EndsWith("2004", StringComparison.Ordinal) && attempt == 1))
                {
                    return Answer(bytes_Blank);
                }

                return Answer(bytes_Content);
            });

            Dictionary<int, string> urls = [];
            for (int year = 2000; year <= 2004; year++)
            {
                urls[year] = "http://localhost/" + year;
            }

            using HttpClient httpClient = new(elevationHttpMessageHandler);

            Dictionary<int, byte[]>? dictionary = await Query.BytesDictionary(httpClient, urls);

            Assert.NotNull(dictionary);
            Assert.Equal(4, dictionary.Count);
            Assert.False(dictionary.ContainsKey(2000));
            Assert.All(dictionary.Values, x => Assert.Equal(bytes_Content, x));
            Assert.Equal(1, elevationHttpMessageHandler.CountByUrl(urls[2001]));
            Assert.Equal(2, elevationHttpMessageHandler.CountByUrl(urls[2002]));
            Assert.Equal(2, elevationHttpMessageHandler.CountByUrl(urls[2003]));
            Assert.Equal(2, elevationHttpMessageHandler.CountByUrl(urls[2004]));
            Assert.True(elevationHttpMessageHandler.CountByUrl(urls[2000]) > 1);

            // One year that never answers, or never answers with a picture, fails the read instead of shortening the series.
            foreach (Func<HttpResponseMessage> func in new Func<HttpResponseMessage>[] { () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable), () => Answer(bytes_Exception) })
            {
                ElevationHttpMessageHandler elevationHttpMessageHandler_Failing = new((url, attempt) => url.EndsWith("2003", StringComparison.Ordinal) ? func() : Answer(bytes_Content));

                using HttpClient httpClient_Failing = new(elevationHttpMessageHandler_Failing);

                Assert.Null(await Query.BytesDictionary(httpClient_Failing, urls));
                Assert.True(elevationHttpMessageHandler_Failing.CountByUrl(urls[2003]) > 1);
            }
        }

        /// <summary>
        /// Tests which years may stay blank: those before the first imagery and the current one. Any other blank year fails the whole read, because the service repeats the nearest earlier imagery.
        /// <para>On 2026-12-31 the service answered random years with a blank tile for minutes, and the shortened series were taken for complete ones (DiGi.GIS#25).</para>
        /// <para>Medium test (waits through the real retry delays): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task BytesDictionary_BlankYears()
        {
            Assembly assembly = Assembly.GetExecutingAssembly();

            byte[] bytes_Blank = File.ReadAllBytes(Core.xUnit.Query.FilePath(assembly, "OrtoImage_Warszawa_1995_Blank.jpg")!);
            byte[] bytes_Content = File.ReadAllBytes(Core.xUnit.Query.FilePath(assembly, "OrtoImage_Warszawa_2023_Content.jpg")!);
            int year_Current = DateTime.UtcNow.Year;

            async Task<int[]?> YearsAsync(params int[] years_Blank)
            {
                ElevationHttpMessageHandler elevationHttpMessageHandler = new((url, attempt) => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(years_Blank.Any(x => url.EndsWith("/" + x, StringComparison.Ordinal)) ? bytes_Blank : bytes_Content)
                });

                // The latest year comes first, so the order of the requests does not matter.
                Dictionary<int, string> urls = Enumerable.Range(0, 5).ToDictionary(x => year_Current - x, x => "http://localhost/" + (year_Current - x));
                using HttpClient httpClient = new(elevationHttpMessageHandler);
                return (await Query.BytesDictionary(httpClient, urls))?.Keys.Order().ToArray();
            }

            int[]?[] results = await Task.WhenAll(
                YearsAsync(),
                YearsAsync(year_Current - 4, year_Current - 3),
                YearsAsync(year_Current),
                YearsAsync(year_Current - 2),
                YearsAsync(year_Current - 1),
                YearsAsync(year_Current - 1, year_Current),
                YearsAsync(year_Current - 4, year_Current - 2),
                YearsAsync([.. Enumerable.Range(year_Current - 4, 5)]));

            Assert.Equal(5, results[0]!.Length);
            Assert.Equal([year_Current - 2, year_Current - 1, year_Current], results[1]!);
            Assert.Equal([year_Current - 4, year_Current - 3, year_Current - 2, year_Current - 1], results[2]!);
            Assert.Null(results[3]);
            Assert.Null(results[4]);
            Assert.Null(results[5]);
            Assert.Null(results[6]);
            Assert.Empty(results[7]!);
        }
    }
}

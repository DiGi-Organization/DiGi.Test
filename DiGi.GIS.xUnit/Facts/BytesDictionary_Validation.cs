using System;
using System.Collections.Generic;
using System.IO;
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

            // Every year recovers or is a genuine gap: 2001 at once, 2002 after a 503, 2003 after a service exception, 2004 after a blank, 2005 stays blank.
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

                if (url.EndsWith("2005", StringComparison.Ordinal) || (url.EndsWith("2004", StringComparison.Ordinal) && attempt == 1))
                {
                    return Answer(bytes_Blank);
                }

                return Answer(bytes_Content);
            });

            Dictionary<int, string> urls = [];
            for (int year = 2001; year <= 2005; year++)
            {
                urls[year] = "http://localhost/" + year;
            }

            using HttpClient httpClient = new(elevationHttpMessageHandler);

            Dictionary<int, byte[]>? dictionary = await Query.BytesDictionary(httpClient, urls);

            Assert.NotNull(dictionary);
            Assert.Equal(4, dictionary.Count);
            Assert.False(dictionary.ContainsKey(2005));
            Assert.All(dictionary.Values, x => Assert.Equal(bytes_Content, x));
            Assert.Equal(1, elevationHttpMessageHandler.CountByUrl(urls[2001]));
            Assert.Equal(2, elevationHttpMessageHandler.CountByUrl(urls[2002]));
            Assert.Equal(2, elevationHttpMessageHandler.CountByUrl(urls[2003]));
            Assert.Equal(2, elevationHttpMessageHandler.CountByUrl(urls[2004]));
            Assert.True(elevationHttpMessageHandler.CountByUrl(urls[2005]) > 1);

            // One year that never answers, or never answers with a picture, fails the read instead of shortening the series.
            foreach (Func<HttpResponseMessage> func in new Func<HttpResponseMessage>[] { () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable), () => Answer(bytes_Exception) })
            {
                ElevationHttpMessageHandler elevationHttpMessageHandler_Failing = new((url, attempt) => url.EndsWith("2003", StringComparison.Ordinal) ? func() : Answer(bytes_Content));

                using HttpClient httpClient_Failing = new(elevationHttpMessageHandler_Failing);

                Assert.Null(await Query.BytesDictionary(httpClient_Failing, urls));
                Assert.True(elevationHttpMessageHandler_Failing.CountByUrl(urls[2003]) > 1);
            }
        }
    }
}

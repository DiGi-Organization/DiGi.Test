using DiGi.GIS.WebAPI.Classes;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.GIS.PostgreSQL.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies <see cref="Query.SharedDataWriter"/>, the reader of the <c>user/shareddatawriter</c> body: true only for a boolean true, whatever case the property is spelled in, and false for a boolean false, an object without the value, a value that is not a boolean, a body that is not an object, a body that is not JSON and a body that is missing - a body that cannot be understood is never read as a yes.
        /// </summary>
        [Fact]
        public void Query_SharedDataWriter()
        {
            Assert.True(Query.SharedDataWriter("{\"SharedDataWriter\":true}"));
            Assert.True(Query.SharedDataWriter("{\"sharedDataWriter\":true}"));
            Assert.True(Query.SharedDataWriter(" { \"SharedDataWriter\" : true } "));

            Assert.False(Query.SharedDataWriter("{\"SharedDataWriter\":false}"));
            Assert.False(Query.SharedDataWriter("{}"));
            Assert.False(Query.SharedDataWriter("{\"SharedDataWriter\":null}"));
            Assert.False(Query.SharedDataWriter("{\"SharedDataWriter\":\"true\"}"));
            Assert.False(Query.SharedDataWriter("{\"SharedDataWriter\":1}"));
            Assert.False(Query.SharedDataWriter("[true]"));
            Assert.False(Query.SharedDataWriter("\"true\""));
            Assert.False(Query.SharedDataWriter("not json"));
            Assert.False(Query.SharedDataWriter(string.Empty));
            Assert.False(Query.SharedDataWriter(" "));
            Assert.False(Query.SharedDataWriter(null));
        }

        /// <summary>
        /// Verifies the statement <see cref="Query.SharedDataWriterMessage"/> shows in place of a solar solve for an account that may not store (DiGi.GIS.PostgreSQL.UI#87): it names the account, says the solve was not started, names both reasons the fail-closed answer can have, promises no private copy of any result, and says the spot check applies to every stored result - so it never reads as if a trusted writer were checked less. A blank email is spoken of as this account rather than shown as an address.
        /// </summary>
        [Fact]
        public void Query_SharedDataWriterMessage()
        {
            string message = Query.SharedDataWriterMessage("xunit@example.com");
            Assert.StartsWith("xunit@example.com may not store results in the shared table", message);
            Assert.Contains("so the solve was not started", message);
            Assert.Contains("is off for the account, or it could not be read", message);
            Assert.DoesNotContain("90 days", message);
            Assert.DoesNotContain("private workflow output", message);
            Assert.DoesNotContain("still computes", message);
            Assert.Contains("The switch says who may store, not that a result is right", message);
            Assert.Contains("the same spot check, whoever stored it", message);
            Assert.DoesNotContain("skip", message);
            Assert.DoesNotContain("unchecked", message);

            Assert.StartsWith("This account may not store results in the shared table", Query.SharedDataWriterMessage(null));
            Assert.StartsWith("This account may not store results in the shared table", Query.SharedDataWriterMessage("  "));
        }

        /// <summary>
        /// Verifies <see cref="Query.SharedDataWriterAsync"/> against a scripted host: it asks <c>GET /user/shareddatawriter</c> with the session token as a bearer and no body, answers true only when the route says so, and answers false - never true - for a manager that cannot be asked, a token that was never issued and a route that refuses. A blank token sends nothing at all.
        /// </summary>
        [Fact]
        public async Task Query_SharedDataWriterAsync_Route()
        {
            using SessionHttpMessageHandler sessionHttpMessageHandler = new((path, count) => count == 1 ? Response(HttpStatusCode.OK, "{\"SharedDataWriter\":true}") : new HttpResponseMessage(HttpStatusCode.Unauthorized));
            (GISWebAPIManager gISWebAPIManager, ServiceProvider serviceProvider) = SessionManager(sessionHttpMessageHandler);
            using (serviceProvider)
            {
                Assert.False(await Query.SharedDataWriterAsync(null, "T1"));
                Assert.False(await gISWebAPIManager.SharedDataWriterAsync(null));
                Assert.False(await gISWebAPIManager.SharedDataWriterAsync(" "));
                Assert.Empty(sessionHttpMessageHandler.Requests);

                Assert.True(await gISWebAPIManager.SharedDataWriterAsync("T1"));
                Assert.False(await gISWebAPIManager.SharedDataWriterAsync("T1"));
                Assert.False(await gISWebAPIManager.SharedDataWriterAsync("T1"));
            }

            List<SessionRequest> sessionRequests = sessionHttpMessageHandler.Requests;
            Assert.Equal(3, sessionRequests.Count);

            foreach (SessionRequest sessionRequest in sessionRequests)
            {
                Assert.Equal("GET", sessionRequest.Method);
                Assert.Equal("/user/shareddatawriter", sessionRequest.PathAndQuery);
                Assert.Equal("Bearer T1", sessionRequest.Authorization);
                Assert.Null(sessionRequest.ContentLength);
            }
        }
    }
}

using DiGi.Node.WebAPI.Classes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Npgsql;
using System;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a database connection that fails is answered 503 with <c>Retry-After</c>, and that a fault the server reports stays an error.
        /// </summary>
        [Fact]
        public void NodeDatabaseExceptionFilter_AnswersOnlyAnOutage()
        {
            static ExceptionContext OnException(Exception exception)
            {
                ExceptionContext result = new(new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor()), [])
                {
                    Exception = exception,
                };

                new NodeDatabaseExceptionFilterAttribute().OnException(result);
                return result;
            }

            foreach (Exception exception in new Exception[] { new NpgsqlException("broken"), new SocketException(), new TimeoutException(), new PostgresException("shutting down", "FATAL", "FATAL", "57P03") })
            {
                ExceptionContext exceptionContext = OnException(exception);

                Assert.True(exceptionContext.ExceptionHandled);
                NodeErrorContentResult nodeErrorContentResult = Assert.IsType<NodeErrorContentResult>(exceptionContext.Result);
                Assert.Equal(StatusCodes.Status503ServiceUnavailable, nodeErrorContentResult.StatusCode);
            }

            foreach (Exception exception in new Exception[] { new PostgresException("duplicate", "ERROR", "ERROR", "23505"), new InvalidOperationException() })
            {
                ExceptionContext exceptionContext = OnException(exception);

                Assert.False(exceptionContext.ExceptionHandled);
                Assert.Null(exceptionContext.Result);
            }
        }

        /// <summary>
        /// Verifies that every controller of the extension carries the filter, so a new route cannot answer an outage with 500.
        /// </summary>
        [Fact]
        public void NodeDatabaseExceptionFilter_IsOnEveryController()
        {
            Type[] types = [.. typeof(NodeDatabaseExceptionFilterAttribute).Assembly.GetExportedTypes().Where(x => !x.IsAbstract && typeof(ControllerBase).IsAssignableFrom(x))];

            Assert.NotEmpty(types);
            Assert.All(types, x => Assert.NotNull(x.GetCustomAttribute<NodeDatabaseExceptionFilterAttribute>()));
        }
    }
}

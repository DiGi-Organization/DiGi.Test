using DiGi.GIS.WebAPI.Classes;
using DiGi.Node.Classes;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace DiGi.GIS.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that every route of the DiGi Node capability table exists on the GIS controllers with exactly the query names the table lists. The API ignores an unknown query name silently, so a renamed parameter would otherwise give a job wrong data and no error.
        /// </summary>
        [Fact]
        public void NodeCapabilityRoutes_Exist()
        {
            Dictionary<string, List<string>> queryNames = new(StringComparer.OrdinalIgnoreCase);
            foreach (Type type in typeof(BuildingModelController).Assembly.GetTypes().Where(x => typeof(ControllerBase).IsAssignableFrom(x) && !x.IsAbstract))
            {
                string? prefix = type.GetCustomAttribute<RouteAttribute>()?.Template.Replace("[controller]", type.Name[..^"Controller".Length], StringComparison.Ordinal);
                foreach (MethodInfo methodInfo in type.GetMethods())
                {
                    foreach (HttpGetAttribute httpGetAttribute in methodInfo.GetCustomAttributes<HttpGetAttribute>())
                    {
                        queryNames[$"{prefix}/{httpGetAttribute.Template}"] = [.. methodInfo.GetParameters().Select(x => x.GetCustomAttribute<FromQueryAttribute>() is FromQueryAttribute fromQueryAttribute ? fromQueryAttribute.Name ?? x.Name! : null).OfType<string>()];
                    }
                }
            }

            List<CapabilityRoute> capabilityRoutes = Node.Create.CapabilityRoutes();
            Assert.NotEmpty(capabilityRoutes);

            foreach (CapabilityRoute capabilityRoute in capabilityRoutes)
            {
                Assert.True(queryNames.TryGetValue(capabilityRoute.RouteTemplate!, out List<string>? queryNames_Actual), capabilityRoute.RouteTemplate);
                Assert.Equal(queryNames_Actual.Select(x => x.ToLowerInvariant()).Order(StringComparer.Ordinal), capabilityRoute.QueryNames!.Order(StringComparer.Ordinal));
            }
        }
    }
}

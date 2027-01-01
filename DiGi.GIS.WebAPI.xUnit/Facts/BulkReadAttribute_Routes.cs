using DiGi.GIS.WebAPI.Classes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace DiGi.GIS.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that the actions marked with <see cref="BulkReadAttribute"/> are the routes listed in <c>documentation/Bulk Read Routes.md</c> of DiGi.GIS.WebAPI, which <c>ReadCallerUsage.ps1 -BulkOnly</c> reads.
        /// </summary>
        [Fact]
        public void BulkReadAttribute_Routes()
        {
            List<string> marked = [];
            foreach (Type type in typeof(BulkReadAttribute).Assembly.GetTypes().Where(x => typeof(ControllerBase).IsAssignableFrom(x)))
            {
                foreach (MethodInfo methodInfo in type.GetMethods().Where(x => x.GetCustomAttribute<BulkReadAttribute>() is not null))
                {
                    HttpMethodAttribute httpMethodAttribute = Assert.Single(methodInfo.GetCustomAttributes<HttpMethodAttribute>());
                    marked.Add($"{Assert.Single(httpMethodAttribute.HttpMethods)} gis/{type.Name[..^"Controller".Length]}/{httpMethodAttribute.Template}");
                }
            }

            List<string> listed = [.. File.ReadAllLines(BulkReadRoutesPath())
                .Select(x => Regex.Match(x, @"^\| (GET|POST) \| `(.+)` \|$"))
                .Where(x => x.Success)
                .Select(x => $"{x.Groups[1].Value} {x.Groups[2].Value}")];

            Assert.NotEmpty(marked);
            Assert.Equal(marked.Order(StringComparer.Ordinal), listed.Order(StringComparer.Ordinal));
        }

        private static string BulkReadRoutesPath([CallerFilePath] string path = "")
        {
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", "..", "..", "DiGi.GIS.WebAPI", "documentation", "Bulk Read Routes.md"));
        }
    }
}

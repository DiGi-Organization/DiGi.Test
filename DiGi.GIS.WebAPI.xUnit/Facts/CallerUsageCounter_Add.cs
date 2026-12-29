using DiGi.GIS.WebAPI.Classes;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DiGi.GIS.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that <see cref="CallerUsageCounter"/> adds up requests and bytes per caller and route, hands the totals out when the period ends or the UTC day changes, and keeps the request that ended a period for the next one.
        /// </summary>
        [Fact]
        public void CallerUsageCounter_Add()
        {
            CallerUsageCounter callerUsageCounter = new(TimeSpan.FromHours(1));
            DateTimeOffset dateTimeOffset = new(2027, 1, 10, 22, 0, 0, TimeSpan.Zero);

            Assert.Empty(callerUsageCounter.Add("first@example.com", "gis/a", 100, dateTimeOffset));
            Assert.Empty(callerUsageCounter.Add("first@example.com", "gis/a", 50, dateTimeOffset.AddMinutes(10)));
            Assert.Empty(callerUsageCounter.Add("first@example.com", "gis/b", 1, dateTimeOffset.AddMinutes(20)));
            Assert.Empty(callerUsageCounter.Add("anonymous 192.0.2.1", "gis/a", 7, dateTimeOffset.AddMinutes(59)));

            List<CallerUsage> callerUsages = callerUsageCounter.Add("first@example.com", "gis/a", 1000, dateTimeOffset.AddHours(1));

            Assert.Equal(3, callerUsages.Count);

            CallerUsage callerUsage = callerUsages.Single(x => x.Caller == "first@example.com" && x.Route == "gis/a");
            Assert.Equal(2, callerUsage.Requests);
            Assert.Equal(150, callerUsage.Bytes);
            Assert.Equal(dateTimeOffset, callerUsage.Since);

            // The next UTC day starts a new period although an hour has not passed.
            callerUsages = callerUsageCounter.Add("first@example.com", "gis/a", 3, dateTimeOffset.AddHours(2));
            Assert.Equal(1000, Assert.Single(callerUsages).Bytes);

            callerUsage = Assert.Single(callerUsageCounter.Take());
            Assert.Equal(3, callerUsage.Bytes);
            Assert.Equal(dateTimeOffset.AddHours(2), callerUsage.Since);
            Assert.Empty(callerUsageCounter.Take());
        }
    }
}

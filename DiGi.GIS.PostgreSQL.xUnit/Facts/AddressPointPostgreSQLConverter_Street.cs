using DiGi.Geometry.Planar.Classes;
using DiGi.GIS.Classes;
using DiGi.GIS.Enums;
using DiGi.GIS.PostgreSQL.Classes;
using DiGi.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiGi.GIS.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies, on the throwaway main test database, <see cref="AddressPointPostgreSQLConverter.GetAddressPointMatchesByStreetAsync(NpgsqlConnection?, IEnumerable{int}?, string?, string?, int, int, System.Threading.CancellationToken)"/>: every point of one street keyed by the TERYT pair (SIMC + ULIC), read under several county parts, in house number order (<c>2</c> before <c>10</c>, a house number with no leading digit last), unmatched points included, a locality without streets read by a null ULIC, and the guards.
        /// <para>The scratch rows (<c>XUNIT-STREET-*</c>) carry SIMC and ULIC ids nothing else holds and sit under the scratch county parts of the address point fact; they are removed before and in <c>finally</c>. The same ULIC under a second SIMC stands for the same street name in another town and must not be read. Medium test (a live database server).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task AddressPointPostgreSQLConverter_ByStreet()
        {
            const string simc = "XUNIT-SIMC-1";
            const string simc_Other = "XUNIT-SIMC-2";
            const string ulic = "XUNIT-ULIC-1";

            (ConnectionData connectionData_Main, _) = TestConnectionDatas();

            await using NpgsqlConnection? npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_Main);
            Assert.NotNull(npgsqlConnection);
            await npgsqlConnection.OpenAsync();

            Assert.True(await npgsqlConnection.TableAsync_AddressPoint());

            string commandText_Cleanup = $"DELETE FROM {Constants.TableName.AddressPoint} WHERE reference_id LIKE 'XUNIT-STREET-%';";
            await ExecuteAsync(npgsqlConnection, commandText_Cleanup);
            try
            {
                DateTimeOffset version = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

                List<AddressPointMatch> addressPointMatches_A =
                [
                    StreetAddressPointMatch("XUNIT-STREET-1", "Ulicowa", ulic, "10", "Miasto", simc, version, "XUNIT-STREET-BUILDING-1"),
                    StreetAddressPointMatch("XUNIT-STREET-2", "Ulicowa", ulic, "2", "Miasto", simc, version, "XUNIT-STREET-BUILDING-2"),
                    StreetAddressPointMatch("XUNIT-STREET-3", "Ulicowa", ulic, "2A", "Miasto", simc, version, "XUNIT-STREET-BUILDING-2"),
                    StreetAddressPointMatch("XUNIT-STREET-4", "Ulicowa", ulic, "bn", "Miasto", simc, version, null),
                    StreetAddressPointMatch("XUNIT-STREET-5", "Ulicowa", ulic, "1", "Miasteczko", simc_Other, version, "XUNIT-STREET-BUILDING-3"),
                    StreetAddressPointMatch("XUNIT-STREET-6", null, null, "7", "Wioska", simc, version, "XUNIT-STREET-BUILDING-4"),
                ];

                List<AddressPointMatch> addressPointMatches_B =
                [
                    StreetAddressPointMatch("XUNIT-STREET-7", "Ulicowa", ulic, "3", "Miasto", simc, version, "XUNIT-STREET-BUILDING-5"),
                ];

                AddressPointPostgreSQLConverter addressPointPostgreSQLConverter = new(connectionData_Main);
                Assert.Equal(6L, await addressPointPostgreSQLConverter.UpdateAsync(countyId_AddressPoint_A, addressPointMatches_A));
                Assert.Equal(1L, await addressPointPostgreSQLConverter.UpdateAsync(countyId_AddressPoint_B, addressPointMatches_B));

                // Both county parts: house number order across them, the unmatched point last, the other town's street left out
                List<AddressPointMatch>? addressPointMatches = await addressPointPostgreSQLConverter.GetAddressPointMatchesByStreetAsync([countyId_AddressPoint_A, countyId_AddressPoint_B], simc, ulic);
                Assert.NotNull(addressPointMatches);
                Assert.Equal(["2", "2A", "3", "10", "bn"], addressPointMatches.Select(x => x.AddressPoint?.HouseNumber));
                Assert.Equal(countyId_AddressPoint_B, addressPointMatches[2].CountyId);
                Assert.Equal(AddressPointMatchType.Unmatched, addressPointMatches[4].AddressPointMatchType);
                Assert.Null(addressPointMatches[4].Reference);

                // One part only
                addressPointMatches = await addressPointPostgreSQLConverter.GetAddressPointMatchesByStreetAsync([countyId_AddressPoint_A], simc, ulic);
                Assert.NotNull(addressPointMatches);
                Assert.Equal(4, addressPointMatches.Count);
                Assert.All(addressPointMatches, x => Assert.Equal(countyId_AddressPoint_A, x.CountyId));

                // A locality without streets: a null ULIC reads only the points with none
                addressPointMatches = await addressPointPostgreSQLConverter.GetAddressPointMatchesByStreetAsync([countyId_AddressPoint_A, countyId_AddressPoint_B], simc, null);
                Assert.NotNull(addressPointMatches);
                Assert.Equal("XUNIT-STREET-6", Assert.Single(addressPointMatches).AddressPoint?.ReferenceId);

                // The limit, and the static overload on this connection
                addressPointMatches = await AddressPointPostgreSQLConverter.GetAddressPointMatchesByStreetAsync(npgsqlConnection, [countyId_AddressPoint_A, countyId_AddressPoint_B], simc, ulic, limit: 2);
                Assert.NotNull(addressPointMatches);
                Assert.Equal(["2", "2A"], addressPointMatches.Select(x => x.AddressPoint?.HouseNumber));

                // A street nothing holds answers empty; missing input answers null
                addressPointMatches = await addressPointPostgreSQLConverter.GetAddressPointMatchesByStreetAsync([countyId_AddressPoint_A], simc, "XUNIT-ULIC-NONE");
                Assert.NotNull(addressPointMatches);
                Assert.Empty(addressPointMatches);

                Assert.Null(await addressPointPostgreSQLConverter.GetAddressPointMatchesByStreetAsync([countyId_AddressPoint_A], " ", ulic));
                Assert.Null(await addressPointPostgreSQLConverter.GetAddressPointMatchesByStreetAsync([], simc, ulic));
                Assert.Null(await addressPointPostgreSQLConverter.GetAddressPointMatchesByStreetAsync(null, simc, ulic));
                Assert.Null(await AddressPointPostgreSQLConverter.GetAddressPointMatchesByStreetAsync(null, [countyId_AddressPoint_A], simc, ulic));
            }
            finally
            {
                await ExecuteAsync(npgsqlConnection, commandText_Cleanup);
            }

            static AddressPointMatch StreetAddressPointMatch(string referenceId, string? streetName, string? ulic, string houseNumber, string localityName, string simc, DateTimeOffset version, string? reference)
            {
                AddressPoint addressPoint = new(new Point2D(-9999999, -9999999), streetName, ulic, houseNumber, localityName, simc, null, referenceId, version);
                return reference is null
                    ? new AddressPointMatch(addressPoint, AddressPointMatchType.Unmatched, null, null, null, null)
                    : new AddressPointMatch(addressPoint, AddressPointMatchType.Inside, reference, Guid.NewGuid(), 0.0, null);
            }
        }
    }
}

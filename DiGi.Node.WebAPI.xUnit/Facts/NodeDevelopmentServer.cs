namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that the development server listens only on private addresses: the connection is not encrypted.
        /// </summary>
        [Theory]
        [InlineData("10.0.0.1", true)]
        [InlineData("172.16.0.1", true)]
        [InlineData("172.31.255.1", true)]
        [InlineData("192.168.1.10", true)]
        [InlineData("172.32.0.1", false)]
        [InlineData("100.64.0.1", false)]
        [InlineData("8.8.8.8", false)]
        [InlineData("0.0.0.0", false)]
        [InlineData("10.1", false)]
        [InlineData("::ffff:192.168.1.10", false)]
        [InlineData("localhost", false)]
        [InlineData(null, false)]
        public void NodeDevelopmentServer_IsPrivateAddress(string? address, bool expected)
        {
            Assert.Equal(expected, DevelopmentServer.Query.IsPrivateAddress(address));
        }

        /// <summary>
        /// Verifies that the development server refuses the real database, the ones the facts use, and any on another computer: its timer deletes rows.
        /// </summary>
        [Theory]
        [InlineData("localhost", "node_development", true)]
        [InlineData("127.0.0.1", "node_development", true)]
        [InlineData("localhost", "node_main", false)]
        [InlineData("localhost", "node_main_test", false)]
        [InlineData("localhost", "node_webapi_test", false)]
        [InlineData("192.168.1.10", "node_development", false)]
        [InlineData(null, null, false)]
        public void NodeDevelopmentServer_IsDevelopmentDatabase(string? host, string? database, bool expected)
        {
            Assert.Equal(expected, DevelopmentServer.Query.IsDevelopmentDatabase(new DiGi.PostgreSQL.Classes.ConnectionData(host, "digi_node", null, database, 5432)));
        }

        /// <summary>
        /// Verifies that the routes of the account and the operator answer only to the computer of the server, and those of the machines to all.
        /// </summary>
        [Theory]
        [InlineData("/node/user/nodes", true)]
        [InlineData("/NODE/User/pairings/approve", true)]
        [InlineData("/node/admin/packages", true)]
        [InlineData("/node/heartbeat", false)]
        [InlineData("/node/pairings", false)]
        [InlineData("/node/jobs/claim", false)]
        public void NodeDevelopmentServer_IsLocalOnly(string path, bool expected)
        {
            Assert.Equal(expected, DevelopmentServer.Query.IsLocalOnly(path));
        }
    }
}

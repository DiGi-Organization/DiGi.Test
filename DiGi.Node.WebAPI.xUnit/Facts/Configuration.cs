using DiGi.Core.Interfaces;
using DiGi.Node.Classes;
using DiGi.Node.WebAPI.Classes;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that the committed <c>Node.json</c> and <c>NodeAdmin.json</c> switch everything off, and that every key in them is a setting that is read.
        /// <para>The factories fail closed, so a file that could not be read would pass the first half: the second half reads the files themselves.</para>
        /// </summary>
        [Fact]
        public void Configuration_CommittedDefaultsDeny()
        {
            string directory = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!, "Defaults");

            NodeConfiguration nodeConfiguration = Create.NodeConfiguration(directory);
            Assert.False(nodeConfiguration.Enabled);
            Assert.Empty(nodeConfiguration.OperatorUserIds ?? []);
            Assert.Null(nodeConfiguration.ReleasesDirectory);
            Assert.Null(nodeConfiguration.SolverVersion);

            NodeAdminConfiguration nodeAdminConfiguration = Create.NodeAdminConfiguration(directory);
            Assert.False(nodeAdminConfiguration.Enabled);
            Assert.True(string.IsNullOrEmpty(nodeAdminConfiguration.Key));

            (string FileName, Type Type)[] files = [(Constants.FileName.NodeConfiguration, typeof(NodeConfiguration)), (Constants.FileName.NodeAdminConfiguration, typeof(NodeAdminConfiguration))];
            foreach ((string fileName, Type type) in files)
            {
                JsonObject? jsonObject = Query.ConfigurationJsonObject(Path.Combine(directory, fileName), type);
                Assert.NotNull(jsonObject);

                string[] names = [.. jsonObject.Select(x => x.Key).Where(x => x != Core.Constants.Serialization.PropertyName.Type).Order(StringComparer.Ordinal)];
                string[] names_Property = [.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Select(x => x.Name).Order(StringComparer.Ordinal)];

                Assert.Equal(names_Property, names);
            }
        }

        /// <summary>
        /// Verifies that a missing file, a file that is not JSON and a file with a value of the wrong kind each switch the service off and deny the operator.
        /// </summary>
        [Fact]
        public void Configuration_MissingOrBrokenFileDenies()
        {
            string directory = TemporaryDirectory();

            Assert.False(Create.NodeConfiguration(directory).Enabled);
            Assert.False(Create.NodeAdminConfiguration(directory).Enabled);
            Assert.False(Create.NodeConfiguration(null).Enabled);

            foreach (string content in new[] { "not json", "[1, 2]", "{ \"Enabled\": \"perhaps\" }" })
            {
                File.WriteAllText(Path.Combine(directory, Constants.FileName.NodeConfiguration), content);
                File.WriteAllText(Path.Combine(directory, Constants.FileName.NodeAdminConfiguration), content);

                Assert.False(Create.NodeConfiguration(directory).Enabled, content);
                Assert.False(Create.NodeAdminConfiguration(directory).Enabled, content);
            }
        }

        /// <summary>
        /// Verifies that a filled file is read, without a <c>_type</c> discriminator.
        /// </summary>
        [Fact]
        public void Configuration_FileIsRead()
        {
            string directory = TemporaryDirectory();
            File.WriteAllText(Path.Combine(directory, Constants.FileName.NodeConfiguration), "{ \"Enabled\": true, \"OperatorUserIds\": [3, 7], \"MinimumWindowsBuild\": 26100, \"MinimumVersion\": \"0.1.0\", \"NextMinimumVersion\": \"0.2.0\", \"NextMinimumVersionAt\": \"2027-01-15T00:00:00+00:00\", \"ProblemReportAddress\": \"problems@example.test\", \"ReleasesDirectory\": \"releases\", \"SolverVersion\": 2 }");
            File.WriteAllText(Path.Combine(directory, Constants.FileName.NodeAdminConfiguration), "{ \"Enabled\": true, \"Key\": \"test-key\", \"ReleaseKeys\": [ { \"KeyId\": \"release\", \"PublicKey\": \"AAAA\" } ] }");

            NodeConfiguration nodeConfiguration = Create.NodeConfiguration(directory);
            Assert.True(nodeConfiguration.Enabled);
            Assert.Equal([3, 7], nodeConfiguration.OperatorUserIds);
            Assert.Equal(26100, nodeConfiguration.MinimumWindowsBuild);
            Assert.Equal("0.1.0", nodeConfiguration.MinimumVersion);
            Assert.Equal("0.2.0", nodeConfiguration.NextMinimumVersion);
            Assert.Equal(new DateTimeOffset(2027, 1, 15, 0, 0, 0, TimeSpan.Zero), nodeConfiguration.NextMinimumVersionAt);
            Assert.Equal("problems@example.test", nodeConfiguration.ProblemReportAddress);
            Assert.Equal("releases", nodeConfiguration.ReleasesDirectory);
            Assert.Equal(2, nodeConfiguration.SolverVersion);

            NodeAdminConfiguration nodeAdminConfiguration = Create.NodeAdminConfiguration(directory);
            Assert.True(nodeAdminConfiguration.Enabled);
            Assert.Equal("test-key", nodeAdminConfiguration.Key);
            PackageKey packageKey = Assert.Single(nodeAdminConfiguration.ReleaseKeys ?? []);
            Assert.Equal("release", packageKey.KeyId);
        }

        /// <summary>
        /// Verifies that the settings carry every member through a JSON round trip and the copy constructor.
        /// </summary>
        [Fact]
        public void Configuration_RoundTrip()
        {
            NodeConfiguration nodeConfiguration = new(true, [3, 7], "problems@example.test", 26100, "0.1.0", "0.2.0", new DateTimeOffset(2027, 1, 15, 0, 0, 0, TimeSpan.Zero), "releases", 2);
            NodeAdminConfiguration nodeAdminConfiguration = new(true, "test-key", [new PackageKey("release", "AAAA")]);

            foreach (ISerializableObject serializableObject in new ISerializableObject[] { nodeConfiguration, nodeAdminConfiguration })
            {
                Core.xUnit.Query.SerializationCheck(serializableObject);
            }

            NodeConfiguration nodeConfiguration_Copy = new(nodeConfiguration);
            Assert.True(nodeConfiguration_Copy.Enabled);
            Assert.Equal([3, 7], nodeConfiguration_Copy.OperatorUserIds);
            Assert.Equal("problems@example.test", nodeConfiguration_Copy.ProblemReportAddress);
            Assert.Equal(26100, nodeConfiguration_Copy.MinimumWindowsBuild);
            Assert.Equal("0.1.0", nodeConfiguration_Copy.MinimumVersion);
            Assert.Equal("0.2.0", nodeConfiguration_Copy.NextMinimumVersion);
            Assert.Equal(nodeConfiguration.NextMinimumVersionAt, nodeConfiguration_Copy.NextMinimumVersionAt);
            Assert.Equal("releases", nodeConfiguration_Copy.ReleasesDirectory);
            Assert.Equal(2, nodeConfiguration_Copy.SolverVersion);

            NodeAdminConfiguration nodeAdminConfiguration_Copy = new(nodeAdminConfiguration);
            Assert.True(nodeAdminConfiguration_Copy.Enabled);
            Assert.Equal("test-key", nodeAdminConfiguration_Copy.Key);
            Assert.Equal("release", Assert.Single(nodeAdminConfiguration_Copy.ReleaseKeys ?? []).KeyId);
        }

        private static string TemporaryDirectory()
        {
            string result = Path.Combine(Core.xUnit.Query.ReportsDirectory(Assembly.GetExecutingAssembly())!, "Node.WebAPI", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(result);

            return result;
        }
    }
}

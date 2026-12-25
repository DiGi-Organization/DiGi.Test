using DiGi.GIS.PostgreSQL.UI.Classes;
using DiGi.Node.Classes;
using DiGi.Node.Enums;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;

namespace DiGi.GIS.PostgreSQL.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The connection file is read from its path, and no file is no connection.
        /// </summary>
        [Fact]
        public void NodeAdminClientConfigurationFile_Read()
        {
            string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.conf");
            File.WriteAllText(path, "Url=https://node.test/\r\nKey=abc\r\n");

            try
            {
                NodeAdminClientConfigurationFile? nodeAdminClientConfigurationFile = Create.NodeAdminClientConfigurationFile(path);

                Assert.Equal("https://node.test/", nodeAdminClientConfigurationFile?.Url);
                Assert.Equal("abc", nodeAdminClientConfigurationFile?.Key);
            }
            finally
            {
                File.Delete(path);
            }

            Assert.Null(Create.NodeAdminClientConfigurationFile(path));
        }

        /// <summary>
        /// The key is sent in the header <c>key</c>, only over HTTPS or to this machine, and there is no client without a key or an address.
        /// </summary>
        [Fact]
        public void HttpClient_NodeAdmin()
        {
            static NodeAdminClientConfigurationFile ConfigurationFile(string? url, string? key)
            {
                return new NodeAdminClientConfigurationFile() { Url = url, Key = key };
            }

            Assert.Null(Create.HttpClient_NodeAdmin(null));
            Assert.Null(Create.HttpClient_NodeAdmin(ConfigurationFile("https://node.test/", "")));
            Assert.Null(Create.HttpClient_NodeAdmin(ConfigurationFile("", "abc")));
            Assert.Null(Create.HttpClient_NodeAdmin(ConfigurationFile("node.test", "abc")));
            Assert.Null(Create.HttpClient_NodeAdmin(ConfigurationFile("http://node.test/", "abc")));

            using HttpClient? httpClient_Local = Create.HttpClient_NodeAdmin(ConfigurationFile("http://127.0.0.1:5000", "abc"));
            Assert.Equal("http://127.0.0.1:5000/", httpClient_Local?.BaseAddress?.ToString());

            using HttpClient? httpClient = Create.HttpClient_NodeAdmin(ConfigurationFile("https://node.test/api", " abc "));
            Assert.Equal("https://node.test/api/", httpClient?.BaseAddress?.ToString());
            Assert.Equal("abc", httpClient?.DefaultRequestHeaders.GetValues("key").Single());
        }

        /// <summary>
        /// A refusal is told apart: the key, a route the server does not have, and what the server itself says.
        /// </summary>
        [Fact]
        public void NodeAdminMessage()
        {
            Assert.Contains("key was refused", Query.NodeAdminMessage(HttpStatusCode.Unauthorized, null));
            Assert.Contains("may not be deployed", Query.NodeAdminMessage(HttpStatusCode.NotFound, ""));
            Assert.Contains("500", Query.NodeAdminMessage(HttpStatusCode.InternalServerError, "<html>"));
            Assert.Equal("The range is 1 to 5. (400)", Query.NodeAdminMessage(HttpStatusCode.BadRequest, Core.Convert.ToSystem_String(new NodeErrorResult("outOfRange", "The range is 1 to 5."))));
        }

        /// <summary>
        /// Whether a setting is offered for one account comes from the settings list of DiGi.Node, and a key this application does not know offers none.
        /// </summary>
        [Fact]
        public void NodeAdminSettingRows()
        {
            List<NodeSettingDefinition> nodeSettingDefinitions = DiGi.Node.Create.NodeSettingDefinitions();
            NodeSettingDefinition nodeSettingDefinition_Account = nodeSettingDefinitions.First(x => x.NodeSettingSources!.Contains(NodeSettingSource.Account));
            NodeSettingDefinition nodeSettingDefinition_Platform = nodeSettingDefinitions.First(x => x.NodeSettingSources!.Contains(NodeSettingSource.Platform) && !x.NodeSettingSources!.Contains(NodeSettingSource.Account));

            NodeSettingResult Result(string? key)
            {
                return new NodeSettingResult(key, 3, NodeSettingSource.Platform, 3, 3, null, null, 2, 1, 5, null, false);
            }

            List<NodeAdminSettingRow>? nodeAdminSettingRows = Create.NodeAdminSettingRows(new NodeSettingsResult(
                [Result(nodeSettingDefinition_Account.Key), Result(nodeSettingDefinition_Platform.Key), Result("later.setting")],
                [new NodeSettingUsage(nodeSettingDefinition_Account.Key, 4)]));

            Assert.NotNull(nodeAdminSettingRows);
            Assert.Equal(3, nodeAdminSettingRows.Count);
            Assert.True(nodeAdminSettingRows[0].IsAccountSettable);
            Assert.Equal(4, nodeAdminSettingRows[0].Usage);
            Assert.False(string.IsNullOrWhiteSpace(nodeAdminSettingRows[0].Description));
            Assert.Equal("1 – 5", nodeAdminSettingRows[0].Range);
            Assert.False(nodeAdminSettingRows[1].IsAccountSettable);
            Assert.True(nodeAdminSettingRows[1].IsPlatformSettable);
            Assert.False(nodeAdminSettingRows[2].IsAccountSettable);
            Assert.Null(nodeAdminSettingRows[2].Description);
            Assert.Null(Create.NodeAdminSettingRows(null));
        }

        /// <summary>
        /// The account is read from a typed number and from a text of the list.
        /// </summary>
        [Fact]
        public void NodeAdminUserId()
        {
            Assert.Equal(7, Query.NodeAdminUserId("7"));
            Assert.Equal(7, Query.NodeAdminUserId(" #7 "));
            Assert.Equal(7, Query.NodeAdminUserId(Query.NodeAdminText(new NodeUser(7, "a#b@node.test"))));
            Assert.Null(Query.NodeAdminUserId("a@node.test"));
            Assert.Null(Query.NodeAdminUserId(""));
            Assert.Null(Query.NodeAdminUserId(null));
        }
    }
}

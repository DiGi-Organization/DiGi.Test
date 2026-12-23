using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Interfaces;
using System;
using System.IO;
using System.Linq;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that <see cref="Create.NodePostgreSQLConverterManager(string?)"/> reads the configuration from the directory it is given rather than from the directory of DiGi.Node.PostgreSQL.dll (DiGi-Organization/DiGi.User.WebAPI#12): the service host loads a shared assembly from the first extension folder that ships it, which need not hold the configuration.
        /// <para>A folder with a configuration gives one converter carrying its values, an empty folder gives a manager without a converter, and a folder that does not exist gives null. Uses test values in a temporary folder and opens no connection.</para>
        /// </summary>
        [Fact]
        public void Create_NodePostgreSQLConverterManager_Directory()
        {
            string directory = Path.Combine(Path.GetTempPath(), "digi_xunit_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            try
            {
                NodePostgreSQLConverterManager? nodePostgreSQLConverterManager_Empty = Create.NodePostgreSQLConverterManager(directory);
                Assert.NotNull(nodePostgreSQLConverterManager_Empty);
                Assert.Empty(nodePostgreSQLConverterManager_Empty.GetPostgreSQLConverters<INodePostgreSQLConverter>() ?? []);

                File.WriteAllText(Path.Combine(directory, Constants.FileName.PostgreSQL_Main), "HOST=\"xunit.invalid\"\nPORT=\"5433\"\nUSERNAME=\"xunit\"\nPASSWORD=\"xunit\"\nDATABASE=\"node_xunit_directory\"\n");

                NodePostgreSQLConverter? nodePostgreSQLConverter = Create.NodePostgreSQLConverterManager(directory)?.GetPostgreSQLConverters<INodePostgreSQLConverter>()?.OfType<NodePostgreSQLConverter>().SingleOrDefault();
                Assert.NotNull(nodePostgreSQLConverter);
                Assert.Equal("xunit.invalid", nodePostgreSQLConverter.ConnectionData?.Host);
                Assert.Equal("node_xunit_directory", nodePostgreSQLConverter.ConnectionData?.Database);
                Assert.Equal(5433, nodePostgreSQLConverter.ConnectionData?.Port);

                Assert.Null(Create.NodePostgreSQLConverterManager(Path.Combine(directory, "missing")));
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }
    }
}

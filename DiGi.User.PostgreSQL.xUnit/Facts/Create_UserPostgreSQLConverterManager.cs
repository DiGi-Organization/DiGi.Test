using DiGi.User.PostgreSQL.Classes;
using System;
using System.IO;

namespace DiGi.User.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that <see cref="Create.UserPostgreSQLConverterManager(string?)"/> reads the configuration from the directory it is given rather than from the directory of DiGi.User.PostgreSQL.dll (DiGi-Organization/DiGi.User.WebAPI#12): the service host loads that shared assembly from the first extension folder that ships it, which need not hold the configuration.
        /// <para>A folder with a configuration gives one converter carrying its values, an empty folder gives a manager without a converter, and a folder that does not exist gives null. Uses test values in a temporary folder and opens no connection.</para>
        /// </summary>
        [Fact]
        public void Create_UserPostgreSQLConverterManager_Directory()
        {
            string directory = Path.Combine(Path.GetTempPath(), "digi_xunit_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            try
            {
                UserPostgreSQLConverterManager? userPostgreSQLConverterManager_Empty = Create.UserPostgreSQLConverterManager(directory);
                Assert.NotNull(userPostgreSQLConverterManager_Empty);
                Assert.Null(userPostgreSQLConverterManager_Empty.GetPostgreSQLConverter<UserPostgreSQLConverter>());

                File.WriteAllText(Path.Combine(directory, Constants.FileName.PostgreSQL_Main), "HOST=\"xunit.invalid\"\nPORT=\"5433\"\nUSERNAME=\"xunit\"\nPASSWORD=\"xunit\"\nDATABASE=\"user_xunit_directory\"\n");

                UserPostgreSQLConverter? userPostgreSQLConverter = Create.UserPostgreSQLConverterManager(directory)?.GetPostgreSQLConverter<UserPostgreSQLConverter>();
                Assert.NotNull(userPostgreSQLConverter);
                Assert.Equal("xunit.invalid", userPostgreSQLConverter.ConnectionData?.Host);
                Assert.Equal("user_xunit_directory", userPostgreSQLConverter.ConnectionData?.Database);
                Assert.Equal(5433, userPostgreSQLConverter.ConnectionData?.Port);

                Assert.Null(Create.UserPostgreSQLConverterManager(Path.Combine(directory, "missing")));
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }
    }
}

using DiGi.WebAPI.Classes;
using System;

namespace DiGi.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests what <see cref="Create.ClientAddressOptions"/> reads from the two environment variables
        /// (DiGi-Organization/DiGi.WebAPI#9): unset or empty trusts nobody, which is the default, and a list is
        /// trimmed with the entries that name no address dropped - so a stray space or a typo neither opens nor
        /// closes a trust. The variables hold real addresses of the deployment and are restored after the fact.
        /// </summary>
        [Fact]
        public void Create_ClientAddressOptions()
        {
            string? trustedProxies_Old = Environment.GetEnvironmentVariable(Constants.ClientAddress.TrustedProxiesEnvironmentVariable);
            string? trustedRelays_Old = Environment.GetEnvironmentVariable(Constants.ClientAddress.TrustedRelaysEnvironmentVariable);

            try
            {
                // Unset: nobody is trusted.
                Environment.SetEnvironmentVariable(Constants.ClientAddress.TrustedProxiesEnvironmentVariable, null);
                Environment.SetEnvironmentVariable(Constants.ClientAddress.TrustedRelaysEnvironmentVariable, null);

                ClientAddressOptions clientAddressOptions_Unset = Create.ClientAddressOptions();
                Assert.Null(clientAddressOptions_Unset.TrustedProxies);
                Assert.Null(clientAddressOptions_Unset.TrustedRelays);

                // Empty: still nobody.
                Environment.SetEnvironmentVariable(Constants.ClientAddress.TrustedProxiesEnvironmentVariable, string.Empty);
                Environment.SetEnvironmentVariable(Constants.ClientAddress.TrustedRelaysEnvironmentVariable, string.Empty);

                ClientAddressOptions clientAddressOptions_Empty = Create.ClientAddressOptions();
                Assert.Null(clientAddressOptions_Empty.TrustedProxies);
                Assert.Null(clientAddressOptions_Empty.TrustedRelays);

                // A list with spaces and an invalid entry: trimmed, and the entry that names no address is dropped.
                Environment.SetEnvironmentVariable(Constants.ClientAddress.TrustedProxiesEnvironmentVariable, " 203.0.113.7 , not-an-address , 192.0.2.1 ");
                Environment.SetEnvironmentVariable(Constants.ClientAddress.TrustedRelaysEnvironmentVariable, " not-an-address ");

                ClientAddressOptions clientAddressOptions_List = Create.ClientAddressOptions();
                Assert.NotNull(clientAddressOptions_List.TrustedProxies);
                Assert.Equal(["203.0.113.7", "192.0.2.1"], clientAddressOptions_List.TrustedProxies);
                Assert.Null(clientAddressOptions_List.TrustedRelays);
            }
            finally
            {
                Environment.SetEnvironmentVariable(Constants.ClientAddress.TrustedProxiesEnvironmentVariable, trustedProxies_Old);
                Environment.SetEnvironmentVariable(Constants.ClientAddress.TrustedRelaysEnvironmentVariable, trustedRelays_Old);
            }
        }
    }
}

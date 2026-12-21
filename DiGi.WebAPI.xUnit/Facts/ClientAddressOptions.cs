using DiGi.WebAPI.Classes;
using System.Linq;

namespace DiGi.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that <see cref="Classes.ClientAddressOptions"/> initializes with both lists null, which is the
        /// default that trusts nobody.
        /// </summary>
        [Fact]
        public void ClientAddressOptions_Defaults()
        {
            ClientAddressOptions clientAddressOptions = new();

            Assert.Null(clientAddressOptions.TrustedProxies);
            Assert.Null(clientAddressOptions.TrustedRelays);
        }

        /// <summary>
        /// Tests that the copy constructor of <see cref="Classes.ClientAddressOptions"/> copies both lists member by
        /// member and clones them - changing one list does not change the other - and that a null list, which trusts
        /// nobody, stays null rather than becoming an empty list.
        /// </summary>
        [Fact]
        public void ClientAddressOptions_CopyConstructor()
        {
            ClientAddressOptions clientAddressOptions_Source = new()
            {
                TrustedProxies = ["203.0.113.7", "192.0.2.1"],
                TrustedRelays = ["192.0.2.20"],
            };

            ClientAddressOptions clientAddressOptions_Copy = new(clientAddressOptions_Source);

            Assert.Equal(clientAddressOptions_Source.TrustedProxies, clientAddressOptions_Copy.TrustedProxies);
            Assert.Equal(clientAddressOptions_Source.TrustedRelays, clientAddressOptions_Copy.TrustedRelays);

            // A copy is a copy: extending one list does not reach the other.
            Assert.NotNull(clientAddressOptions_Copy.TrustedProxies);
            clientAddressOptions_Copy.TrustedProxies.Add("198.51.100.9");
            Assert.Equal(2, clientAddressOptions_Source.TrustedProxies?.Count);

            // A null list stays null.
            ClientAddressOptions clientAddressOptions_Null = new(new ClientAddressOptions());
            Assert.Null(clientAddressOptions_Null.TrustedProxies);
            Assert.Null(clientAddressOptions_Null.TrustedRelays);
        }

        /// <summary>
        /// Tests that <see cref="Classes.ClientAddressOptions"/> round-trips through its string form: both lists
        /// survive unchanged, a null list stays null, and the result passes the serialization check.
        /// </summary>
        [Fact]
        public void ClientAddressOptions_JsonObjectConstructor()
        {
            ClientAddressOptions clientAddressOptions_Original = new()
            {
                TrustedProxies = ["203.0.113.7", "192.0.2.1"],
                TrustedRelays = ["192.0.2.20"],
            };

            string? json = Core.Convert.ToSystem_String(clientAddressOptions_Original);
            Assert.NotNull(json);

            ClientAddressOptions? clientAddressOptions_Deserialized = Core.Convert.ToDiGi<ClientAddressOptions>(json)?.FirstOrDefault();
            Assert.NotNull(clientAddressOptions_Deserialized);
            Assert.Equal(clientAddressOptions_Original.TrustedProxies, clientAddressOptions_Deserialized.TrustedProxies);
            Assert.Equal(clientAddressOptions_Original.TrustedRelays, clientAddressOptions_Deserialized.TrustedRelays);

            Core.xUnit.Query.SerializationCheck(clientAddressOptions_Original);

            // The default - both lists null - round-trips as null, which is not the same as an empty list.
            string? json_Default = Core.Convert.ToSystem_String(new ClientAddressOptions());
            Assert.NotNull(json_Default);

            ClientAddressOptions? clientAddressOptions_Default = Core.Convert.ToDiGi<ClientAddressOptions>(json_Default)?.FirstOrDefault();
            Assert.NotNull(clientAddressOptions_Default);
            Assert.Null(clientAddressOptions_Default.TrustedProxies);
            Assert.Null(clientAddressOptions_Default.TrustedRelays);
        }
    }
}

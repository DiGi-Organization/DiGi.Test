using System;

namespace DiGi.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that <see cref="DiGi.WebAPI.Classes.AccessTokenIdentity"/> carries the email, identifier, name and scope it was given, a token without a name included (DiGi.WebAPI#8).
        /// </summary>
        [Fact]
        public void AccessTokenIdentity()
        {
            Guid id = Guid.NewGuid();
            DiGi.WebAPI.Classes.AccessTokenIdentity accessTokenIdentity = new("owner@example.com", id, "Claude", DiGi.WebAPI.Constants.AccessTokenScope.NodeRun);
            Assert.Equal(("owner@example.com", id, "Claude", "node.run"), (accessTokenIdentity.Email, accessTokenIdentity.Id, accessTokenIdentity.Name, accessTokenIdentity.Scope));
            Assert.Null(new DiGi.WebAPI.Classes.AccessTokenIdentity("owner@example.com", id, null, "node.read").Name);
        }
    }
}

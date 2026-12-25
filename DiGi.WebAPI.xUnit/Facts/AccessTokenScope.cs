using System.Linq;
using System.Reflection;

namespace DiGi.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that <see cref="DiGi.WebAPI.Constants.AccessTokenScope.NodeRead"/> is <c>node.read</c> and differs from every other scope of the class: a scope's value is stored with every token, so a duplicate would make one token open another scope's routes.
        /// </summary>
        [Fact]
        public void AccessTokenScope_NodeRead()
        {
            Assert.Equal("node.read", DiGi.WebAPI.Constants.AccessTokenScope.NodeRead);
            Assert.NotEqual(DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead, DiGi.WebAPI.Constants.AccessTokenScope.NodeRead);

            FieldInfo[] fieldInfos = typeof(DiGi.WebAPI.Constants.AccessTokenScope).GetFields(BindingFlags.Public | BindingFlags.Static);
            Assert.Equal(fieldInfos.Length, fieldInfos.Select(fieldInfo => fieldInfo.GetRawConstantValue()).Distinct().Count());
        }

        /// <summary>
        /// Verifies that <see cref="DiGi.WebAPI.Constants.AccessTokenScope.NodeRun"/> is <c>node.run</c>: the value is stored with every token (DiGi.WebAPI#8).
        /// </summary>
        [Fact]
        public void AccessTokenScope_NodeRun()
        {
            Assert.Equal("node.run", DiGi.WebAPI.Constants.AccessTokenScope.NodeRun);
        }
    }
}

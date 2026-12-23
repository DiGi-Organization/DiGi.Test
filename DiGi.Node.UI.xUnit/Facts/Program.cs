using System.Reflection;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that the installer comes first at every start: the entry point is <see cref="UI.Program"/> and not the one WPF generates, or an install, an update and an uninstall would open the tray.
        /// </summary>
        [Fact]
        public void Program_IsEntryPoint()
        {
            Assert.Equal(typeof(UI.Program), typeof(App).Assembly.EntryPoint?.DeclaringType);
        }

        /// <summary>
        /// Verifies that a build made the normal way trusts no trial key and has no development server. Only <c>PackNode.ps1 -Trial</c> compiles one in.
        /// </summary>
        [Fact]
        public void ReleasePackageKeys_NoTrialKey()
        {
            Assert.DoesNotContain(typeof(App).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>(), x => x.Key.StartsWith("NodeTrial", System.StringComparison.Ordinal));
            Assert.DoesNotContain(Query.ReleasePackageKeys(), x => x.KeyId!.StartsWith("trial-", System.StringComparison.Ordinal));
            Assert.All(Query.ReleasePackageKeys(), x => Assert.NotNull(DiGi.Node.Convert.ToSystem_ECParameters(x)));
        }

        /// <summary>
        /// Verifies that a normal build trusts two different release keys, the current and the next one: with one alone a lost drive would end all updates.
        /// </summary>
        [Fact]
        public void ReleasePackageKeys_CurrentAndNext()
        {
            Assert.Equal(2, Query.ReleasePackageKeys().Select(x => x.KeyId).Distinct().Count());
            Assert.Equal(2, Query.ReleasePackageKeys().Select(x => x.PublicKey).Distinct().Count());
        }
    }
}

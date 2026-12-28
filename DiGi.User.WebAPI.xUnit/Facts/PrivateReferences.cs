using DiGi.User.PostgreSQL.Classes;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Proves that neither the project file nor the built assembly names a <c>DiGi.Node</c> assembly: that repository is private, and a clone of the public ones has to build this project without it (DiGi.User.WebAPI#14).
        /// </summary>
        [Fact]
        public void PrivateReferences_None()
        {
            Assert.DoesNotContain(typeof(Modify).Assembly.GetReferencedAssemblies(), x => x.Name!.StartsWith("DiGi.Node", StringComparison.Ordinal));

            string? directory_Files = Core.xUnit.Query.FilesDirectory(Assembly.GetExecutingAssembly());
            Assert.False(string.IsNullOrWhiteSpace(directory_Files));
            string path = Path.GetFullPath(Path.Combine(directory_Files, "..", "..", "DiGi.User.WebAPI", "DiGi.User.WebAPI", "DiGi.User.WebAPI.csproj"));
            Assert.True(File.Exists(path), path);
            Assert.DoesNotContain("DiGi.Node", File.ReadAllText(path), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Proves that <see cref="Modify.InitializeAsync(IServiceCollection)"/> registers exactly one <see cref="UserPostgreSQLConverter"/> under its own type and as a singleton, with or without a configuration: the other extensions of the service host read accounts through it.
        /// </summary>
        [Fact]
        public async Task UserPostgreSQLConverter_Registration()
        {
            ServiceCollection serviceCollection = new();
            await serviceCollection.InitializeAsync();

            ServiceDescriptor serviceDescriptor = Assert.Single(serviceCollection, x => x.ServiceType == typeof(UserPostgreSQLConverter));
            Assert.Equal(ServiceLifetime.Singleton, serviceDescriptor.Lifetime);

            await using ServiceProvider serviceProvider = serviceCollection.BuildServiceProvider();
            Assert.NotNull(serviceProvider.GetService<UserPostgreSQLConverter>());
        }
    }
}

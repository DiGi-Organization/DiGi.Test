using DiGi.Node.WebAPI.Classes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Linq;
using System.Reflection;

namespace DiGi.Node.WebAPI.xUnit
{
    /// <summary>
    /// Contains the facts of DiGi.Node.WebAPI.
    /// </summary>
    public partial class Facts
    {
        /// <summary>
        /// Asserts that every controller of <c>DiGi.Node.WebAPI</c> can be activated by MVC: exactly one public constructor and an object factory built the way MVC builds it.
        /// <para>A second public constructor fails only at activation, as HTTP 500 on every action of the controller.</para>
        /// </summary>
        [Fact]
        public void ControllerActivation_SingleApplicableConstructor()
        {
            Type[] types = [.. typeof(NodeReleaseController).Assembly.GetTypes().Where(x => x.IsPublic && !x.IsAbstract && typeof(ControllerBase).IsAssignableFrom(x))];

            Assert.NotEmpty(types);

            foreach (Type type in types)
            {
                ConstructorInfo[] constructorInfos = type.GetConstructors();

                Assert.True(constructorInfos.Length == 1, $"{type.FullName} declares {constructorInfos.Length} public constructors. MVC cannot activate it - every action would answer HTTP 500.");
                Assert.NotNull(ActivatorUtilities.CreateFactory(type, Type.EmptyTypes));
            }
        }
    }
}

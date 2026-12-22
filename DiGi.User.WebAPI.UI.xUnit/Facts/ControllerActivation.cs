using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Asserts that every controller of <c>DiGi.User.WebAPI.UI</c> can be activated by MVC: exactly one public constructor and
        /// an object factory built through the activation path MVC uses (<c>ActivatorUtilities.CreateFactory(type, Type.EmptyTypes)</c>).
        /// <para>A second public constructor fails only at activation, as HTTP 500 on every action of the controller - here
        /// <c>/login</c>, <c>user/login</c>, <c>user/me</c>, <c>user/session</c>, <c>user/session/refresh</c>, <c>user/logout</c> and the
        /// <c>user/nodes</c> relay routes of <see cref="NodesController"/>.</para>
        /// </summary>
        [Fact]
        public void ControllerActivation_SingleApplicableConstructor()
        {
            Assembly assembly = typeof(UserController).Assembly;

            List<Type> types =
            [
                .. assembly.GetTypes()
                    .Where(x => x.IsPublic && !x.IsAbstract && typeof(ControllerBase).IsAssignableFrom(x))
                    .OrderBy(x => x.FullName)
            ];

            Assert.Equal([typeof(NodesController), typeof(UserController)], types);

            foreach (Type type in types)
            {
                ConstructorInfo[] constructorInfos = type.GetConstructors();

                Assert.True(constructorInfos.Length == 1, $"{type.FullName} declares {constructorInfos.Length} public constructors. MVC cannot activate it - every action would answer HTTP 500.");

                ObjectFactory objectFactory = ActivatorUtilities.CreateFactory(type, Type.EmptyTypes);

                Assert.NotNull(objectFactory);
            }
        }
    }
}

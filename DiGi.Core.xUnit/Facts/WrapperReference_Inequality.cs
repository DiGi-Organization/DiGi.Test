using System;
using System.Reflection;

namespace DiGi.Core.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that the <c>!=</c> operator of the internal <c>DiGi.Core.IO.Wrapper.Classes.WrapperReference</c> is the
        /// negation of its <c>==</c> operator for equal, different and null operands.
        /// <para>The type and its <c>WrapperGuidReference</c> subclass are internal, so both operators are reached through
        /// reflection.</para>
        /// </summary>
        [Fact]
        public void WrapperReference_Inequality()
        {
            Type type = typeof(DiGi.Core.IO.Classes.FileFilter).Assembly.GetType("DiGi.Core.IO.Wrapper.Classes.WrapperGuidReference", true)!;

            MethodInfo? methodInfo_Equality = type.GetMethod("op_Equality", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
            MethodInfo? methodInfo_Inequality = type.GetMethod("op_Inequality", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
            Assert.NotNull(methodInfo_Equality);
            Assert.NotNull(methodInfo_Inequality);

            Guid guid = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
            object? wrapperReference_1 = Activator.CreateInstance(type, "DiGi.Core.Classes.Category,DiGi.Core", guid);
            object? wrapperReference_2 = Activator.CreateInstance(type, "DiGi.Core.Classes.Category,DiGi.Core", guid);
            object? wrapperReference_3 = Activator.CreateInstance(type, "DiGi.Core.Classes.Category,DiGi.Core", Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7"));

            bool Equality(object? value_1, object? value_2) => (bool)methodInfo_Equality!.Invoke(null, [value_1, value_2])!;
            bool Inequality(object? value_1, object? value_2) => (bool)methodInfo_Inequality!.Invoke(null, [value_1, value_2])!;

            Assert.True(Equality(wrapperReference_1, wrapperReference_2));
            Assert.False(Inequality(wrapperReference_1, wrapperReference_2));

            Assert.False(Equality(wrapperReference_1, wrapperReference_3));
            Assert.True(Inequality(wrapperReference_1, wrapperReference_3));

            Assert.False(Equality(wrapperReference_1, null));
            Assert.True(Inequality(wrapperReference_1, null));
            Assert.True(Inequality(null, wrapperReference_1));

            Assert.True(Equality(null, null));
            Assert.False(Inequality(null, null));
        }
    }
}

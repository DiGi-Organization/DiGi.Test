using DiGi.Core.Interfaces;
using DiGi.Node.Classes;
using DiGi.Node.Interfaces;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;

namespace DiGi.Node.xUnit
{
    /// <summary>
    /// Contains the facts of DiGi.Node and DiGi.Node.Runtime.
    /// </summary>
    public partial class Facts
    {
        /// <summary>
        /// Gets every contract of DiGi.Node, found by reflection, so a new one is covered without a change here.
        /// </summary>
        public static TheoryData<Type> ContractTypes => [.. typeof(Classes.Node).Assembly.GetTypes().Where(x => x.IsClass && !x.IsAbstract && typeof(INodeSerializableObject).IsAssignableFrom(x)).OrderBy(x => x.Name, StringComparer.Ordinal)];

        /// <summary>
        /// Verifies that the contracts the issue names exist, so the reflection of <see cref="ContractTypes"/> cannot become empty unnoticed.
        /// </summary>
        [Fact]
        public void Contracts_Exist()
        {
            HashSet<Type> types = [.. ContractTypes.Cast<object[]>().Select(x => (Type)x[0])];

            Assert.Superset(new HashSet<Type> { typeof(Classes.Node), typeof(NodeJob), typeof(PackageManifest), typeof(NodeTaskResult), typeof(NodeSpecification), typeof(CpuSpecification), typeof(GpuSpecification), typeof(BenchmarkSpecification), typeof(PackageRequirements), typeof(NodeFitResult), typeof(NodeSettingDefinition), typeof(NodeSettingResult), typeof(NodeJobMeasures), typeof(NodeUser), typeof(NodeWorkflow), typeof(NodeWorkflowStep), typeof(PackagePort) }, types);
        }

        /// <summary>
        /// Verifies that a contract with every member set carries each one through the constructor, the copy constructor and a JSON round trip, and passes <c>SerializationCheck</c>.
        /// </summary>
        /// <param name="type">The contract.</param>
        [Theory]
        [MemberData(nameof(ContractTypes))]
        public void Contracts_RoundTrip(Type type)
        {
            int seed = 0;
            ISerializableObject serializableObject = Filled(type, ref seed);

            foreach (PropertyInfo propertyInfo in Properties(type))
            {
                object? value = propertyInfo.GetValue(serializableObject);
                Assert.True(value is not null && !value.Equals(propertyInfo.PropertyType.IsValueType ? Activator.CreateInstance(propertyInfo.PropertyType) : null), $"{type.Name}.{propertyInfo.Name} is not set by the constructor");
            }

            ISerializableObject serializableObject_Copy = (ISerializableObject)type.GetConstructor([type])!.Invoke([serializableObject]);
            ISerializableObject serializableObject_Json = (ISerializableObject)type.GetConstructor([typeof(JsonObject)])!.Invoke([JsonNode.Parse(Core.Convert.ToSystem_String(serializableObject)!) as JsonObject]);

            foreach (PropertyInfo propertyInfo in Properties(type))
            {
                string expected = Text(propertyInfo.GetValue(serializableObject));
                Assert.Equal(expected, Text(propertyInfo.GetValue(serializableObject_Copy)));
                Assert.Equal(expected, Text(propertyInfo.GetValue(serializableObject_Json)));
            }

            Core.xUnit.Query.SerializationCheck(serializableObject);
        }

        /// <summary>
        /// Verifies that a contract made from nothing keeps every value it does not know as null, never as 0, also after a JSON round trip.
        /// </summary>
        /// <param name="type">The contract.</param>
        [Theory]
        [MemberData(nameof(ContractTypes))]
        public void Contracts_Empty(Type type)
        {
            ISerializableObject serializableObject = (ISerializableObject)type.GetConstructor([type])!.Invoke([null]);
            ISerializableObject serializableObject_Json = (ISerializableObject)type.GetConstructor([typeof(JsonObject)])!.Invoke([JsonNode.Parse(Core.Convert.ToSystem_String(serializableObject)!) as JsonObject]);

            foreach (PropertyInfo propertyInfo in Properties(type))
            {
                object? expected = typeof(ISerializableOptions).IsAssignableFrom(type) ? propertyInfo.GetValue(serializableObject) : propertyInfo.PropertyType.IsValueType ? Activator.CreateInstance(propertyInfo.PropertyType) : null;
                Assert.Equal(expected, propertyInfo.GetValue(serializableObject));
                Assert.Equal(expected, propertyInfo.GetValue(serializableObject_Json));
            }

            Core.xUnit.Query.SerializationCheck(serializableObject);
        }

        /// <summary>
        /// Verifies that the measures of a claim carry the eight agreed values and that all of them may be unknown.
        /// </summary>
        [Fact]
        public void NodeJobMeasures_AllNullable()
        {
            Assert.Equal(["CpuSeconds", "GrantedThreads", "InputBytes", "OutputBytes", "PeakMemoryMiB", "RunSeconds", "SpeedSingle", "Units"], Properties(typeof(NodeJobMeasures)).Select(x => x.Name).Order(StringComparer.Ordinal));
            Assert.All(Properties(typeof(NodeJobMeasures)), x => Assert.NotNull(Nullable.GetUnderlyingType(x.PropertyType)));
        }

        /// <summary>
        /// Verifies that the failed answers with a value of their own keep the code and message of <see cref="NodeErrorResult"/>, which <see cref="Contracts_RoundTrip"/> does not see because it compares declared members only.
        /// </summary>
        [Fact]
        public void Contracts_ErrorResultsKeepCode()
        {
            Guid packageId = Guid.NewGuid();

            NodeUpdateRequiredResult nodeUpdateRequiredResult = new("UpdateRequired", "Update DiGi Node", "0.2.0");
            NodePackageDisabledResult nodePackageDisabledResult = new("PackageDisabled", "A newer version exists", packageId);

            NodeUpdateRequiredResult nodeUpdateRequiredResult_Json = new(JsonNode.Parse(Core.Convert.ToSystem_String(nodeUpdateRequiredResult)!) as JsonObject);
            NodePackageDisabledResult nodePackageDisabledResult_Json = new(JsonNode.Parse(Core.Convert.ToSystem_String(nodePackageDisabledResult)!) as JsonObject);

            foreach (NodeUpdateRequiredResult nodeUpdateRequiredResult_Temp in new[] { nodeUpdateRequiredResult_Json, new NodeUpdateRequiredResult(nodeUpdateRequiredResult) })
            {
                Assert.Equal("UpdateRequired", nodeUpdateRequiredResult_Temp.Code);
                Assert.Equal("Update DiGi Node", nodeUpdateRequiredResult_Temp.Message);
                Assert.Equal("0.2.0", nodeUpdateRequiredResult_Temp.MinimumVersion);
            }

            foreach (NodePackageDisabledResult nodePackageDisabledResult_Temp in new[] { nodePackageDisabledResult_Json, new NodePackageDisabledResult(nodePackageDisabledResult) })
            {
                Assert.Equal("PackageDisabled", nodePackageDisabledResult_Temp.Code);
                Assert.Equal("A newer version exists", nodePackageDisabledResult_Temp.Message);
                Assert.Equal(packageId, nodePackageDisabledResult_Temp.PackageId);
            }
        }

        /// <summary>
        /// Verifies that changing a list taken from a contract does not change the contract.
        /// </summary>
        [Fact]
        public void Contracts_ListsAreCopies()
        {
            PackageKeyList packageKeyList = new(1, null, null, [new PackageKey("a", "b")]);
            packageKeyList.ServerKeys!.Clear();

            Assert.Single(packageKeyList.ServerKeys!);
        }

        private static IEnumerable<PropertyInfo> Properties(Type type)
        {
            return type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        }

        private static string Text(object? value)
        {
            return value switch
            {
                null => "null",
                string text => text,
                ISerializableObject serializableObject => Core.Convert.ToSystem_String(serializableObject)!,
                IEnumerable enumerable => string.Join("|", enumerable.Cast<object?>().Select(Text)),
                IFormattable formattable => formattable.ToString(value is DateTimeOffset ? "O" : null, System.Globalization.CultureInfo.InvariantCulture),
                _ => value.ToString()!,
            };
        }

        private static ISerializableObject Filled(Type type, ref int seed)
        {
            ConstructorInfo constructorInfo = type.GetConstructors().OrderByDescending(x => x.GetParameters().Length).First();
            if (typeof(ISerializableOptions).IsAssignableFrom(type))
            {
                object options = Activator.CreateInstance(type)!;
                foreach (PropertyInfo propertyInfo in Properties(type))
                {
                    propertyInfo.SetValue(options, Value(propertyInfo.PropertyType, ref seed));
                }

                return (ISerializableObject)options;
            }

            // PackageKey and others have a single-parameter or short constructor too, so the copy and JSON ones are excluded by type.
            constructorInfo = type.GetConstructors().Single(x => x.GetParameters() is not [{ ParameterType: Type parameterType }] || (parameterType != type && parameterType != typeof(JsonObject)));

            List<object?> values = [];
            foreach (ParameterInfo parameterInfo in constructorInfo.GetParameters())
            {
                values.Add(Value(parameterInfo.ParameterType, ref seed));
            }

            return (ISerializableObject)constructorInfo.Invoke([.. values]);
        }

        private static object Value(Type type, ref int seed)
        {
            Type type_Temp = Nullable.GetUnderlyingType(type) ?? type;
            seed++;

            if (type_Temp.IsEnum)
            {
                Array array = Enum.GetValues(type_Temp);
                return array.GetValue(1 + (seed % (array.Length - 1)))!;
            }

            if (type_Temp.IsGenericType)
            {
                Type type_Element = type_Temp.GetGenericArguments()[0];
                Array array = Array.CreateInstance(type_Element, 2);
                array.SetValue(Value(type_Element, ref seed), 0);
                array.SetValue(Value(type_Element, ref seed), 1);
                return array;
            }

            return type_Temp switch
            {
                _ when type_Temp == typeof(string) => $"Zażółć \"{seed}\" 🏠",
                _ when type_Temp == typeof(int) => seed,
                _ when type_Temp == typeof(long) => 5_000_000_000L + seed,
                _ when type_Temp == typeof(double) => seed + 0.25,
                _ when type_Temp == typeof(bool) => true,
                _ when type_Temp == typeof(Guid) => new Guid(seed, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10),
                _ when type_Temp == typeof(DateTimeOffset) => new DateTimeOffset(2026, 12, 20, 8, 12, 0, TimeSpan.FromHours(1)).AddSeconds(seed),
                _ => Filled(type_Temp, ref seed),
            };
        }
    }
}

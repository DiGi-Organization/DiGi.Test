using DiGi.Core.Classes;
using DiGi.Core.Interfaces;
using DiGi.Core.Parameter.Classes;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace DiGi.Core.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that the factory returns null, instead of throwing, when the requested type is abstract and the JSON
        /// object does not say which concrete type to create.
        /// </summary>
        [Fact]
        public void SerializableObject_AbstractTypeWithoutType_ReturnsNull()
        {
            Assert.Null(Create.SerializableObject<ParameterValue>(new JsonObject()));
            Assert.Null(Create.SerializableObject<ParameterValue>(new JsonObject() { ["Name"] = "Test" }));
            Assert.Null(Convert.ToDiGi<ParameterValue>("{}"));

            List<ParameterValue>? parameterValues = Create.SerializableObjects<ParameterValue>(new JsonArray(new JsonObject()));
            Assert.NotNull(parameterValues);
            Assert.Empty(parameterValues!);
        }

        /// <summary>
        /// Verifies that the factory returns null when the JSON object names an abstract type.
        /// </summary>
        [Fact]
        public void SerializableObject_AbstractTypeName_ReturnsNull()
        {
            JsonObject jsonObject = new() { [Constants.Serialization.PropertyName.Type] = Core.Query.FullTypeName(typeof(ParameterValue)) };

            Assert.Null(Create.SerializableObject<ParameterValue>(jsonObject));
        }

        /// <summary>
        /// Verifies that an abstract base class of <see cref="SerializableObjectWrapper"/> is served by the wrapper, the
        /// same way an interface is, when the JSON object does not say which concrete type to create.
        /// </summary>
        [Fact]
        public void SerializableObject_AbstractBaseOfWrapper_ReturnsWrapper()
        {
            Assert.IsType<SerializableObjectWrapper>(Create.SerializableObject<ISerializableObject>(new JsonObject()));
            Assert.IsType<SerializableObjectWrapper>(Create.SerializableObject<Core.Classes.SerializableObject>(new JsonObject()));
            Assert.IsType<SerializableObjectWrapper>((Core.Classes.SerializableObject?)new JsonObject());
        }
    }
}

using DiGi.Node.Classes;
using System.Collections.Generic;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies how a parameter names artifacts: one id, several, each with or without the prefix; anything else names none.
        /// </summary>
        /// <param name="value">The value of the parameter, where A and B stand for ids.</param>
        /// <param name="expected">The ids found, or null.</param>
        [Theory]
        [InlineData("\"A\"", "A")]
        [InlineData("\"sha256:A\"", "A")]
        [InlineData("[\"B\",\"sha256:A\",\"B\"]", "B A B")]
        [InlineData("[]", "")]
        [InlineData("[\"A\",5]", null)]
        [InlineData("\"text\"", null)]
        [InlineData("null", null)]
        [InlineData("{}", null)]
        [InlineData("{", null)]
        public void NodeWorkflowArtifactIds_Values(string value, string? expected)
        {
            string ids(string text) => text.Replace("A", new string('a', 64)).Replace("B", new string('b', 64));

            List<string>? sha256s = Query.NodeWorkflowArtifactIds(ids($"{{\"model\":{value}}}"), "model");

            Assert.Equal(expected is null ? null : ids(expected), sha256s is null ? null : string.Join(" ", sha256s));
            Assert.Null(Query.NodeWorkflowArtifactIds(ids($"{{\"model\":{value}}}"), "other"));
        }

        /// <summary>
        /// Verifies that the values of a workflow reach the parameters of a step as they were written, at any depth, and that a missing one leaves its member out.
        /// </summary>
        /// <param name="stepParametersJson">The parameters of the step.</param>
        /// <param name="expected">The parameters with the values, or null.</param>
        [Theory]
        [InlineData(null, "{}")]
        [InlineData("""{"a":1.50,"b":"text"}""", """{"a":1.50,"b":"text"}""")]
        [InlineData("""{"a":"$params.number","b":{"c":["$params.object","$params.missing"]}}""", """{"a":2.50,"b":{"c":[{"x":"$params.number"},null]}}""")]
        [InlineData("""{"a":"$params.missing","b":"$params.nothing"}""", """{"b":null}""")]
        [InlineData("[]", null)]
        [InlineData("""{"a":1,"a":2}""", null)]
        public void NodeWorkflowStepParametersJson_Values(string? stepParametersJson, string? expected)
        {
            Assert.Equal(expected, Query.NodeWorkflowStepParametersJson(stepParametersJson, """{"number":2.50,"object":{"x":"$params.number"},"nothing":null}"""));
        }

        /// <summary>
        /// Verifies what the order of the steps follows from, and which outputs are the result: those nobody takes, and after a failure also those only an unfinished step would have taken.
        /// </summary>
        [Fact]
        public void NodeWorkflowSteps_ProducersAndFinal()
        {
            NodeWorkflow nodeWorkflow = Workflow();
            string sha256 = new('a', 64);

            Assert.Empty(nodeWorkflow.Steps![0].NodeWorkflowProducerIds());
            Assert.Equal(["variants"], nodeWorkflow.Steps[1].NodeWorkflowProducerIds());
            Assert.Equal(["simulate"], nodeWorkflow.Steps[2].NodeWorkflowProducerIds());

            Assert.Equal(["compare"], nodeWorkflow.NodeWorkflowFinalStepIds());
            Assert.Equal(["simulate", "compare"], nodeWorkflow.NodeWorkflowFinalStepIds(["compare"]));
            Assert.Equal(["variants", "simulate", "compare"], nodeWorkflow.NodeWorkflowFinalStepIds(["simulate", "compare"]));
            Assert.Equal([sha256], nodeWorkflow.NodeWorkflowInputArtifactIds($"{{\"model\":\"{sha256}\",\"weather\":\"{sha256}\",\"count\":3}}"));
        }
    }
}

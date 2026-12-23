using DiGi.Node.Classes;
using DiGi.Node.Enums;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        private const string workflowParametersJson = """{"type":"object","properties":{"model":{"type":"string"},"weather":{"type":"string"},"count":{"type":"integer"}}}""";

        /// <summary>
        /// Verifies that the example of the design (18 §5.1), a source, a map and a reduce, is valid.
        /// </summary>
        [Fact]
        public void NodeWorkflowErrors_Valid()
        {
            Assert.Equal([], Workflow().NodeWorkflowErrors(Manifests()));
        }

        /// <summary>
        /// Verifies that a step the server itself runs takes everything and fits after a mapped step, but takes no map itself.
        /// </summary>
        [Fact]
        public void NodeWorkflowErrors_ServerStep()
        {
            List<PackageManifest> packageManifests = [.. Manifests(), Manifest_Step("server.result", [new PackagePort("results", NodeArtifactKind.Undefined, PackagePortCount.Many, null, null)], [])];
            NodeWorkflowStep step(string binding, NodeWorkflowMap? nodeWorkflowMap) => new("result", "server.result", "1.0.0", [new NodeWorkflowInput("results", binding)], null, nodeWorkflowMap, false);
            NodeWorkflow workflow(NodeWorkflowStep nodeWorkflowStep) => new("a", "1.0.0", workflowParametersJson, [.. Workflow().Steps!, nodeWorkflowStep], null);

            Assert.Equal([], workflow(step("simulate.result[*]", null)).NodeWorkflowErrors(packageManifests));
            Assert.Equal("Step 'result': a server step runs once and takes no map.", Assert.Single(workflow(step("$item", new NodeWorkflowMap("variants.models", 1))).NodeWorkflowErrors(packageManifests)));
            Assert.Equal((true, false, false), (DiGi.Node.Query.IsServerStepName("Server.x"), DiGi.Node.Query.IsServerStepName("serverx"), DiGi.Node.Query.IsServerStepName(null)));
        }

        /// <summary>
        /// Verifies that each broken rule is reported once, with the id of its step.
        /// </summary>
        /// <param name="change">What is broken.</param>
        /// <param name="message">The expected start of the message.</param>
        [Theory]
        [InlineData("package", "Step 'simulate': the package")]
        [InlineData("version", "Step 'simulate': the package")]
        [InlineData("type", "Step 'compare': the binding 'simulate.result[*]' does not fit the input 'results'. The type A.Result")]
        [InlineData("kind", "Step 'simulate': the binding '$params.weather'")]
        [InlineData("collection", "Step 'simulate': the map runs over 'variants.first', which is not a collection")]
        [InlineData("single", "Step 'compare': the binding 'simulate.result' of the input 'results' must end with [*]")]
        [InlineData("all", "Step 'simulate': the binding 'variants.models[*]' of the map takes all outputs of a step that runs once")]
        [InlineData("several", "Step 'simulate': the binding '$item' gives several")]
        [InlineData("item", "Step 'compare': $item in the input 'results' has no map")]
        [InlineData("unreadable", "Step 'compare': the binding 'simulate' of the input 'results' cannot be read")]
        [InlineData("unknownStep", "Step 'compare': the binding 'other.result' of the input 'results' names an unknown step")]
        [InlineData("unknownOutput", "Step 'compare': the binding 'simulate.other[*]' of the input 'results' names an unknown output")]
        [InlineData("unknownInput", "Step 'variants': the package has no input 'other'")]
        [InlineData("unbound", "Step 'simulate': the input 'weather' is not bound")]
        [InlineData("twice", "Step 'variants': the input 'model' is bound twice")]
        [InlineData("parameter", "Step 'variants': the workflow has no parameter for the binding '$params.other'")]
        [InlineData("parameterValue", "Step 'variants': the workflow has no parameter for $params.other")]
        [InlineData("parameters", "Step 'variants': the parameters are not a JSON object")]
        [InlineData("batch", "Step 'simulate': the batch size")]
        [InlineData("id", "Step 'variants': the id is used twice")]
        [InlineData("bothLimits", "Step 'simulate': exactly one of the two failure limits")]
        [InlineData("noLimit", "Step 'simulate': exactly one of the two failure limits")]
        [InlineData("limitRange", "Step 'simulate': the failure limit is out of range")]
        [InlineData("limitStep", "Step 'compare': a failure limit needs a step with a map")]
        public void NodeWorkflowErrors_Broken(string change, string message)
        {
            NodeWorkflowInput nodeWorkflowInput_Model = new("model", "$params.model");
            NodeWorkflowInput nodeWorkflowInput_Item = new("model", "$item");
            NodeWorkflowInput nodeWorkflowInput_Weather = new("weather", "$params.weather");
            NodeWorkflowMap nodeWorkflowMap = new("variants.models", 1);

            NodeWorkflowStep simulate(string package = "simulate", string version = "1.0.0", NodeWorkflowMap? map = null, params NodeWorkflowInput[] inputs) => new("simulate", package, version, inputs.Length == 0 ? [nodeWorkflowInput_Item, nodeWorkflowInput_Weather] : inputs, null, map ?? nodeWorkflowMap, false);
            NodeWorkflowStep compare(string binding) => new("compare", "compare", "1.0.0", [new NodeWorkflowInput("results", binding)], null, null, false);
            NodeWorkflowStep variants(string? parametersJson, params NodeWorkflowInput[] inputs) => new("variants", "variants", "1.0.0", inputs.Length == 0 ? [nodeWorkflowInput_Model] : inputs, parametersJson, null, false);

            List<PackageManifest> packageManifests = Manifests();
            NodeWorkflow nodeWorkflow = change switch
            {
                "package" => Workflow(simulate(package: "other")),
                "version" => Workflow(simulate(version: "1.0.1")),
                "collection" => Workflow(simulate(map: new NodeWorkflowMap("variants.first", 1))),
                "all" => Workflow(simulate(map: new NodeWorkflowMap("variants.models[*]", 1))),
                "several" => Workflow(simulate(map: new NodeWorkflowMap("variants.models", 2))),
                "batch" => Workflow(simulate(map: new NodeWorkflowMap("variants.models", 0))),
                "unbound" => Workflow(simulate(inputs: nodeWorkflowInput_Item)),
                "single" => Workflow(compare("simulate.result")),
                "item" => Workflow(compare("$item")),
                "unreadable" => Workflow(compare("simulate")),
                "unknownStep" => Workflow(compare("other.result")),
                "unknownOutput" => Workflow(compare("simulate.other[*]")),
                "unknownInput" => Workflow(variants(null, nodeWorkflowInput_Model, new NodeWorkflowInput("other", "$params.model"))),
                "twice" => Workflow(variants(null, nodeWorkflowInput_Model, nodeWorkflowInput_Model)),
                "parameter" => Workflow(variants(null, new NodeWorkflowInput("model", "$params.other"))),
                "parameterValue" => Workflow(variants("""{"a":[{"b":"$params.other"}]}""")),
                "parameters" => Workflow(variants("[]")),
                "id" => new NodeWorkflow("a", "1.0.0", workflowParametersJson, [.. Workflow().Steps!, variants(null)], null),
                "bothLimits" => Workflow(null, new NodeWorkflowFailurePolicy("simulate", 5, 10)),
                "noLimit" => Workflow(null, new NodeWorkflowFailurePolicy("simulate", null, null)),
                "limitRange" => Workflow(null, new NodeWorkflowFailurePolicy("simulate", null, 0)),
                "limitStep" => Workflow(null, new NodeWorkflowFailurePolicy("compare", 1, null)),
                _ => Workflow(),
            };

            if (change == "type")
            {
                packageManifests[2] = Manifest_Step("compare", [Port("results", PackagePortCount.Many, "A.Other")], []);
            }

            if (change == "kind")
            {
                // A parameter is checked when the workflow starts, so the kind is broken on a bound output instead.
                nodeWorkflow = Workflow(simulate(inputs: [nodeWorkflowInput_Item, new NodeWorkflowInput("weather", "variants.first")]));
                message = "Step 'simulate': the binding 'variants.first' does not fit the input 'weather'. One is for objects and the other for files";
            }

            string error = Assert.Single(nodeWorkflow.NodeWorkflowErrors(packageManifests));
            Assert.StartsWith(message, error);
        }

        /// <summary>
        /// Verifies that a circle is found, also through the collection of a map, and that a step behind it is named too.
        /// </summary>
        [Fact]
        public void NodeWorkflowErrors_Circle()
        {
            List<PackageManifest> packageManifests = [Manifest_Step("pass", [Port("model", PackagePortCount.One, "A.Model")], [Port("model", PackagePortCount.One, "A.Model")])];
            NodeWorkflowStep step(string id, string binding) => new(id, "pass", "1.0.0", [new NodeWorkflowInput("model", binding)], null, null, false);

            Assert.Equal([], new NodeWorkflow("a", "1", workflowParametersJson, [step("a", "$params.model"), step("b", "a.model"), step("c", "b.model")], null).NodeWorkflowErrors(packageManifests));

            List<string> errors = new NodeWorkflow("a", "1", workflowParametersJson, [step("a", "$params.model"), step("b", "c.model"), step("c", "b.model"), step("d", "c.model")], null).NodeWorkflowErrors(packageManifests);
            Assert.Equal(["Step 'b'", "Step 'c'", "Step 'd'"], errors.Select(x => x[..8]));
            Assert.All(errors, x => Assert.Contains("waits for itself", x));

            Assert.Contains("waits for itself", Assert.Single(new NodeWorkflow("a", "1", workflowParametersJson, [step("a", "a.model")], null).NodeWorkflowErrors(packageManifests)));
        }

        /// <summary>
        /// Verifies that only an input may allow every type, as that of the server step for results does: an output without types fits no list.
        /// </summary>
        [Fact]
        public void PortRejectionMessage_AnyType()
        {
            PackagePort packagePort = Port("result", PackagePortCount.One, "A.Result");
            PackagePort packagePort_Any = new("result", NodeArtifactKind.Object, PackagePortCount.Many, null, null);

            Assert.Null(packagePort.PortRejectionMessage(packagePort_Any));
            Assert.NotNull(packagePort_Any.PortRejectionMessage(packagePort));
            Assert.NotNull(packagePort.PortRejectionMessage(null));

            // No package may declare such a port itself.
            Assert.NotNull(packagePort_Any.PortRejectionMessage());
        }

        /// <summary>
        /// Verifies that a workflow that is missing or empty is refused instead of passing unchecked.
        /// </summary>
        [Fact]
        public void NodeWorkflowErrors_Missing()
        {
            Assert.Single(((NodeWorkflow?)null).NodeWorkflowErrors(Manifests()));
            Assert.Single(new NodeWorkflow("a", "1", null, [], null).NodeWorkflowErrors(Manifests()));
            Assert.Equal(3, Workflow().NodeWorkflowErrors(null).Count);
        }

        /// <summary>
        /// Verifies the failure limits of D101: a share is rounded down but allows at least one element, and a policy that sets both limits allows none.
        /// </summary>
        /// <param name="maxFailed">The number that may fail.</param>
        /// <param name="maxFailedPercent">The share that may fail.</param>
        /// <param name="elementCount">The number of elements.</param>
        /// <param name="expected">The expected number.</param>
        [Theory]
        [InlineData(null, 10, 118, 11)]
        [InlineData(null, 10, 3, 1)]
        [InlineData(null, 100, 1000000, 1000000)]
        [InlineData(null, 0, 100, 0)]
        [InlineData(null, 10, 0, 0)]
        [InlineData(5, null, 118, 5)]
        [InlineData(5, null, 3, 3)]
        [InlineData(0, null, 118, 0)]
        [InlineData(5, 10, 118, 0)]
        [InlineData(null, null, 118, 0)]
        public void MaxFailedCount_Limits(int? maxFailed, int? maxFailedPercent, int elementCount, int expected)
        {
            Assert.Equal(expected, new NodeWorkflowFailurePolicy("simulate", maxFailed, maxFailedPercent).MaxFailedCount(elementCount));
            Assert.Equal(0, ((NodeWorkflowFailurePolicy?)null).MaxFailedCount(elementCount));
        }

        /// <summary>
        /// Verifies the number of jobs of a mapped step around a full batch.
        /// </summary>
        /// <param name="elementCount">The number of elements.</param>
        /// <param name="batchSize">The size of a batch.</param>
        /// <param name="expected">The expected number.</param>
        [Theory]
        [InlineData(0, 1, 0)]
        [InlineData(2000, null, 2000)]
        [InlineData(2000, 10, 200)]
        [InlineData(2001, 10, 201)]
        [InlineData(int.MaxValue, 2, 1073741824)]
        [InlineData(10, 0, null)]
        [InlineData(-1, 1, null)]
        public void NodeJobCount_Batches(int elementCount, int? batchSize, int? expected)
        {
            Assert.Equal(expected, Query.NodeJobCount(elementCount, batchSize));
        }

        /// <summary>
        /// Verifies that the memo key ignores how the parameters are written and which culture is set, and changes with everything a result depends on.
        /// </summary>
        [Fact]
        public void NodeMemoKey_Parts()
        {
            Dictionary<string, IReadOnlyList<string>> inputs = new() { ["model"] = ["aa", "bb"], ["weather"] = ["cc"] };
            string? key = Query.NodeMemoKey("p", ["t1", "t2"], """{"a":0.5,"b":[1,{"c":"x"}]}""", inputs);

            Assert.Matches("^[0-9a-f]{64}$", key);

            CultureInfo cultureInfo = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("pl-PL");
                Assert.Equal(key, Query.NodeMemoKey("p", ["t2", "t1"], """{ "b" : [1, {"c":"x"}], "a" : 0.5 }""", new Dictionary<string, IReadOnlyList<string>> { ["weather"] = ["cc"], ["model"] = ["aa", "bb"] }));
            }
            finally
            {
                CultureInfo.CurrentCulture = cultureInfo;
            }

            string?[] keys =
            [
                key,
                Query.NodeMemoKey("q", ["t1", "t2"], """{"a":0.5,"b":[1,{"c":"x"}]}""", inputs),
                Query.NodeMemoKey("p", ["t1"], """{"a":0.5,"b":[1,{"c":"x"}]}""", inputs),
                Query.NodeMemoKey("p", ["t1", "t2"], """{"a":0.6,"b":[1,{"c":"x"}]}""", inputs),
                Query.NodeMemoKey("p", ["t1", "t2"], """{"a":"0.5","b":[1,{"c":"x"}]}""", inputs),
                Query.NodeMemoKey("p", ["t1", "t2"], """{"a":"n0.5","b":[1,{"c":"x"}]}""", inputs),
                Query.NodeMemoKey("p", ["t1", "t2"], """{"a":0.5,"b":[1,{"c":"x","d":null}]}""", inputs),
                Query.NodeMemoKey("p", ["t1", "t2"], """{"a":0.5,"b":[1,{"c":"x","d":"null"}]}""", inputs),
                Query.NodeMemoKey("p", ["t1", "t2"], """{"a":0.5,"b":[1,{"c":"x"}]}""", new Dictionary<string, IReadOnlyList<string>> { ["model"] = ["bb", "aa"], ["weather"] = ["cc"] }),
                Query.NodeMemoKey("p", ["t1", "t2"], """{"a":0.5,"b":[1,{"c":"x"}]}""", new Dictionary<string, IReadOnlyList<string>> { ["model"] = ["aa"], ["weather"] = ["bb", "cc"] }),
                Query.NodeMemoKey("p", null, null, null),
            ];

            Assert.All(keys, x => Assert.NotNull(x));
            Assert.Equal(keys.Length, keys.Distinct().Count());

            Assert.Null(Query.NodeMemoKey(null, null, "{}", null));
            Assert.Null(Query.NodeMemoKey("p", null, "{", null));
            Assert.Null(Query.NodeMemoKey("p", null, """{"a":1,"a":2}""", null));
        }

        /// <summary>
        /// Verifies that the ports and tools of a manifest are checked, that a package without them keeps its signed bytes, and that only a step may have them.
        /// </summary>
        [Fact]
        public void RejectionMessage_Ports()
        {
            PackagePort packagePort = Port("model", PackagePortCount.One, "A.Model");
            PackagePort packagePort_File = new("weather", NodeArtifactKind.File, PackagePortCount.One, null, ["text/csv"]);

            Assert.Null(Manifest_Step("a", [packagePort, packagePort_File], [packagePort], "energyplus@26.2").RejectionMessage());
            Assert.Contains("same name", Manifest_Step("a", [packagePort, packagePort], []).RejectionMessage());
            Assert.Contains("name@version", Manifest_Step("a", [], [], "energyplus").RejectionMessage());
            Assert.Contains("name of an input", Manifest_Step("a", [Port("Model", PackagePortCount.One, "A.Model")], []).RejectionMessage());
            Assert.Contains("count", Manifest_Step("a", [], [Port("model", PackagePortCount.Undefined, "A.Model")]).RejectionMessage());
            Assert.Contains("kind", Manifest_Step("a", [], [new PackagePort("model", NodeArtifactKind.Undefined, PackagePortCount.One, null, null)]).RejectionMessage());
            Assert.Contains("for objects", Manifest_Step("a", [Port("model", PackagePortCount.One)], []).RejectionMessage());
            Assert.Contains("for files", Manifest_Step("a", [new PackagePort("weather", NodeArtifactKind.File, PackagePortCount.One, ["A.Model"], ["text/csv"])], []).RejectionMessage());

            Assert.DoesNotContain("\"Inputs\"", System.Text.Encoding.UTF8.GetString(Manifest().ToSystem_Bytes()!));
            Assert.Contains("Only a step", Manifest("Kind=2", "Tools=[\"energyplus@26.2\"]").RejectionMessage());
        }

        /// <summary>
        /// Verifies the type list of a manifest: a package without one keeps its signed bytes, only a step may have one, and it holds plain full names, each once.
        /// </summary>
        [Fact]
        public void RejectionMessage_TypeNames()
        {
            Assert.DoesNotContain("\"TypeNames\"", System.Text.Encoding.UTF8.GetString(Manifest().ToSystem_Bytes()!));
            Assert.Null(Manifest("TypeNames=[\"A.B\",\"A.C`1\",\"System.Double\"]").RejectionMessage());
            Assert.Null(Manifest("TypeNames=[]").RejectionMessage());
            Assert.Contains("Only a step", Manifest("Kind=2", "TypeNames=[\"A.B\"]").RejectionMessage());

            foreach (string json in new[] { "[\"A.B\",\"A.B\"]", "[\"\"]", "[\"A.B,A\"]", "[\"A.C`1[[A.B,A]]\"]", "[\" A.B\"]", "[null]" })
            {
                Assert.Contains("type name", Manifest("TypeNames=" + json).RejectionMessage());
            }
        }

        // The example of 18 §5.1. A given step replaces the one with its id.
        private static NodeWorkflow Workflow(NodeWorkflowStep? nodeWorkflowStep = null, NodeWorkflowFailurePolicy? nodeWorkflowFailurePolicy = null)
        {
            List<NodeWorkflowStep> nodeWorkflowSteps =
            [
                new NodeWorkflowStep("variants", "variants", "1.0.0", [new NodeWorkflowInput("model", "$params.model")], """{"count":"$params.count"}""", null, false),
                new NodeWorkflowStep("simulate", "simulate", "1.0.0", [new NodeWorkflowInput("model", "$item"), new NodeWorkflowInput("weather", "$params.weather")], null, new NodeWorkflowMap("variants.models", 1), false),
                new NodeWorkflowStep("compare", "compare", "1.0.0", [new NodeWorkflowInput("results", "simulate.result[*]")], null, null, false),
            ];

            return new NodeWorkflow("energyplus.variants", "1.0.0", workflowParametersJson, nodeWorkflowSteps.Select(x => x.Id == nodeWorkflowStep?.Id ? nodeWorkflowStep! : x), [nodeWorkflowFailurePolicy ?? new NodeWorkflowFailurePolicy("simulate", 5, null)]);
        }

        private static List<PackageManifest> Manifests()
        {
            return
            [
                Manifest_Step("variants", [Port("model", PackagePortCount.One, "A.Model")], [Port("models", PackagePortCount.Many, "A.Model"), Port("first", PackagePortCount.One, "A.Model")]),
                Manifest_Step("simulate", [Port("model", PackagePortCount.One, "A.Model"), new PackagePort("weather", NodeArtifactKind.File, PackagePortCount.One, null, ["text/csv"])], [Port("result", PackagePortCount.One, "A.Result")]),
                Manifest_Step("compare", [Port("results", PackagePortCount.Many, "A.Result", "A.Other")], [Port("table", PackagePortCount.One, "A.Table")]),
            ];
        }

        private static PackagePort Port(string name, PackagePortCount packagePortCount, params string[] types)
        {
            return new PackagePort(name, NodeArtifactKind.Object, packagePortCount, types, null);
        }

        private static PackageManifest Manifest_Step(string name, PackagePort[] packagePorts_Input, PackagePort[] packagePorts_Output, params string[] tools)
        {
            PackageManifest packageManifest = Manifest();

            return new PackageManifest(
                name,
                packageManifest.Version,
                packageManifest.Trust,
                packageManifest.Kind,
                packageManifest.RuntimeApi,
                packageManifest.TargetFramework,
                packageManifest.Frameworks,
                packageManifest.EntryPoint,
                packageManifest.Capabilities,
                packageManifest.Sandbox,
                packageManifest.ParametersJson,
                packageManifest.Files,
                packageManifest.Execution,
                packageManifest.Requirements,
                packageManifest.Resources,
                packageManifest.Limits,
                null,
                packagePorts_Input,
                packagePorts_Output,
                tools);
        }
    }
}

using DiGi.Core.Classes;
using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace DiGi.Node.UI.xUnit
{
    /// <summary>
    /// An object the facts of the steps write and read. Each time one is made, a line goes to the file the environment names, so a fact can prove that none was.
    /// </summary>
    public class NodeSandboxObject : SerializableObject
    {
        /// <summary>
        /// The name of the environment variable with the path of the file.
        /// </summary>
        public const string Variable = "DIGI_FACT_MADE";

        [JsonInclude, JsonPropertyName(nameof(Inner))]
        private readonly SerializableObject? inner;

        [JsonInclude, JsonPropertyName(nameof(Number))]
        private readonly double number;

        /// <summary>
        /// Initializes a new instance of the <see cref="NodeSandboxObject"/> class.
        /// </summary>
        /// <param name="number">A number.</param>
        /// <param name="inner">An object inside, or null.</param>
        public NodeSandboxObject(double number, SerializableObject? inner = null)
            : base()
        {
            this.number = number;
            this.inner = inner;
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="NodeSandboxObject"/> class from another one.
        /// </summary>
        /// <param name="nodeSandboxObject">The source.</param>
        public NodeSandboxObject(NodeSandboxObject? nodeSandboxObject)
            : base(nodeSandboxObject)
        {
            if (nodeSandboxObject is not null)
            {
                number = nodeSandboxObject.number;
                inner = Core.Query.Clone(nodeSandboxObject.inner);
            }
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="NodeSandboxObject"/> class from JSON.
        /// </summary>
        /// <param name="jsonObject">The source.</param>
        public NodeSandboxObject(JsonObject? jsonObject)
            : base(jsonObject)
        {
            if (Environment.GetEnvironmentVariable(Variable) is string path)
            {
                File.AppendAllText(path, "made\n");
            }

            if (number < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(jsonObject), "The number is negative");
            }
        }

        /// <summary>
        /// Gets the object inside.
        /// </summary>
        [JsonIgnore]
        public SerializableObject? Inner => inner;

        /// <summary>
        /// Gets the number.
        /// </summary>
        [JsonIgnore]
        public double Number => number;
    }
}

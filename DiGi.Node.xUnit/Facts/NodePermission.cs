using DiGi.Node.Classes;
using DiGi.Node.Enums;
using System;
using System.Collections.Generic;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        private static readonly Guid nodeId_Studio = Guid.Parse("11111111-1111-1111-1111-111111111111");
        private static readonly Guid nodeId_Laptop = Guid.Parse("22222222-2222-2222-2222-222222222222");

        private static NodePermissionRule Rule(NodePermission nodePermission, string? packageName = "solar", Guid? nodeId = null, PackageTrust packageTrust = PackageTrust.System, NodePermissionAction nodePermissionAction = NodePermissionAction.RunOnOwnMachines)
        {
            return new NodePermissionRule(nodePermissionAction, packageName, packageName is null ? PackageTrust.Undefined : packageTrust, nodeId, nodePermission, null, null, null);
        }

        private static NodePermission Answer(NodePermissionSettings? nodePermissionSettings, string? packageName = "solar", PackageTrust packageTrust = PackageTrust.System, params Guid[] nodeIds)
        {
            return nodePermissionSettings.NodePermissionResult(NodePermissionAction.RunOnOwnMachines, packageName, packageTrust, nodeIds).Permission;
        }

        /// <summary>
        /// Verifies the one rules function (19 §4): deny before ask before allow whatever the order, the mode without a match, deny for settings that cannot be read, a machine rule over "any of my machines", and a rule for a signed script that does not cover an unsigned one of the same name.
        /// </summary>
        [Fact]
        public void NodePermissionResult_Cases()
        {
            NodePermissionSettings askMe = new(NodePermissionMode.AskMe, null, null, null);
            Assert.Equal(NodePermission.Ask, Answer(askMe));
            Assert.Equal(NodePermission.Allow, Answer(new NodePermissionSettings(NodePermissionMode.AutomaticOwnMachines, null, null, null)));
            Assert.Equal(NodePermission.Deny, Answer(new NodePermissionSettings(NodePermissionMode.ReadOnly, null, [Rule(NodePermission.Allow)], null)));
            Assert.Equal(NodePermission.Deny, Answer(null));
            Assert.Equal(NodePermission.Deny, Answer(new NodePermissionSettings((NodePermissionMode)99, null, [Rule(NodePermission.Allow)], null)));

            foreach (NodePermissionRule[] nodePermissionRules in new NodePermissionRule[][] { [Rule(NodePermission.Allow), Rule(NodePermission.Deny), Rule(NodePermission.Ask)], [Rule(NodePermission.Deny), Rule(NodePermission.Allow)] })
            {
                Assert.Equal(NodePermission.Deny, Answer(new NodePermissionSettings(NodePermissionMode.AskMe, null, nodePermissionRules, null)));
            }

            Assert.Equal(NodePermission.Ask, Answer(new NodePermissionSettings(NodePermissionMode.AskMe, null, [Rule(NodePermission.Allow), Rule(NodePermission.Ask)], null)));
            Assert.Equal(NodePermission.Allow, Answer(new NodePermissionSettings(NodePermissionMode.AskMe, null, [Rule(NodePermission.Allow)], null)));
            Assert.Equal(NodePermission.Ask, Answer(new NodePermissionSettings(NodePermissionMode.AskMe, null, [Rule(NodePermission.Allow)], null), "other"));

            // "Any of my machines": every machine the job could go to has to be allowed.
            NodePermissionSettings settings_OneDenied = new(NodePermissionMode.AutomaticOwnMachines, null, [Rule(NodePermission.Deny, null, nodeId_Laptop)], null);
            Assert.Equal(NodePermission.Allow, Answer(settings_OneDenied, nodeIds: [nodeId_Studio]));
            Assert.Equal(NodePermission.Deny, Answer(settings_OneDenied, nodeIds: [nodeId_Studio, nodeId_Laptop]));

            NodePermissionSettings settings_OneAllowed = new(NodePermissionMode.AskMe, null, [Rule(NodePermission.Allow, "solar", nodeId_Studio)], null);
            Assert.Equal(NodePermission.Allow, Answer(settings_OneAllowed, nodeIds: [nodeId_Studio]));
            Assert.Equal(NodePermission.Ask, Answer(settings_OneAllowed, nodeIds: [nodeId_Studio, nodeId_Laptop]));

            // A script nobody signed is also judged as such, and no rule for the signed one covers it.
            Assert.Equal(NodePermission.Deny, Answer(new NodePermissionSettings(NodePermissionMode.AskMe, null, [Rule(NodePermission.Allow)], null), packageTrust: PackageTrust.User));
            NodePermissionSettings settings_Unsigned = new(NodePermissionMode.Custom, [new NodePermissionChoice(NodePermissionAction.RunUnsignedScript, NodePermission.Ask), new NodePermissionChoice(NodePermissionAction.RunOnOwnMachines, NodePermission.Ask)], [Rule(NodePermission.Allow)], null);
            Assert.Equal(NodePermission.Ask, Answer(settings_Unsigned, packageTrust: PackageTrust.User));
        }

        /// <summary>
        /// Verifies that settings which would allow shared data or unsigned scripts without asking, or a limit above the account's, are refused.
        /// </summary>
        [Fact]
        public void NodePermissionSettingsError_Cases()
        {
            static string? Error(NodePermissionSettings nodePermissionSettings)
            {
                return nodePermissionSettings.NodePermissionSettingsError(20, 100, 5);
            }

            Assert.Null(Error(new NodePermissionSettings(NodePermissionMode.AskMe, null, null, new NodePermissionLimits(20, 100, 5))));
            Assert.NotNull(Error(new NodePermissionSettings(NodePermissionMode.Custom, [new NodePermissionChoice(NodePermissionAction.ChangeSharedData, NodePermission.Allow)], null, null)));
            Assert.NotNull(Error(new NodePermissionSettings(NodePermissionMode.Custom, [new NodePermissionChoice(NodePermissionAction.RunUnsignedScript, NodePermission.Allow)], null, null)));
            Assert.NotNull(Error(new NodePermissionSettings(NodePermissionMode.AskMe, null, [Rule(NodePermission.Allow, "solar", nodePermissionAction: NodePermissionAction.RunUnsignedScript)], null)));
            Assert.NotNull(Error(new NodePermissionSettings(NodePermissionMode.AskMe, null, null, new NodePermissionLimits(21, null, null))));
            Assert.NotNull(Error(new NodePermissionSettings(NodePermissionMode.AskMe, null, null, new NodePermissionLimits(null, 0, null))));
            Assert.NotNull(Error(new NodePermissionSettings(NodePermissionMode.Undefined, null, null, null)));

            List<NodePermissionRule> nodePermissionRules = [];
            for (int i = 0; i <= Constants.Limit.AiRules; i++)
            {
                nodePermissionRules.Add(Rule(NodePermission.Deny, $"script{i}"));
            }

            Assert.NotNull(Error(new NodePermissionSettings(NodePermissionMode.AskMe, null, nodePermissionRules, null)));
        }

        /// <summary>
        /// Verifies which changes allow more, so they need a fresh session: a new Allow, a mode with more rights, a removed stricter rule and a higher limit.
        /// </summary>
        [Fact]
        public void IsNodePermissionLoosened_Cases()
        {
            NodePermissionSettings askMe = new(NodePermissionMode.AskMe, null, null, null);
            NodePermissionSettings automatic = new(NodePermissionMode.AutomaticOwnMachines, null, null, null);
            NodePermissionSettings readOnly = new(NodePermissionMode.ReadOnly, null, null, null);
            NodePermissionSettings denied = new(NodePermissionMode.AskMe, null, [Rule(NodePermission.Deny)], null);
            NodePermissionSettings allowed = new(NodePermissionMode.AskMe, null, [Rule(NodePermission.Allow)], null);

            Assert.True(askMe.IsNodePermissionLoosened(automatic));
            Assert.True(askMe.IsNodePermissionLoosened(allowed));
            Assert.True(denied.IsNodePermissionLoosened(askMe));
            Assert.True(readOnly.IsNodePermissionLoosened(askMe));
            Assert.True(askMe.IsNodePermissionLoosened(new NodePermissionSettings(NodePermissionMode.AskMe, null, null, new NodePermissionLimits(null, 21, null))));

            Assert.False(automatic.IsNodePermissionLoosened(askMe));
            Assert.False(askMe.IsNodePermissionLoosened(denied));
            Assert.False(allowed.IsNodePermissionLoosened(askMe));
            Assert.False(askMe.IsNodePermissionLoosened(askMe));
            Assert.False(askMe.IsNodePermissionLoosened(new NodePermissionSettings(NodePermissionMode.AskMe, null, null, new NodePermissionLimits(1, 1, 1))));
        }
    }
}

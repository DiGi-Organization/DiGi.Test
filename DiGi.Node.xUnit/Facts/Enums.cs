using DiGi.Node.Enums;
using DiGi.Node.Runtime.Enums;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies the name and the number of every enum value: they are stored in the database and sent between versions, so a changed number is a broken contract.
        /// </summary>
        /// <param name="type">The enum.</param>
        /// <param name="expected">The names in the order of their values, separated by spaces, with the number where it does not follow the last one.</param>
        [Theory]
        [InlineData(typeof(NodeStatus), "Undefined Removed Pending UpdateRequired WindowsTooOld SandboxCheckFailed CheckingConnection UnavailableJobWaiting Unavailable Paused BusyConnectionDelayed Busy Available")]
        [InlineData(typeof(NodeState), "Undefined Idle Busy Paused Updating")]
        [InlineData(typeof(NodeBusyReason), "Undefined BudgetFull OtherWindowsUser LowMemory UserActive OnBattery")]
        [InlineData(typeof(NodeJobStatus), "Undefined Queued Claimed Running CancelRequested Interrupted AwaitingApproval Succeeded=10 Failed Canceled Expired")]
        [InlineData(typeof(NodeJobReason), "Undefined User NodeOwner AccessRevoked NodeDeleted LeaseExpired Shutdown Sleep NodeExit Update CompletedElsewhere Timeout Crash PackageRejected LowMemory UserActive HandedBack ApprovalDenied ApprovalExpired AiPaused AccountDeleted PackageDisabled AtMachine GpuUnavailable OutputMismatch OutputLimitExceeded QuotaExceeded StoppedByOperator OnBattery NeverStarted MemoryLimit=30 FanOutLimitExceeded DeadlineExceeded StepFailed EmptyCollection ArtifactMissing ParametersRefused ResultMismatch WeatherNotShareable")]
        [InlineData(typeof(NodeJobTarget), "Undefined Node OwnNodes AnyAccessibleNode")]
        [InlineData(typeof(NodeAccessRole), "Undefined Owner Member")]
        [InlineData(typeof(NodeKeyKind), "Undefined Software Tpm")]
        [InlineData(typeof(NodeFit), "Undefined Fits BelowRecommended DoesNotFit")]
        [InlineData(typeof(NodeLoadLevel), "Undefined Low Elevated High")]
        [InlineData(typeof(NodeSandboxMode), "Undefined AppContainer Lpac")]
        [InlineData(typeof(NodeSettingSource), "Undefined Platform Account User")]
        [InlineData(typeof(NodeSignatureAlgorithm), "Undefined EcdsaP256Sha256")]
        [InlineData(typeof(PackageTrust), "Undefined System User")]
        [InlineData(typeof(PackageKind), "Undefined Step Task Library Tool")]
        [InlineData(typeof(PackageMapScale), "Undefined Sequential Diverging")]
        [InlineData(typeof(NodeMapCheck), "Undefined NotChecked Accepted Rejected")]
        [InlineData(typeof(PackagePortCount), "Undefined One Many")]
        [InlineData(typeof(NodeArtifactKind), "Undefined Object File")]
        [InlineData(typeof(NodeArtifactRole), "Undefined Input Intermediate Output")]
        [InlineData(typeof(NodeStorageState), "Undefined Available Limited Full")]
        [InlineData(typeof(NodeWorkflowStatus), "Undefined Running=3 AwaitingApproval=6 Succeeded=10 Failed Canceled")]
        [InlineData(typeof(NodeWorkflowStepStatus), "Undefined Waiting Running=3 Succeeded=10 Failed Canceled")]
        [InlineData(typeof(NodeWorkflowBindingKind), "Undefined Parameter Item StepOutput AllStepOutputs")]
        [InlineData(typeof(ScriptLanguage), "Undefined CSharp")]
        [InlineData(typeof(NodeLogLevel), "Undefined Debug Information Warning Error")]
        [InlineData(typeof(NodeEventType), "Undefined NodePaired NodeRemoved JobCreated JobStarted JobInterrupted JobResumed JobMoved JobHandedBack JobSucceeded JobFailed JobCanceled JobExpired JobFinishedLate JobResultUnused JobDeletionUpcoming SettingChanged RetentionShortened NodeReplaced PairingFromNewCountry NodeRenamed NodeOfflineWithJob NodeOffline NodeReturned NodeUnusedSoon NodeUnused NodeKeyDowngraded NodeSessionFailures NodeKeyRenewed NodeUpdateAvailable NodeUpdateRequired NodeUpdated NodeSandboxFailed NodeSpecificationChanged NodeKeyListStale JobCannotStart JobWaitingLong PairingLocked AccountDisconnected OperatorAlarm WorkflowStarted WorkflowSucceeded WorkflowFailed WorkflowCanceled WorkflowStuck NodeDisputeCleared NodeResultsDisputed ResultsKeptPrivate ApprovalRequested CancelRequested PermissionsLoosened AccessTokenCreated")]
        [InlineData(typeof(NodeEventSeverity), "Undefined Info Notice Warning Decision Security")]
        [InlineData(typeof(NodeEventActor), "Undefined User Assistant AccessToken NodeOwner Member Node System Operator")]
        [InlineData(typeof(NodeJobCreator), "Undefined User Assistant AccessToken")]
        [InlineData(typeof(NodePermission), "Undefined Deny Ask Allow")]
        [InlineData(typeof(NodePermissionSubject), "Undefined Assistant AccessToken")]
        [InlineData(typeof(NodePermissionMode), "Undefined ReadOnly AskMe AutomaticOwnMachines Custom")]
        [InlineData(typeof(NodePermissionAction), "Undefined Read RunOnOwnMachines RunOnSharedMachines CancelOwnJob CancelOtherJob ChangeSharedData RunUnsignedScript")]
        [InlineData(typeof(NodePackageCreator), "Undefined Pipeline User Assistant")]
        [InlineData(typeof(NodeEventCategory), "Undefined Security Decisions Jobs Interruptions Machines Sharing Info Operator")]
        [InlineData(typeof(NodeNotificationChannel), "Undefined Bell Tray Email")]
        [InlineData(typeof(NodeRunSetupChange), "Undefined NewVersion Parameters Machine InputFile SharedData Unavailable")]
        public void Enums_Pinned(Type type, string expected)
        {
            List<string> expected_Temp = [];
            int value = -1;
            foreach (string text in expected.Split(' '))
            {
                string[] parts = text.Split('=');
                value = parts.Length == 2 ? int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : value + 1;
                expected_Temp.Add($"{parts[0]}={value}");
            }

            Assert.Equal(expected_Temp, Enum.GetValues(type).Cast<object>().Select(x => $"{x}={(int)x}"));
        }

        /// <summary>
        /// Verifies that a status of a workflow and of a step has the number of the same status of a job, so one condition finds the ended ones in all three tables.
        /// </summary>
        [Fact]
        public void Enums_WorkflowStatus_NumberedLikeJobStatus()
        {
            Dictionary<string, int> values = Enum.GetValues<NodeJobStatus>().ToDictionary(x => x.ToString(), x => (int)x);

            Assert.All(Enum.GetValues<NodeWorkflowStatus>(), x => Assert.Equal(values[x.ToString()], (int)x));
            Assert.All(Enum.GetValues<NodeWorkflowStepStatus>().Where(x => x != NodeWorkflowStepStatus.Waiting), x => Assert.Equal(values[x.ToString()], (int)x));
        }

        /// <summary>
        /// Verifies that every enum of both assemblies is pinned by <see cref="Enums_Pinned"/>.
        /// </summary>
        [Fact]
        public void Enums_AllPinned()
        {
            HashSet<Type> types = [.. typeof(Facts).GetMethod(nameof(Enums_Pinned))!.GetCustomAttributesData().Where(x => x.AttributeType == typeof(InlineDataAttribute)).Select(x => (Type)((IReadOnlyCollection<System.Reflection.CustomAttributeTypedArgument>)x.ConstructorArguments[0].Value!).First().Value!)];

            Assert.Equal([], typeof(NodeStatus).Assembly.GetTypes().Concat(typeof(NodeLogLevel).Assembly.GetTypes()).Where(x => x.IsEnum && !types.Contains(x)).Select(x => x.Name));
        }
    }
}

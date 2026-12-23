using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Constants;
using DiGi.Node.UI.Windows;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// An uninstall in its order: the start with Windows goes first, the server is told while the node key still exists, then the keys, also the one of an unfinished pairing, and every file go. The values of other programs stay.
        /// </summary>
        [Fact]
        public void NodeUninstall_SilentRemovesEverythingInOrder()
        {
            using UninstallPlace uninstallPlace = new();
            bool isRunValueGone = false;
            bool isKeyThere = false;
            StubNodeHandler stubNodeHandler = new((httpRequestMessage, route) =>
            {
                if (route == "node/session/challenge")
                {
                    return JsonAnswer(200, new NodeSessionChallengeResult("challenge", 60));
                }

                isRunValueGone = !uninstallPlace.HasRunValue(RegistryName.RunValue);
                isKeyThere = uninstallPlace.KeyStore.Names.Contains("node.key");
                return JsonAnswer(200, new NodeIdResult(uninstallPlace.NodeId));
            });

            Assert.True(uninstallPlace.Flow(ClientOf(stubNodeHandler)).Run(null));

            Assert.Equal(["node/session/challenge", "node/nodes/self/remove"], stubNodeHandler.Routes);
            Assert.True(isRunValueGone);
            Assert.True(isKeyThere);
            Assert.Empty(uninstallPlace.KeyStore.Names);
            Assert.False(Directory.Exists(uninstallPlace.DirectoryPath));
            Assert.Equal((false, false), (uninstallPlace.HasRunValue(RegistryName.RunValue), uninstallPlace.HasApplicationUserModel(RegistryName.ApplicationUserModelId)));
            Assert.Equal((true, true), (uninstallPlace.HasRunValue("Another"), uninstallPlace.HasApplicationUserModel("Another")));

            // A second run finds nothing, tells nobody and is content.
            Assert.True(uninstallPlace.Flow(ClientOf(stubNodeHandler)).Run(null));
            Assert.Equal(2, stubNodeHandler.Routes.Count);
        }

        /// <summary>
        /// The question comes on the calling thread, after everything that has to go is gone, with the size of the downloads and at most 30 s to answer. Kept downloads are all that stays; without downloads nobody is asked.
        /// </summary>
        /// <param name="isKept">The answer.</param>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void NodeUninstall_AsksAboutTheDownloads(bool isKept)
        {
            using UninstallPlace uninstallPlace = new();
            StubNodeHandler stubNodeHandler = new((httpRequestMessage, route) => throw new HttpRequestException("No network."));
            List<(long Size, TimeSpan Timeout, int ThreadId, string Left)> questions = [];

            Assert.True(uninstallPlace.Flow(ClientOf(stubNodeHandler)).Run((size, timeSpan) =>
            {
                questions.Add((size, timeSpan, Environment.CurrentManagedThreadId, uninstallPlace.Left()));
                return isKept;
            }));

            (long size_Asked, TimeSpan timeSpan_Asked, int threadId, string left) = Assert.Single(questions);
            Assert.Equal((3500L, Environment.CurrentManagedThreadId, "files|packages|tools"), (size_Asked, threadId, left));
            Assert.InRange(timeSpan_Asked, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30));
            Assert.Empty(uninstallPlace.KeyStore.Names);
            Assert.Equal(isKept ? "files|packages|tools" : string.Empty, uninstallPlace.Left());
            Assert.Equal(isKept, Directory.Exists(uninstallPlace.DirectoryPath));

            // Without a download there is nothing to ask about.
            Assert.True(Modify.TryDeleteDirectory(uninstallPlace.DirectoryPath));
            Directory.CreateDirectory(Path.Combine(uninstallPlace.DirectoryPath, "files"));
            Assert.True(uninstallPlace.Flow(ClientOf(stubNodeHandler)).Run((_, _) => throw new InvalidOperationException("Nobody may be asked.")));
            Assert.False(Directory.Exists(uninstallPlace.DirectoryPath));
        }

        /// <summary>
        /// A server that does not answer holds the uninstall no longer than its limit, and this computer is cleared all the same. When no time is left for the question, the downloads go without it.
        /// </summary>
        [Fact]
        public void NodeUninstall_ServerThatDoesNotAnswer()
        {
            using UninstallPlace uninstallPlace = new();
            StubNodeHandler stubNodeHandler = new(async (httpRequestMessage, route, cancellationToken) =>
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
                throw new InvalidOperationException();
            });
            bool isAsked = false;

            Stopwatch stopwatch = Stopwatch.StartNew();
            Assert.True(uninstallPlace.Flow(ClientOf(stubNodeHandler), TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(300)).Run((_, _) => isAsked = true));

            Assert.InRange(stopwatch.Elapsed, TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(10));
            Assert.False(isAsked);
            Assert.Empty(uninstallPlace.KeyStore.Names);
            Assert.False(Directory.Exists(uninstallPlace.DirectoryPath));
            Assert.True(Timing.UninstallLimit <= TimeSpan.FromSeconds(45) && Timing.UninstallTell <= TimeSpan.FromSeconds(10) && Timing.UninstallQuestion == TimeSpan.FromSeconds(30));
        }

        /// <summary>
        /// A step that fails does not stop the others: with a file held by another program and a question that throws, the rest is still removed, and the answer says that something is left.
        /// </summary>
        [MediumFact]
        public void NodeUninstall_GoesOnAfterAFailure()
        {
            using UninstallPlace uninstallPlace = new();
            StubNodeHandler stubNodeHandler = new((httpRequestMessage, route) => throw new HttpRequestException("No network."));

            using (FileStream fileStream = new(Path.Combine(uninstallPlace.DirectoryPath, "logs", "log.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.False(uninstallPlace.Flow(ClientOf(stubNodeHandler)).Run((_, _) => throw new InvalidOperationException("No window.")));
            }

            Assert.Equal("logs", uninstallPlace.Left());
            Assert.Empty(uninstallPlace.KeyStore.Names);
            Assert.False(uninstallPlace.HasApplicationUserModel(RegistryName.ApplicationUserModelId));
        }

        /// <summary>
        /// An uninstall against the real routes: the server revokes the machine.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUninstall_RevokesOnTheServer()
        {
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);
            using UninstallPlace uninstallPlace = new();

            Guid nodeId = (await nodeServerFixture.PairAsync()).NodeId!.Value;
            NodeUninstallFlow nodeUninstallFlow = new(nodeServerFixture.KeyStore, nodeServerFixture.Client().Item1, nodeServerFixture.DirectoryPath) { RunSubKey = uninstallPlace.RunSubKey, ApplicationUserModelSubKey = uninstallPlace.ApplicationUserModelSubKey, SandboxProfilePrefix = uninstallPlace.ProfilePrefix };
            Assert.True(await Task.Run(() => nodeUninstallFlow.Run(null)));

            Assert.NotNull(await nodeServerFixture.ScalarAsync($"SELECT revoked_at FROM node.node WHERE id = '{nodeId}'"));
            Assert.Empty(nodeServerFixture.KeyStore.Names);
            Assert.False(Directory.Exists(nodeServerFixture.DirectoryPath));

            // The fixture deletes its folder itself.
            Directory.CreateDirectory(nodeServerFixture.DirectoryPath);
        }

        /// <summary>
        /// The question names the size, answers itself with "Remove" when nobody does, and keeps the downloads only after a click on "Keep".
        /// </summary>
        [MediumFact]
        public void UninstallWindow_AnswersItself()
        {
            RunSta(async () =>
            {
                UninstallWindow uninstallWindow = new(1288490189, TimeSpan.FromSeconds(1));
                TaskCompletionSource taskCompletionSource = new();
                uninstallWindow.Closed += (_, _) => taskCompletionSource.SetResult();
                Assert.Contains("1.2 GB", ((TextBlock)uninstallWindow.FindName("TextBlock_Question")).Text);
                Assert.Contains("in 1 s", ((TextBlock)uninstallWindow.FindName("TextBlock_Countdown")).Text);
                uninstallWindow.Show();
                await taskCompletionSource.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.False(uninstallWindow.IsKept);

                foreach (string name in new[] { "Button_Keep", "Button_Remove" })
                {
                    UninstallWindow uninstallWindow_Clicked = new(1, TimeSpan.FromSeconds(30));
                    uninstallWindow_Clicked.Show();
                    ((Button)uninstallWindow_Clicked.FindName(name)).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.False(uninstallWindow_Clicked.IsVisible);
                    Assert.Equal(name == "Button_Keep", uninstallWindow_Clicked.IsKept);
                }
            });
        }

        /// <summary>
        /// Verifies how a silent uninstall is told from the command line of the installer. An unknown one is not silent.
        /// </summary>
        /// <param name="commandLine">The command line.</param>
        /// <param name="expected">Whether it is silent.</param>
        [Theory]
        [InlineData("\"C:\\Users\\a b\\DiGi.Node\\Update.exe\" --uninstall --silent", true)]
        [InlineData("C:\\DiGi.Node\\Update.exe -s uninstall", true)]
        [InlineData("\"C:\\Users\\a b\\DiGi.Node\\Update.exe\" --uninstall", false)]
        [InlineData("\"C:\\my --silent folder\\Update.exe\" --uninstall", false)]
        [InlineData("Update.exe", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void IsUninstallSilent(string? commandLine, bool expected)
        {
            Assert.Equal(expected, Query.IsUninstallSilent(commandLine));
        }

        /// <summary>
        /// Verifies that Windows tells the command line of the program that started this one.
        /// </summary>
        [Fact]
        public void ParentCommandLine()
        {
            Assert.False(string.IsNullOrWhiteSpace(Query.ParentCommandLine()));
        }

        /// <summary>
        /// Verifies the size as the user reads it.
        /// </summary>
        /// <param name="bytes">The size in bytes.</param>
        /// <param name="expected">The text.</param>
        [Theory]
        [InlineData(1, "1 MB")]
        [InlineData(52428800, "50 MB")]
        [InlineData(1073741823, "1.0 GB")]
        [InlineData(1610612736, "1.5 GB")]
        public void SizeText(long bytes, string expected)
        {
            Assert.Equal(expected, Query.SizeText(bytes));
        }

        // A paired computer with data, in a folder and registry keys of its own.
        private sealed class UninstallPlace : IDisposable
        {
            private readonly string subKey = @"Software\DiGi.Node.UI.xUnit\" + Guid.NewGuid().ToString("N");

            public UninstallPlace()
            {
                KeyStore.Create("node.key");
                KeyStore.Create("pairing.key");
                Assert.True(new NodeIdentity(NodeId, "node.key", NodeKeyKind.Software, null, DateTimeOffset.UtcNow, "pairing.key").Write(Path.Combine(DirectoryPath, FileName.Identity)));
                SeedJobData(DirectoryPath);
                foreach (string name in new[] { "logs/log.txt", "canary/a.dll", "settings.json", "keylist.json", "added-later.bin" })
                {
                    Write(name, 10);
                }

                Write("files/ab/tool.dll", 1000);
                Write(Path.Combine("tools", "tool", "a.exe"), 500);
                // The input files of jobs are data of their users: they never stay.
                Write(Path.Combine("artifacts", "a.gz"), 700);
                Write("packages/ab.zip", 2000);
                File.SetAttributes(Path.Combine(DirectoryPath, "settings.json"), FileAttributes.ReadOnly);

                using RegistryKey registryKey_Run = Registry.CurrentUser.CreateSubKey(RunSubKey);
                registryKey_Run.SetValue(RegistryName.RunValue, "a");
                registryKey_Run.SetValue("Another", "b");
                Registry.CurrentUser.CreateSubKey(ApplicationUserModelSubKey + "\\" + RegistryName.ApplicationUserModelId).Dispose();
                Registry.CurrentUser.CreateSubKey(ApplicationUserModelSubKey + "\\Another").Dispose();
            }

            public string ApplicationUserModelSubKey => subKey + @"\AppUserModelId";

            public string DirectoryPath { get; } = NewNodeDirectory();

            public MemoryNodeKeyStore KeyStore { get; } = new();

            public Guid NodeId { get; } = Guid.NewGuid();

            public string ProfilePrefix { get; } = "DiGi.Node.xUnit." + Guid.NewGuid().ToString("N");

            public string RunSubKey => subKey + @"\Run";

            public void Dispose()
            {
                Registry.CurrentUser.DeleteSubKeyTree(subKey, false);
                Modify.TryDeleteDirectory(DirectoryPath, 10);
            }

            public NodeUninstallFlow Flow(NodeWebAPIClient nodeWebAPIClient, TimeSpan? tellLimit = null, TimeSpan? limit = null)
            {
                return new NodeUninstallFlow(KeyStore, nodeWebAPIClient, DirectoryPath)
                {
                    RunSubKey = RunSubKey,
                    ApplicationUserModelSubKey = ApplicationUserModelSubKey,
                    SandboxProfilePrefix = ProfilePrefix,
                    TellLimit = tellLimit ?? Timing.UninstallTell,
                    Limit = limit ?? Timing.UninstallLimit,
                };
            }

            public bool HasApplicationUserModel(string name)
            {
                using RegistryKey? registryKey = Registry.CurrentUser.OpenSubKey(ApplicationUserModelSubKey + "\\" + name);
                return registryKey is not null;
            }

            public bool HasRunValue(string name)
            {
                using RegistryKey? registryKey = Registry.CurrentUser.OpenSubKey(RunSubKey);
                return registryKey?.GetValue(name) is not null;
            }

            public string Left()
            {
                return Directory.Exists(DirectoryPath) ? string.Join("|", new DirectoryInfo(DirectoryPath).GetFileSystemInfos().Select(x => x.Name).Order(StringComparer.Ordinal)) : string.Empty;
            }

            private void Write(string name, int size)
            {
                string path = Path.Combine(DirectoryPath, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, new byte[size]);
            }
        }
    }
}

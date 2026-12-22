using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The session and event routes in memory, with the cursor rules of the server: a full page ends at its last event, the end of the events is the newest serial.
        /// </summary>
        private sealed class FakeNodeEventServer : HttpMessageHandler
        {
            private int sessions;

            public List<NodeEvent> NodeEvents { get; } = [];

            /// <summary>The most events one page holds, whatever the tray asks for.</summary>
            public int PageSize { get; set; } = 200;

            /// <summary>The numbers of the event requests, from 0, that answer 503.</summary>
            public HashSet<int> Failures { get; } = [];

            /// <summary>Whether every event request answers 503.</summary>
            public bool IsDown { get; set; }

            /// <summary>The method, the query, the authorization and whether there was a body, of every event request.</summary>
            public List<(string Method, string Query, string? Authorization, bool HasBody)> Requests { get; } = [];

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string route = request.RequestUri!.AbsolutePath.TrimStart('/');
                if (route == "node/session/challenge")
                {
                    return Task.FromResult(JsonAnswer(200, new NodeSessionChallengeResult("challenge", 60)));
                }

                if (route == "node/session")
                {
                    return Task.FromResult(JsonAnswer(200, new NodeSessionResult("digi_node_" + ++sessions, 3600)));
                }

                if (route != "node/events")
                {
                    return Task.FromResult(JsonAnswer(404, new NodeErrorResult(null, "No.")));
                }

                int index = Requests.Count;
                Requests.Add((request.Method.Method, request.RequestUri.Query, request.Headers.Authorization?.ToString(), request.Content is not null));

                if (IsDown || Failures.Contains(index))
                {
                    return Task.FromResult(JsonAnswer(503, new NodeErrorResult(null, "No.")));
                }

                Dictionary<string, long> query = request.RequestUri.Query.TrimStart('?').Split('&').Select(x => x.Split('=')).ToDictionary(x => x[0], x => long.Parse(x[1], CultureInfo.InvariantCulture));
                long after = query.GetValueOrDefault("after");

                List<NodeEvent> nodeEvents = [.. NodeEvents.Where(x => Serial(x) > after).OrderBy(Serial)];
                List<NodeEvent> nodeEvents_Page = [.. nodeEvents.Take((int)Math.Min(PageSize, query["take"]))];
                long cursor = nodeEvents_Page.Count < nodeEvents.Count ? Serial(nodeEvents_Page[^1]) : NodeEvents.Count == 0 ? 0 : NodeEvents.Max(Serial);

                return Task.FromResult(JsonAnswer(200, new NodeEventsResult(nodeEvents_Page, cursor.ToString(CultureInfo.InvariantCulture))));
            }
        }

        /// <summary>
        /// A paired tray with a data folder of its own, a fake server and a clock, to read events with.
        /// </summary>
        private sealed class NodeEventHarness : IDisposable
        {
            private readonly List<IDisposable> disposables = [];

            private readonly MemoryNodeKeyStore memoryNodeKeyStore = new();

            public NodeEventHarness()
            {
                memoryNodeKeyStore.Create("stub.key");
                Assert.True(new NodeIdentity(NodeId, "stub.key", NodeKeyKind.Software, null, Clock.UtcNow).Write(IdentityPath));
            }

            public NodeTestClock Clock { get; } = new(new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero));

            public string DirectoryPath { get; } = NewNodeDirectory();

            public string EventsPath => Path.Combine(DirectoryPath, "events.json");

            public string IdentityPath => Path.Combine(DirectoryPath, "identity.json");

            public Guid NodeId { get; } = Guid.NewGuid();

            public FakeNodeEventServer Server { get; } = new();

            /// <summary>A feed as a start of the tray makes it.</summary>
            public NodeEventFeed Feed(Guid? nodeId = null)
            {
                NodeWebAPIClient nodeWebAPIClient = ClientOf(Server);
                NodeSession nodeSession = new(memoryNodeKeyStore, nodeWebAPIClient, IdentityPath, Clock);
                NodeEventFeed result = new(nodeSession, nodeWebAPIClient, DirectoryPath, nodeId ?? NodeId, Clock);
                disposables.Add(result);
                disposables.Add(nodeSession);

                return result;
            }

            public void Dispose()
            {
                disposables.ForEach(x => x.Dispose());
                Directory.Delete(DirectoryPath, true);
            }

            /// <summary>Writes an event this far from now and gives it back.</summary>
            public NodeEvent Add(TimeSpan timeSpan, NodeEventSeverity nodeEventSeverity = NodeEventSeverity.Notice, string text = "Something.")
            {
                NodeEvent result = EventAt(Clock.UtcNow + timeSpan, nodeEventSeverity, text);
                Server.NodeEvents.Add(result);

                return result;
            }
        }

        private static NodeEvent EventAt(DateTimeOffset createdAt, NodeEventSeverity nodeEventSeverity = NodeEventSeverity.Notice, string? text = "Something.", Guid? id = null)
        {
            return new NodeEvent(id ?? Guid.NewGuid(), NodeEventType.NodePaired, nodeEventSeverity, NodeEventActor.System, null, null, null, createdAt, null, null, text);
        }

        private static long Serial(NodeEvent nodeEvent)
        {
            return DiGi.Node.Query.NodeEventSerial(nodeEvent.CreatedAt)!.Value;
        }

        // Runs a fact of a window on a thread of its own with a dispatcher that runs until the fact ends.
        private static void RunSta(Func<Task> func)
        {
            ExceptionDispatchInfo? exceptionDispatchInfo = null;
            Thread thread = new(() =>
            {
                Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                DispatcherFrame dispatcherFrame = new();

                dispatcher.BeginInvoke(new Action(async () =>
                {
                    try
                    {
                        await func();
                    }
                    catch (Exception exception)
                    {
                        exceptionDispatchInfo = ExceptionDispatchInfo.Capture(exception);
                    }
                    finally
                    {
                        dispatcherFrame.Continue = false;
                    }
                }));

                Dispatcher.PushFrame(dispatcherFrame);
                dispatcher.InvokeShutdown();
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();

            Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The window fact did not end.");

            exceptionDispatchInfo?.Throw();
        }

        private static T Named<T>(Window window, string name)
            where T : class
        {
            T? result = window.FindName(name) as T;
            Assert.True(result is not null, name + " is not in the window.");

            return result;
        }

        // The text of a block that is shown, or null when it is collapsed.
        private static string? ShownText(Window window, string name)
        {
            TextBlock textBlock = Named<TextBlock>(window, name);

            return textBlock.Visibility == Visibility.Visible ? textBlock.Text : null;
        }

        private static void Click(Window window, string name)
        {
            FrameworkElement frameworkElement = Named<FrameworkElement>(window, name);
            frameworkElement.RaiseEvent(new RoutedEventArgs(frameworkElement is MenuItem ? MenuItem.ClickEvent : ButtonBase.ClickEvent));
        }
    }
}

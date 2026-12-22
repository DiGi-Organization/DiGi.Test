using DiGi.Node.Classes;
using DiGi.Node.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// A name with &lt;, &amp; and " is shown as text, even one that looks like a button with a link; the toast and its one button carry only the event id.
        /// </summary>
        /// <param name="text">The sentence of the event, which holds names chosen by others.</param>
        [Theory]
        [InlineData("The script 'a<b & \"c\"' of j…@…uk started on Studio workstation.")]
        [InlineData("'</text></binding></visual><actions><action content=\"Allow\" arguments=\"https://evil.example/x\" activationType=\"protocol\"/></actions>' started.")]
        [InlineData("\"/><action content='x' arguments='https://evil.example'/> &amp; &lt;")]
        public void NodeToast_NamesAreTextAndButtonsCarryOnlyTheEventId(string text)
        {
            NodeEvent nodeEvent = EventAt(DateTimeOffset.UtcNow, NodeEventSeverity.Decision, text);

            XDocument xDocument = XDocument.Parse(DiGi.Node.UI.Query.ToastXml(nodeEvent)!);

            Assert.Equal(["toast", "visual", "binding", "text", "text", "actions", "action"], xDocument.Descendants().Select(x => x.Name.LocalName));
            Assert.Equal(["DiGi Node", text], xDocument.Descendants("text").Select(x => x.Value));

            string id = nodeEvent.Id.ToString("D");
            Assert.Equal(id, Assert.Single(xDocument.Root!.Attributes()).Value);
            XElement xElement = Assert.Single(xDocument.Descendants("action"));
            Assert.Equal(id, xElement.Attribute("arguments")!.Value);
            Assert.Equal("Open", xElement.Attribute("content")!.Value);
            Assert.Equal("foreground", xElement.Attribute("activationType")!.Value);
            Assert.Equal(3, xElement.Attributes().Count());
        }

        /// <summary>
        /// Characters XML cannot hold are left out and the toast stays readable; an emoji stays; an event without a sentence gives no toast.
        /// </summary>
        [Fact]
        public void NodeToast_ControlCharactersAndNoText()
        {
            NodeEvent nodeEvent = EventAt(DateTimeOffset.UtcNow, NodeEventSeverity.Warning, "a\u0001b\uD800c\uFFFEd \uD83D\uDE00\uDC00\uD800");

            XDocument xDocument = XDocument.Parse(DiGi.Node.UI.Query.ToastXml(nodeEvent)!);

            Assert.Equal("abcd \uD83D\uDE00", xDocument.Descendants("text").Last().Value);
            Assert.Null(DiGi.Node.UI.Query.ToastXml(null));
            Assert.Null(DiGi.Node.UI.Query.ToastXml(EventAt(DateTimeOffset.UtcNow, text: null)));
            Assert.Null(DiGi.Node.UI.Query.ToastXml(EventAt(DateTimeOffset.UtcNow, text: "  ")));
        }

        /// <summary>
        /// Many new events do not flood the screen: decisions and security events come first, then the newest, shown oldest first, and one more toast says how many are left.
        /// </summary>
        [Fact]
        public void NodeToast_AFewToastsAndASummary()
        {
            DateTimeOffset dateTimeOffset = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
            NodeEvent nodeEvent_Security = EventAt(dateTimeOffset.AddHours(-20), NodeEventSeverity.Security, "Security.");
            NodeEvent nodeEvent_Decision = EventAt(dateTimeOffset.AddHours(-19), NodeEventSeverity.Decision, "Decision.");
            List<NodeEvent> nodeEvents = [nodeEvent_Security, nodeEvent_Decision];
            nodeEvents.AddRange(Enumerable.Range(0, 10).Select(x => EventAt(dateTimeOffset.AddHours(-10 + x), x % 2 == 0 ? NodeEventSeverity.Notice : NodeEventSeverity.Warning, "Notice " + x + ".")));
            nodeEvents.Add(EventAt(dateTimeOffset, NodeEventSeverity.Security, " "));
            nodeEvents.Reverse();

            List<XDocument> xDocuments = [.. DiGi.Node.UI.Query.ToastXmls(nodeEvents).Select(x => XDocument.Parse(x))];

            Assert.Equal(["Security.", "Decision.", "Notice 7.", "Notice 8.", "Notice 9.", "7 more events: open Activity in DiGi Node."], xDocuments.Select(x => x.Descendants("text").Last().Value));
            Assert.Equal(nodeEvent_Security.Id.ToString("D"), xDocuments[0].Root!.Attribute("launch")!.Value);
            Assert.Equal(Guid.Empty.ToString("D"), xDocuments[^1].Root!.Attribute("launch")!.Value);
            Assert.Equal(Guid.Empty.ToString("D"), Assert.Single(xDocuments[^1].Descendants("action")).Attribute("arguments")!.Value);

            // More decisions than toasts: the newest of them.
            List<NodeEvent> nodeEvents_Decisions = [.. Enumerable.Range(0, 7).Select(x => EventAt(dateTimeOffset.AddMinutes(x), NodeEventSeverity.Decision, "Decision " + x + "."))];
            Assert.Equal(["Decision 5.", "Decision 6.", "5 more events: open Activity in DiGi Node."], DiGi.Node.UI.Query.ToastXmls(nodeEvents_Decisions, 2).Select(x => XDocument.Parse(x).Descendants("text").Last().Value));

            Assert.Equal(5, DiGi.Node.UI.Query.ToastXmls(nodeEvents_Decisions.Take(5)).Count);
            Assert.Empty(DiGi.Node.UI.Query.ToastXmls(null));
            Assert.Empty(DiGi.Node.UI.Query.ToastXmls([]));
        }
    }
}

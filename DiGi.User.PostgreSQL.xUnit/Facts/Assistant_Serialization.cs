using DiGi.User.Classes;
using DiGi.User.Enums;
using System;
using System.Text.Json.Nodes;

namespace DiGi.User.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that <see cref="AssistantSettingDefinition"/>, <see cref="AssistantSettingResult"/> and <see cref="AssistantUsage"/> carry every member through the constructor, a JSON round trip and the copy constructor, with every optional member set and with none, and pass <c>SerializationCheck</c>.
        /// </summary>
        [Fact]
        public void Assistant_Serialization()
        {
            AssistantSettingDefinition assistantSettingDefinition = new("assistant.messagesPerHour", 60, 1, 500);
            foreach (AssistantSettingDefinition assistantSettingDefinition_Copy in new AssistantSettingDefinition[] { new(assistantSettingDefinition), new(JsonNode.Parse(Core.Convert.ToSystem_String(assistantSettingDefinition)!) as JsonObject) })
            {
                Assert.Equal("assistant.messagesPerHour", assistantSettingDefinition_Copy.Key);
                Assert.Equal(60, assistantSettingDefinition_Copy.DefaultValue);
                Assert.Equal(1, assistantSettingDefinition_Copy.Minimum);
                Assert.Equal(500, assistantSettingDefinition_Copy.Maximum);
            }

            Core.xUnit.Query.SerializationCheck(assistantSettingDefinition);

            AssistantSettingResult assistantSettingResult = new("assistant.ownMessagesPerDay", 120, AssistantSettingSource.User, 200, 200, null, 120, 200, 0, 5000);
            foreach (AssistantSettingResult assistantSettingResult_Copy in new AssistantSettingResult[] { new(assistantSettingResult), new(JsonNode.Parse(Core.Convert.ToSystem_String(assistantSettingResult)!) as JsonObject) })
            {
                Assert.Equal("assistant.ownMessagesPerDay", assistantSettingResult_Copy.Key);
                Assert.Equal(120, assistantSettingResult_Copy.Value);
                Assert.Equal(AssistantSettingSource.User, assistantSettingResult_Copy.Source);
                Assert.Equal(200, assistantSettingResult_Copy.Allowed);
                Assert.Equal(200, assistantSettingResult_Copy.PlatformValue);
                Assert.Null(assistantSettingResult_Copy.AccountValue);
                Assert.Equal(120, assistantSettingResult_Copy.OwnValue);
                Assert.Equal(200, assistantSettingResult_Copy.DefaultValue);
                Assert.Equal(0, assistantSettingResult_Copy.Minimum);
                Assert.Equal(5000, assistantSettingResult_Copy.Maximum);
            }

            Core.xUnit.Query.SerializationCheck(assistantSettingResult);

            AssistantSettingResult assistantSettingResult_Empty = new("assistant.maxOwnModels", 10, AssistantSettingSource.Undefined, 10, null, null, null, 10, 1, 50);
            Core.xUnit.Query.SerializationCheck(assistantSettingResult_Empty);
            Assert.Null(new AssistantSettingResult(assistantSettingResult_Empty).OwnValue);
            Assert.Null(new AssistantSettingResult(assistantSettingResult_Empty).PlatformValue);
            Assert.Null(new AssistantSettingResult(assistantSettingResult_Empty).AccountValue);
            Assert.Null(new AssistantSettingResult(JsonNode.Parse(Core.Convert.ToSystem_String(assistantSettingResult_Empty)!) as JsonObject).OwnValue);

            DateTimeOffset day = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
            AssistantUsage assistantUsage = new(day, true, 8, 50);
            foreach (AssistantUsage assistantUsage_Copy in new AssistantUsage[] { new(assistantUsage), new(JsonNode.Parse(Core.Convert.ToSystem_String(assistantUsage)!) as JsonObject) })
            {
                Assert.Equal(day, assistantUsage_Copy.Day);
                Assert.True(assistantUsage_Copy.OwnModel);
                Assert.Equal(8, assistantUsage_Copy.Messages);
                Assert.Equal(50, assistantUsage_Copy.Tokens);
            }

            Core.xUnit.Query.SerializationCheck(assistantUsage);

            AssistantUsage assistantUsage_Empty = new(day, false, 0, 0);
            Core.xUnit.Query.SerializationCheck(assistantUsage_Empty);
            Assert.False(new AssistantUsage(assistantUsage_Empty).OwnModel);
        }
    }
}

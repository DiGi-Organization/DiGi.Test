using DiGi.GIS.WebAPI.Classes;
using DiGi.PostgreSQL.Table.Classes;
using DiGi.PostgreSQL.Table.Enums;
using DiGi.WebAPI.WindowsService.Modify;
using System;
using System.Text.Json;

namespace DiGi.WebAPI.WindowsService.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// A filter condition carrying a member the type does not declare is refused instead of silently dropped.
        /// <para>The body is the one the GIS assistant sent on 2026-11-22 for "residential buildings above five storeys in Bemowo": <c>"Operator"</c> instead of <c>"FilterOperator"</c>. Dropped, the operator defaulted to <c>Equals</c> and the endpoint answered 162 (<c>storeys = 5</c>) with 200 instead of 576 (<c>storeys &gt; 5</c>). Deserialized with the host's own MVC options, it must throw and name the unknown member.</para>
        /// </summary>
        [Fact]
        public void FilterGroupBinding_UnknownConditionMember_IsRefused()
        {
            const string json = """{"AdministrativeAreal2DId": 55413, "FilterGroup": {"logicalOperator": "And", "filterConditions": [{"ColumnUniqueId": "is_residential", "Operator": "Equal", "Value": true}, {"ColumnUniqueId": "storeys", "Operator": "GreaterThan", "Value": 5}]}}""";

            JsonException jsonException = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<BuildingDataCountByAdministrativeAreal2DIdParameter>(json, FilterGroupBinding_JsonSerializerOptions()));
            Assert.Contains("Operator", jsonException.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// A filter condition without <c>filterOperator</c> is refused instead of binding <c>Equals</c>, the enum's zero value.
        /// <para><c>[Required]</c> on a non-nullable enum is always satisfied, so before the fix an omitted operator compared for equality without any error.</para>
        /// </summary>
        [Fact]
        public void FilterGroupBinding_MissingFilterOperator_IsRefused()
        {
            const string json = """{"filterConditions": [{"columnUniqueId": "storeys", "value": 5}]}""";

            JsonException jsonException = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<FilterGroup>(json, FilterGroupBinding_JsonSerializerOptions()));
            Assert.Contains("filterOperator", jsonException.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// A misspelled group or sort member is refused: <c>"conditions"</c> would otherwise leave the group empty and count the whole scope, and <c>"desc"</c> would sort ascending.
        /// </summary>
        [Fact]
        public void FilterGroupBinding_UnknownGroupOrSortMember_IsRefused()
        {
            JsonSerializerOptions jsonSerializerOptions = FilterGroupBinding_JsonSerializerOptions();

            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<FilterGroup>("""{"conditions": [{"columnUniqueId": "storeys", "filterOperator": "GreaterThan", "value": 5}]}""", jsonSerializerOptions));
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SortCondition>("""{"columnUniqueId": "total_area", "desc": true}""", jsonSerializerOptions));
        }

        /// <summary>
        /// Control: the documented shape still binds in every spelling a client uses - PascalCase or camelCase names, the operator as a name or as an integer.
        /// </summary>
        [Fact]
        public void FilterGroupBinding_DocumentedShape_Binds()
        {
            JsonSerializerOptions jsonSerializerOptions = FilterGroupBinding_JsonSerializerOptions();

            BuildingDataCountByAdministrativeAreal2DIdParameter? buildingDataCountByAdministrativeAreal2DIdParameter = JsonSerializer.Deserialize<BuildingDataCountByAdministrativeAreal2DIdParameter>(
                """{"AdministrativeAreal2DId": 55413, "FilterGroup": {"LogicalOperator": "And", "FilterConditions": [{"ColumnUniqueId": "is_residential", "FilterOperator": "Equals", "Value": true}, {"columnUniqueId": "storeys", "filterOperator": 2, "value": 5}]}}""",
                jsonSerializerOptions);

            Assert.NotNull(buildingDataCountByAdministrativeAreal2DIdParameter?.FilterGroup);
            Assert.Equal(55413, buildingDataCountByAdministrativeAreal2DIdParameter.AdministrativeAreal2DId);
            Assert.Equal(2, buildingDataCountByAdministrativeAreal2DIdParameter.FilterGroup.FilterConditions.Count);
            Assert.Equal(FilterOperator.Equals, buildingDataCountByAdministrativeAreal2DIdParameter.FilterGroup.FilterConditions[0].FilterOperator);
            Assert.Equal(FilterOperator.GreaterThan, buildingDataCountByAdministrativeAreal2DIdParameter.FilterGroup.FilterConditions[1].FilterOperator);

            SortCondition? sortCondition = JsonSerializer.Deserialize<SortCondition>("""{"ColumnUniqueId": "total_area", "Descending": true}""", jsonSerializerOptions);
            Assert.NotNull(sortCondition);
            Assert.True(sortCondition.Descending);
        }

        /// <summary>
        /// The options MVC binds request bodies with: <see cref="JsonSerializerDefaults.Web"/> (case-insensitive names, as <c>Microsoft.AspNetCore.Mvc.JsonOptions</c> starts) configured by the host's own <c>ConfigureJsonSerializerOptions</c>.
        /// </summary>
        /// <returns>The host's MVC request-body options.</returns>
        private static JsonSerializerOptions FilterGroupBinding_JsonSerializerOptions()
        {
            JsonSerializerOptions jsonSerializerOptions = new(JsonSerializerDefaults.Web);
            jsonSerializerOptions.ConfigureJsonSerializerOptions();
            return jsonSerializerOptions;
        }
    }
}

using DiGi.Analytical.Building;
using DiGi.Analytical.Building.Classes;
using DiGi.Analytical.Building.Interfaces;
using DiGi.Core.Parameter.Classes;
using DiGi.Geometry.Planar.Classes;
using DiGi.Geometry.Spatial.Classes;
using DiGi.GIS.Analytical.Enums;
using DiGi.GIS.Classes;
using DiGi.GIS.Enums;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Regulation = DiGi.Analytical.Building.Regulation;

namespace DiGi.GIS.Analytical.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Scores the entrance door placement of <see cref="Modify.GenerateOpenings"/> against the labelled entrances of <c>EntranceFacadeControlSample.json</c> and against the address-point rule, per stratum, and writes <c>reports/EntranceDoorPlacement_Scores.md</c> (DiGi-Organization/DiGi.GIS.Analytical#5).
        /// <para>Every building of the sample, labelled or not, gets an entrance door.</para>
        /// <para>Each building is generated from its record alone: footprint ring, storeys, function and first address point, with no neighbours, roads or year built. The door is on the footprint edge nearest its centre. A <c>Labelled</c> building is scored: a placement is correct when that edge faces the same side as the labelled entrance (outward normals within 20 degrees), with the exact-edge rate beside it. The address-point rule, the edge nearest the first address point, is recomputed here.</para>
        /// <para>The generator must not lose a building the rule gets right. Any that it does is listed in the report.</para>
        /// </summary>
        [Fact]
        public void Modify_GenerateOpenings_EntranceDoorPlacement()
        {
            string? path = Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), "EntranceFacadeControlSample.json");
            Assert.False(string.IsNullOrWhiteSpace(path));
            Assert.True(File.Exists(path), $"Missing fixture {path}");

            JsonObject? jsonObject = JsonNode.Parse(File.ReadAllText(path!)) as JsonObject;
            Assert.NotNull(jsonObject);

            // Per stratum: labelled buildings, then same side and exact edge of the generator and of the rule.
            SortedDictionary<string, (int Labelled, int SameSide, int Exact, int SameSide_Rule, int Exact_Rule)> scores = new(StringComparer.Ordinal);
            List<string> deviations = [];
            List<string> lost = [];
            List<int> withoutDoor = [];

            foreach (JsonNode? jsonNode in jsonObject["Buildings"]!.AsArray())
            {
                JsonObject building = jsonNode!.AsObject();
                int index = (int)building["Index"]!;
                string stratum = (string)building["Stratum"]!;
                List<Point2D> ring = [.. building["Ring"]!.AsArray().Select(x => new Point2D((double)x![0]!, (double)x[1]!))];

                JsonObject addressPoint = building["AddressPoints"]!.AsArray()[0]!.AsObject();
                Point2D point2D_Address = new((double)addressPoint["X"]!, (double)addressPoint["Y"]!);

                BuildingSpecificFunction buildingSpecificFunction = (string)building["Function"]! switch
                {
                    "budynek_jednorodzinny" => BuildingSpecificFunction.single_family_building,
                    "budynek_wielorodzinny" => BuildingSpecificFunction.multi_family_building,
                    string function => throw new InvalidOperationException($"Building {index}: function {function}"),
                };

                PolygonalFace2D? polygonalFace2D = Geometry.Planar.Create.PolygonalFace2D([.. ring]);
                Assert.NotNull(polygonalFace2D);

                Building2D building2D = new(Guid.NewGuid(), (string)building["BuildingId"]!, polygonalFace2D, (ushort)(int)building["Storeys"]!, null, BuildingGeneralFunction.residential_buildings, [buildingSpecificFunction]);
                BuildingModel? buildingModel = Create.BuildingModel(building2D, 0, 3.0);
                Assert.True(buildingModel is not null, $"Building {index}: no model");

                OpeningGenerationResult? openingGenerationResult = buildingModel.GenerateOpenings(building2D, new OpeningGenerationInput(null, null, point2D_Address, Regulation.Enums.ClimateZone.Undefined, null, null));
                Assert.True(openingGenerationResult is not null, $"Building {index}: no generation result");

                List<int> edges_Door = [];
                foreach (IDoor door in buildingModel.GetOpenings<IDoor>() ?? [])
                {
                    if (door is Opening opening && opening.TryGetValue(new EnumParameterDefinition(OpeningParameter.OpeningKind), out string? openingKind) && (openingKind == nameof(Regulation.Enums.OpeningKind.EntranceDoor) || openingKind == nameof(Regulation.Enums.OpeningKind.StaircaseEntranceDoor)))
                    {
                        BoundingBox3D? boundingBox3D = door.Surface3D(buildingModel.GetDoorConstruction(door))?.GetBoundingBox();
                        Assert.True(boundingBox3D is not null, $"Building {index}: a door without geometry");
                        edges_Door.Add(EntranceDoorPlacement_NearestEdge(ring, new Point2D((boundingBox3D.Min!.X + boundingBox3D.Max!.X) / 2, (boundingBox3D.Min.Y + boundingBox3D.Max.Y) / 2)));
                    }
                }

                // Every staircase door of a building stands on the one front wall.
                Assert.True(edges_Door.TrueForAll(x => EntranceDoorPlacement_SameSide(ring, x, edges_Door[0])), $"Building {index}: doors on different sides");

                if (edges_Door.Count == 0)
                {
                    withoutDoor.Add(index);
                }

                if ((string)building["Status"]! != "Labelled")
                {
                    continue;
                }

                int edge_Label = (int)building["EntranceEdge"]!;
                int edge_Generator = edges_Door.Count == 0 ? -1 : edges_Door[0];
                int edge_Rule = EntranceDoorPlacement_NearestEdge(ring, point2D_Address);

                bool sameSide = EntranceDoorPlacement_SameSide(ring, edge_Generator, edge_Label);
                bool sameSide_Rule = EntranceDoorPlacement_SameSide(ring, edge_Rule, edge_Label);

                foreach (string key in (string[])[stratum, "All"])
                {
                    (int labelled, int count_SameSide, int count_Exact, int count_SameSide_Rule, int count_Exact_Rule) = scores.GetValueOrDefault(key);
                    scores[key] = (labelled + 1, count_SameSide + (sameSide ? 1 : 0), count_Exact + (edge_Generator == edge_Label ? 1 : 0), count_SameSide_Rule + (sameSide_Rule ? 1 : 0), count_Exact_Rule + (edge_Rule == edge_Label ? 1 : 0));
                }

                if (!EntranceDoorPlacement_SameSide(ring, edge_Generator, edge_Rule))
                {
                    string door_Text = edge_Generator == -1 ? "none" : $"{edge_Generator} ({EntranceDoorPlacement_Length(ring, edge_Generator).ToString("0.00", CultureInfo.InvariantCulture)} m)";
                    string line = $"| {index} | {stratum} | {edge_Label} | {edge_Rule} ({EntranceDoorPlacement_Length(ring, edge_Rule).ToString("0.00", CultureInfo.InvariantCulture)} m) | {door_Text} | {(sameSide ? "door" : sameSide_Rule ? "rule" : "neither")} |";
                    deviations.Add(line);
                    if (sameSide_Rule && !sameSide)
                    {
                        lost.Add($"{index}");
                    }
                }
            }

            StringBuilder stringBuilder = new();
            stringBuilder.AppendLine("# Entrance-door placement accuracy (DiGi.GIS.Analytical#5)");
            stringBuilder.AppendLine();
            stringBuilder.AppendLine(CultureInfo.InvariantCulture, $"Sample seed {jsonObject["Seed"]}, labelled by {jsonObject["Labeller"]} on {jsonObject["LabelDate"]}. Same side as the labelled entrance (outward normals within 20 degrees); the exact-edge rate is in brackets.");
            stringBuilder.AppendLine();
            stringBuilder.AppendLine("| Stratum | Labelled | Generated door | Address-point rule |");
            stringBuilder.AppendLine("|---|---|---|---|");
            foreach (KeyValuePair<string, (int Labelled, int SameSide, int Exact, int SameSide_Rule, int Exact_Rule)> keyValuePair in scores.OrderBy(x => x.Key == "All").ThenBy(x => x.Key, StringComparer.Ordinal))
            {
                (int labelled, int sameSide, int exact, int sameSide_Rule, int exact_Rule) = keyValuePair.Value;
                stringBuilder.AppendLine(CultureInfo.InvariantCulture, $"| {keyValuePair.Key} | {labelled} | {Percent(sameSide, labelled)} ({Percent(exact, labelled)}) | {Percent(sameSide_Rule, labelled)} ({Percent(exact_Rule, labelled)}) |");
            }

            stringBuilder.AppendLine();
            stringBuilder.AppendLine(CultureInfo.InvariantCulture, $"Buildings where the door and the rule face different sides: {deviations.Count}.");
            if (deviations.Count > 0)
            {
                stringBuilder.AppendLine();
                stringBuilder.AppendLine("| Index | Stratum | Labelled edge | Rule edge | Door edge | Right |");
                stringBuilder.AppendLine("|---|---|---|---|---|---|");
                foreach (string deviation in deviations)
                {
                    stringBuilder.AppendLine(deviation);
                }
            }

            File.WriteAllText(Path.Combine(Core.xUnit.Query.ReportsDirectory(Assembly.GetExecutingAssembly())!, "EntranceDoorPlacement_Scores.md"), stringBuilder.ToString());

            Assert.Equal(102, scores["All"].Labelled);
            Assert.True(withoutDoor.Count == 0, $"No entrance door on buildings: {string.Join(", ", withoutDoor)}.");
            Assert.True(lost.Count == 0, $"The rule is right and the generated door is not on buildings: {string.Join(", ", lost)}.");

            static string Percent(int value, int total)
            {
                return (100.0 * value / total).ToString("0.0", CultureInfo.InvariantCulture) + " %";
            }
        }

        private static double EntranceDoorPlacement_Length(List<Point2D> ring, int index)
        {
            Point2D point2D_Start = ring[index];
            Point2D point2D_End = ring[(index + 1) % ring.Count];
            return Math.Sqrt(Math.Pow(point2D_End.X - point2D_Start.X, 2) + Math.Pow(point2D_End.Y - point2D_Start.Y, 2));
        }

        private static int EntranceDoorPlacement_NearestEdge(List<Point2D> ring, Point2D point2D)
        {
            int result = -1;
            double distance_Min = double.MaxValue;
            for (int i = 0; i < ring.Count; i++)
            {
                double distance = new Segment2D(ring[i], ring[(i + 1) % ring.Count]).Distance(point2D);
                if (distance < distance_Min)
                {
                    distance_Min = distance;
                    result = i;
                }
            }

            return result;
        }

        private static bool EntranceDoorPlacement_SameSide(List<Point2D> ring, int index_1, int index_2)
        {
            if (index_1 < 0 || index_2 < 0)
            {
                return false;
            }

            if (index_1 == index_2)
            {
                return true;
            }

            // The angle between the edge directions equals that between their outward normals.
            double x_1 = ring[(index_1 + 1) % ring.Count].X - ring[index_1].X;
            double y_1 = ring[(index_1 + 1) % ring.Count].Y - ring[index_1].Y;
            double x_2 = ring[(index_2 + 1) % ring.Count].X - ring[index_2].X;
            double y_2 = ring[(index_2 + 1) % ring.Count].Y - ring[index_2].Y;
            double length = EntranceDoorPlacement_Length(ring, index_1) * EntranceDoorPlacement_Length(ring, index_2);
            return length > 0.0 && ((x_1 * x_2) + (y_1 * y_2)) / length >= Math.Cos(20.0 * Math.PI / 180.0);
        }
    }
}

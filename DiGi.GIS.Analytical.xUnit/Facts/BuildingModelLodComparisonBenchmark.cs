using DiGi.CityGML.Classes;
using DiGi.CityGML.Enums;
using DiGi.Geometry.Planar.Classes;
using DiGi.Geometry.Spatial;
using DiGi.Geometry.Spatial.Classes;
using DiGi.GIS.Enums;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Tasks;

namespace DiGi.GIS.Analytical.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The seed of the LoD comparison sample draw. Changing it draws a different sample; keep it so the draw stays repeatable. It is the number of DiGi-Organization/DiGi.GIS.Analytical#22, the issue that specifies the benchmark.
        /// </summary>
        private const int lodComparison_Seed = 22;

        /// <summary>
        /// The number of common references drawn per county. Eight panel counties times 25 gives 200 pairs per LoD1 release, the issue's minimum.
        /// </summary>
        private const int lodComparison_BuildingsPerCounty = 25;

        /// <summary>
        /// The number of map sheets a county's quota is spread over (the per-sheet candidate cap is the candidate pool divided by this, rounded up), so the sample covers a county spatially instead of one street corner.
        /// </summary>
        private const int lodComparison_SheetsPerCounty = 5;

        /// <summary>
        /// The maximum number of aligned map sheets parsed per county before the walk gives up on that county.
        /// </summary>
        private const int lodComparison_MaxSheetsParsed = 20;

        /// <summary>
        /// The candidate pool per county is this multiple of the quota, so the class stratification can pick within a pool instead of the first quota candidates only.
        /// </summary>
        private const int lodComparison_CandidateMultiplier = 2;

        /// <summary>
        /// The share of the per-county quota targeted at residential buildings; the remainder targets non-residential. A class short in the pool is topped up from the seeded order and counted in the census.
        /// </summary>
        private const double lodComparison_ResidentialShare = 0.75;

        /// <summary>
        /// The number of times a transient WebAPI failure is retried per request.
        /// </summary>
        private const int lodComparison_RetryCount = 3;

        /// <summary>
        /// The delay before the first WebAPI retry, doubled per attempt.
        /// </summary>
        private static readonly TimeSpan lodComparison_RetryDelay = TimeSpan.FromSeconds(1);

        /// <summary>
        /// The lower bound of the PL-1992 (EPSG:2180) coordinate guard range. A centroid outside it is <c>CrsSuspect</c>.
        /// </summary>
        private const double lodComparison_CrsMin = 100000.0;

        /// <summary>
        /// The upper bound of the PL-1992 (EPSG:2180) coordinate guard range. See <see cref="lodComparison_CrsMin"/>.
        /// </summary>
        private const double lodComparison_CrsMax = 900000.0;

        /// <summary>
        /// The footprint area at or below which a footprint is <c>Degenerate</c> and the overlap measures are not computed.
        /// </summary>
        private const double lodComparison_FootprintAreaMin = 1e-6;

        /// <summary>
        /// The closure-tolerance ladder handed to <c>DiGi.Geometry.Spatial.Query.ClosingTolerance</c> before a volume is computed. The upper rungs cover the photogrammetry gaps that keep real LoD2 shells from closing at the default tolerances (the CityGML polyhedron facts weld within ten millimetres).
        /// </summary>
        private static readonly double[] lodComparison_ClosingLadder =
        [
            DiGi.Core.Constants.Tolerance.MicroDistance,
            DiGi.Core.Constants.Tolerance.Distance,
            DiGi.Core.Constants.Tolerance.MacroDistance,
            1e-2,
            5e-2,
        ];

        /// <summary>
        /// The name of the machine-specific input file read from <c>user files/</c> (<c>ModeleDirectory</c>, optional <c>Counties</c>, optional <c>BuildingsPerCounty</c>, optional <c>WebApiUrl</c>).
        /// </summary>
        private const string lodComparison_ConfName = "DiGi.GIS.Analytical_LodComparisonBenchmark.conf";

        /// <summary>
        /// The committed sample fixture read from <c>DiGi.Test/files/</c> and drawn to <c>user files/reports/</c>.
        /// </summary>
        private const string lodComparison_FixtureName = "LoDComparisonSample.json";

        /// <summary>
        /// The default base URL of the deployed WebAPI used only to read the <c>building_2d</c> general function of the drawn references (overridable via <c>WebApiUrl</c>).
        /// </summary>
        private const string lodComparison_WebApiUrl = "https://api.digiproject.uk";

        /// <summary>
        /// The dataset subfolders of the Geoportal Modele 3D mirror, in draw order.
        /// </summary>
        private static readonly string[] lodComparison_ReleasePaths = ["LOD1\\2019", "LOD1\\2021", "LOD1\\2022", "LOD1\\2024", "LOD2"];

        /// <summary>
        /// The release names used in the fixture, reports and TSV, parallel to <see cref="lodComparison_ReleasePaths"/>. The first four are the LoD1 releases the benchmark pairs against LoD2.
        /// </summary>
        private static readonly string[] lodComparison_ReleaseNames = ["LOD1-2019", "LOD1-2021", "LOD1-2022", "LOD1-2024", "LOD2"];

        /// <summary>
        /// The county panel of the benchmark: eight counties verified present in all five releases by the DiGi.GIS.Analytical#3 CRS census, spread over terrain bands and voivodeships, urban (1465 Warszawa, 1261 Krakow) and rural.
        /// </summary>
        private static readonly string[] lodComparison_Counties = ["1217", "1211", "1801", "2802", "1465", "1261", "0464", "2661"];

        /// <summary>
        /// The pair strata reported by the benchmark: one per LoD1 release, each paired against the same LoD2 model of the same reference.
        /// </summary>
        private static readonly string[] lodComparison_PairReleases = ["LOD1-2019", "LOD1-2021", "LOD1-2022", "LOD1-2024"];

        /// <summary>
        /// The measures aggregated per stratum; each is null on the rows whose inputs it needs are flagged.
        /// </summary>
        private static readonly string[] lodComparison_Measures =
        [
            "DzBlockEaves",
            "DzBlockRidge",
            "DzBlockVolEq",
            "RoofAreaDz",
            "RoofAreaRatio",
            "FootprintIoU",
            "FootprintAreaDz",
            "BaseDz",
        ];

        /// <summary>
        /// The flags counted per stratum. <c>CrsSuspect</c> excludes a row from every measure; the others exclude only the measures fed by the thing they flag; <c>ClassUnknown</c> is informational and never excludes.
        /// </summary>
        private static readonly string[] lodComparison_Flags = ["CrsSuspect", "NoRoof", "OpenShell", "ImplausibleVolume", "DegenerateFootprint", "IoUFailed", "ClassUnknown"];

        /// <summary>
        /// The upper edges of the footprint IoU distribution bins; the bins are [0, e0), [e0, e1), [e1, e2) and [e2, 1) with an extra exact-one bucket.
        /// </summary>
        private static readonly double[] lodComparison_IouBinEdges = [0.9, 0.95, 0.99];

        /// <summary>
        /// The upper edges of the roof-area ratio (LoD2 / LoD1) distribution bins; the bins are [0, e0), ... [eN, infinity).
        /// </summary>
        private static readonly double[] lodComparison_RatioBinEdges = [1.0, 1.1, 1.3, 1.6, 2.0];

        /// <summary>
        /// Draws the LoD comparison sample from the local Geoportal Modele 3D mirror and writes it to <c>user files/reports/LoDComparisonSample.json</c>, with the census (<c>LoDComparison_Draw_Census.txt</c>) and a diff against the committed fixture (<c>LoDComparison_Draw_Diff.txt</c>). Reference: DiGi.GIS.Analytical#22.
        /// <para>Inputs are machine-specific and read from <c>user files/DiGi.GIS.Analytical_LodComparisonBenchmark.conf</c> (<c>ModeleDirectory</c> root of the mirror, optional <c>Counties</c> panel override, optional <c>BuildingsPerCounty</c> quota override, optional <c>WebApiUrl</c>). Without the file, or with a missing <c>ModeleDirectory</c>, the fact returns without drawing anything.</para>
        /// <para>Sampling unit is county, then aligned map sheet, then reference. A sheet key is the entry file name without its folder and lower-cased, because the releases package the same sheet differently (<c>Modele_3D/</c> folder in LoD2, lower-case sheet letters in LoD1); only sheet keys present in all five releases are walked, sorted ordinally and shuffled with a per-county seed (the <c>unchecked((seed * 397) + countyCode)</c> arithmetic of <c>DiGi.GIS.PostgreSQL.Query.RandomSeed</c>, duplicated rather than called because this project does not reference the PostgreSQL layer). For each sheet the five releases are parsed with <c>CityGML.Create.CityModel</c>, their <c>CityGML.Query.Reference</c> sets intersected, and the intersection shuffled with a per-sheet seed; candidates are taken until the county's pool (quota times <see cref="lodComparison_CandidateMultiplier"/>) is full or <see cref="lodComparison_MaxSheetsParsed"/> sheets were parsed. The same inputs always draw the same sample.</para>
        /// <para>The pool is classified through the deployed WebAPI only for the 2D general function - one <c>gis/administrativeareal2d/administrativeareal2Dreferencesbyadministrativearealtype</c> call resolves each panel county code to its administrative part id(s), then one read-only <c>gis/Building2D/itemsbyreferences</c> POST per part; the 3D model comparison itself never touches the WebAPI. The final quota is selected from the seeded pool against the residential share (<see cref="lodComparison_ResidentialShare"/>), a class short in the pool being topped up and counted. Without the WebAPI the fact fails loudly naming the endpoint: the class stratum is issue scope.</para>
        /// <para>The drawn sample is test-execution output and lands in the reports directory; the commit step copies the reviewed file to <c>DiGi.Test/files/LoDComparisonSample.json</c>, which <see cref="BuildingModel_LodSample_Integrity"/>, <see cref="BuildingModel_LodSample_Verify"/> and <see cref="BuildingModel_LodComparisonBenchmark"/> read.</para>
        /// <para>Long test (classify by measurement): runs when DIGI_TEST_MAX_DURATION is Long.</para>
        /// </summary>
        [LongFact]
        public async Task BuildingModel_LodSample_Draw()
        {
            Assembly assembly = Assembly.GetExecutingAssembly();

            Dictionary<string, string>? settings = LodComparison_Settings(assembly);
            if (settings is null)
            {
                return;
            }

            List<string> counties = LodComparison_Codes(settings);
            int quota = LodComparison_Quota(settings);
            int pool = quota * lodComparison_CandidateMultiplier;
            int perSheet = (pool + lodComparison_SheetsPerCounty - 1) / lodComparison_SheetsPerCounty;
            int residentialTarget = (int)Math.Ceiling(quota * lodComparison_ResidentialShare);
            int nonResidentialTarget = quota - residentialTarget;
            string webApiUrl = settings.TryGetValue("WebApiUrl", out string? webApiUrl_Temp) && !string.IsNullOrWhiteSpace(webApiUrl_Temp) ? webApiUrl_Temp! : lodComparison_WebApiUrl;

            string directory_Reports = Core.xUnit.Query.ReportsDirectory(assembly)!;

            using HttpClient httpClient = new();

            Dictionary<string, List<int>>? countyIds = await LodComparison_CountyIdsAsync(httpClient, webApiUrl, counties, lodComparison_RetryCount, lodComparison_RetryDelay);
            Assert.True(countyIds != null, $"The county part ids could not be read from {webApiUrl} (gis/administrativeareal2d/administrativeareal2Dreferencesbyadministrativearealtype) after {lodComparison_RetryCount.ToString(CultureInfo.InvariantCulture)} attempts - the class stratum is issue scope, so the draw fails loudly.");

            List<JsonObject> records = [];
            List<string> censusLines =
            [
                "# LoD comparison draw census (DiGi.GIS.Analytical#22).",
                "# Sheet keys are entry file names without folder, lower-cased; only keys present in all five releases are walked. Pool = quota x candidate multiplier; the final quota is selected from the seeded pool against the residential share.",
                "# county alignedSheets parsedSheets poolExtractFail crsSuspect poolResidential poolNonResidential poolUnknown selectedResidential selectedNonResidential classShortfall selected",
            ];
            List<string> shortfalls = [];
            int count_CrsSuspect = 0;
            int count_ExtractFail = 0;

            string[] sourcePaths = new string[lodComparison_ReleasePaths.Length];
            (LOD? LOD, int? Year)[] lODs = new (LOD?, int?)[lodComparison_ReleasePaths.Length];
            for (int i = 0; i < lodComparison_ReleasePaths.Length; i++)
            {
                sourcePaths[i] = Path.Combine(lodComparison_ReleasePaths[i], "{0}.zip");
                lODs[i] = LodComparison_LodYear(i);
            }

            foreach (string county in counties)
            {
                int seed_Stratum = unchecked((lodComparison_Seed * 397) + int.Parse(county, CultureInfo.InvariantCulture));

                string[] paths_Zip = new string[lodComparison_ReleasePaths.Length];
                ZipArchive[] zipArchives = new ZipArchive[lodComparison_ReleasePaths.Length];
                try
                {
                    for (int i = 0; i < lodComparison_ReleasePaths.Length; i++)
                    {
                        paths_Zip[i] = Path.Combine(settings["ModeleDirectory"], lodComparison_ReleasePaths[i], county + ".zip");
                        Assert.True(File.Exists(paths_Zip[i]), $"Panel county archive not found: {paths_Zip[i]}");
                        zipArchives[i] = ZipFile.OpenRead(paths_Zip[i]);
                    }

                    Dictionary<string, string>[] entryNames = new Dictionary<string, string>[lodComparison_ReleasePaths.Length];
                    for (int i = 0; i < lodComparison_ReleasePaths.Length; i++)
                    {
                        entryNames[i] = [];
                        foreach (ZipArchiveEntry zipArchiveEntry in zipArchives[i].Entries)
                        {
                            if (!zipArchiveEntry.FullName.EndsWith(".gml", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            string key = LodComparison_SheetKey(zipArchiveEntry.FullName);
                            Assert.False(entryNames[i].ContainsKey(key), $"Duplicate sheet key '{key}' in {paths_Zip[i]} - the case-insensitive sheet match would be ambiguous; resolve it before drawing.");
                            entryNames[i][key] = zipArchiveEntry.FullName;
                        }
                    }

                    List<string> aligned = [.. entryNames[0].Keys];
                    for (int i = 1; i < entryNames.Length; i++)
                    {
                        aligned.RemoveAll(x => !entryNames[i].ContainsKey(x));
                    }

                    aligned.Sort(StringComparer.Ordinal);
                    LodComparison_Shuffle(aligned, new Random(seed_Stratum));

                    List<JsonObject> candidates = [];
                    int parsedSheets = 0;
                    int extractFail = 0;
                    int crsSuspect = 0;

                    foreach (string key in aligned)
                    {
                        if (candidates.Count >= pool || parsedSheets >= lodComparison_MaxSheetsParsed)
                        {
                            break;
                        }

                        parsedSheets++;

                        Dictionary<string, Building>?[] maps = new Dictionary<string, Building>?[lodComparison_ReleasePaths.Length];
                        bool sheetUsable = true;
                        for (int i = 0; i < lodComparison_ReleasePaths.Length; i++)
                        {
                            maps[i] = LodComparison_Buildings(zipArchives[i], entryNames[i][key], lODs[i].LOD, lODs[i].Year);
                            if (maps[i] is null)
                            {
                                sheetUsable = false;
                                break;
                            }
                        }

                        if (!sheetUsable)
                        {
                            continue;
                        }

                        List<string> common = [.. maps[0]!.Keys];
                        for (int i = 1; i < maps.Length; i++)
                        {
                            common.RemoveAll(x => !maps[i]!.ContainsKey(x));
                        }

                        common.Sort(StringComparer.Ordinal);
                        LodComparison_Shuffle(common, new Random(unchecked(seed_Stratum + parsedSheets)));

                        int taken = 0;
                        foreach (string reference in common)
                        {
                            if (candidates.Count >= pool || taken >= perSheet)
                            {
                                break;
                            }

                            Building[] buildings = new Building[lodComparison_ReleasePaths.Length];
                            for (int i = 0; i < lodComparison_ReleasePaths.Length; i++)
                            {
                                buildings[i] = maps[i]![reference];
                            }

                            JsonObject?[] scalars = new JsonObject?[lodComparison_ReleasePaths.Length];
                            bool usable = true;
                            for (int i = 0; i < lodComparison_ReleasePaths.Length; i++)
                            {
                                scalars[i] = LodComparison_Scalars(buildings[i], Core.Constants.Tolerance.Distance);
                                if (scalars[i] is null)
                                {
                                    usable = false;
                                    break;
                                }
                            }

                            if (!usable)
                            {
                                extractFail++;
                                continue;
                            }

                            Point3D? centroid = CityGML.Query.BoundingBox(buildings[0])?.GetCentroid();
                            if (centroid is null)
                            {
                                extractFail++;
                                continue;
                            }

                            if (centroid.X < lodComparison_CrsMin || centroid.X > lodComparison_CrsMax || centroid.Y < lodComparison_CrsMin || centroid.Y > lodComparison_CrsMax)
                            {
                                count_CrsSuspect++;
                                crsSuspect++;
                                continue;
                            }

                            JsonObject sources = [];
                            for (int i = 0; i < lodComparison_ReleasePaths.Length; i++)
                            {
                                sources[lodComparison_ReleaseNames[i]] = string.Format(CultureInfo.InvariantCulture, sourcePaths[i], county) + "!" + entryNames[i][key];
                            }

                            JsonObject loD1 = [];
                            JsonObject loD2 = [];
                            for (int i = 0; i < lodComparison_ReleasePaths.Length; i++)
                            {
                                if (i < 4)
                                {
                                    loD1[lodComparison_ReleaseNames[i]] = scalars[i]!.DeepClone();
                                }
                                else
                                {
                                    loD2 = scalars[i]!;
                                }
                            }

                            candidates.Add(new JsonObject
                            {
                                ["Reference"] = reference,
                                ["County"] = county,
                                ["Class"] = "Unknown",
                                ["Easting"] = centroid.X,
                                ["Northing"] = centroid.Y,
                                ["Sources"] = sources,
                                ["LoD1"] = loD1,
                                ["LoD2"] = loD2,
                            });

                            taken++;
                        }
                    }

                    count_ExtractFail += extractFail;

                    // Class stratification: read-only 2D general function through the deployed WebAPI (the 3D comparison stays off the WebAPI).
                    List<int> partIds = countyIds!.TryGetValue(county, out List<int>? partIds_Temp) && partIds_Temp is not null ? partIds_Temp : [];
                    Assert.True(partIds.Count > 0, $"No administrative part found for county code {county} - the class stratum is issue scope.");

                    Dictionary<string, string> classes = [];
                    foreach (int partId in partIds)
                    {
                        Dictionary<string, string>? classes_Temp = await LodComparison_ClassifyAsync(httpClient, webApiUrl, partId, candidates.ConvertAll(x => x["Reference"]!.GetValue<string>()), lodComparison_RetryCount, lodComparison_RetryDelay);
                        Assert.True(classes_Temp != null, $"The building classes could not be read from {webApiUrl} (gis/Building2D/itemsbyreferences, countyid {partId.ToString(CultureInfo.InvariantCulture)}) after {lodComparison_RetryCount.ToString(CultureInfo.InvariantCulture)} attempts - the class stratum is issue scope, so the draw fails loudly.");
                        foreach (KeyValuePair<string, string> pair in classes_Temp!)
                        {
                            if (!classes.ContainsKey(pair.Key))
                            {
                                classes[pair.Key] = pair.Value;
                            }
                        }
                    }

                    foreach (JsonObject candidate in candidates)
                    {
                        string reference = candidate["Reference"]!.GetValue<string>();
                        candidate["Class"] = classes.TryGetValue(reference, out string? clazz) ? clazz : "Unknown";
                    }

                    List<JsonObject> selected = LodComparison_Select(candidates, quota, residentialTarget, nonResidentialTarget);
                    if (selected.Count < quota)
                    {
                        shortfalls.Add($"{county} selected {selected.Count.ToString(CultureInfo.InvariantCulture)} of {quota.ToString(CultureInfo.InvariantCulture)}");
                    }

                    int poolResidential = candidates.Count(x => x["Class"]!.GetValue<string>() == "Residential");
                    int poolNonResidential = candidates.Count(x => x["Class"]!.GetValue<string>() == "NonResidential");
                    int poolUnknown = candidates.Count - poolResidential - poolNonResidential;
                    int selectedResidential = selected.Count(x => x["Class"]!.GetValue<string>() == "Residential");
                    int selectedNonResidential = selected.Count(x => x["Class"]!.GetValue<string>() == "NonResidential");

                    censusLines.Add(string.Join(' ',
                        county,
                        "aligned=" + aligned.Count.ToString(CultureInfo.InvariantCulture),
                        "parsed=" + parsedSheets.ToString(CultureInfo.InvariantCulture),
                        "extractFail=" + extractFail.ToString(CultureInfo.InvariantCulture),
                        "crsSuspect=" + crsSuspect.ToString(CultureInfo.InvariantCulture),
                        "poolResidential=" + poolResidential.ToString(CultureInfo.InvariantCulture),
                        "poolNonResidential=" + poolNonResidential.ToString(CultureInfo.InvariantCulture),
                        "poolUnknown=" + poolUnknown.ToString(CultureInfo.InvariantCulture),
                        "selectedResidential=" + selectedResidential.ToString(CultureInfo.InvariantCulture),
                        "selectedNonResidential=" + selectedNonResidential.ToString(CultureInfo.InvariantCulture),
                        "classShortfall=" + ((residentialTarget - selectedResidential > 0 ? residentialTarget - selectedResidential : 0) + (nonResidentialTarget - selectedNonResidential > 0 ? nonResidentialTarget - selectedNonResidential : 0)).ToString(CultureInfo.InvariantCulture),
                        "selected=" + selected.Count.ToString(CultureInfo.InvariantCulture)));

                    records.AddRange(selected);
                }
                finally
                {
                    foreach (ZipArchive? zipArchive in zipArchives)
                    {
                        zipArchive?.Dispose();
                    }
                }
            }

            JsonArray jsonArray_Counties = [];
            counties.ForEach(x => jsonArray_Counties.Add(x));

            JsonArray jsonArray_Records = [];
            records.ForEach(x => jsonArray_Records.Add(x));

            JsonObject sample = new()
            {
                ["Description"] = "LoD1 vs LoD2 common-sample benchmark (DiGi.GIS.Analytical#22). Drawn from the local Geoportal Modele 3D mirror: references present in all five releases of a panel county, measured per release into the LoD1/LoD2 scalar objects (MinZ, MaxZ, BBoxArea, RoofMinZ, RoofMaxZ, RoofArea, Volume, Footprint as a serialized PolygonalFace2D; null where the measure does not exist), Sources mapping each release to <mirror-relative zip>!<gml entry>, Class from the building_2d general function read through the deployed WebAPI. Drawn to user files/reports/ and committed to DiGi.Test/files/ after review.",
                ["Seed"] = lodComparison_Seed,
                ["DrawnUtc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                ["BuildingsPerCounty"] = quota,
                ["Counties"] = jsonArray_Counties,
                ["Records"] = jsonArray_Records,
            };

            // The fixture holds serialized PolygonalFace2D nodes (DiGi's customized JsonValue), which need a resolver on custom options.
            File.WriteAllText(Path.Combine(directory_Reports, lodComparison_FixtureName), sample.ToJsonString(new JsonSerializerOptions { WriteIndented = true, TypeInfoResolver = new DefaultJsonTypeInfoResolver() }));
            File.WriteAllLines(Path.Combine(directory_Reports, "LoDComparison_Draw_Census.txt"), censusLines);
            File.WriteAllLines(Path.Combine(directory_Reports, "LoDComparison_Draw_Diff.txt"), LodComparison_Diff(LodComparison_SampleJson(assembly), records));

            // The guards run after the reports so a red run keeps its evidence.
            Assert.True(shortfalls.Count == 0, $"Sample shortfall in {shortfalls.Count.ToString(CultureInfo.InvariantCulture)} counties: {string.Join(", ", shortfalls)} - raise MaxSheetsParsed, lower the quota or widen the panel.");
            Assert.True(count_CrsSuspect == 0, $"The draw found {count_CrsSuspect.ToString(CultureInfo.InvariantCulture)} candidates outside the PL-1992 range {lodComparison_CrsMin.ToString(CultureInfo.InvariantCulture)}-{lodComparison_CrsMax.ToString(CultureInfo.InvariantCulture)} m - see the census report.");
            Assert.Equal(counties.Count * quota, records.Count);
            Assert.True(records.Any(x => x["Class"]!.GetValue<string>() == "Residential") && records.Any(x => x["Class"]!.GetValue<string>() == "NonResidential"), "The final sample holds no residential or no non-residential building - the class stratification is issue scope; check the census and the WebAPI response.");
        }

        /// <summary>
        /// Guards the committed sample fixture <c>DiGi.Test/files/LoDComparisonSample.json</c>: at least 200 pairs per LoD1 release, at least 8 counties, no duplicate <c>(County, Reference)</c> pair, every record carrying all five sources and all four LoD1 releases, both classes present, and every coordinate inside the PL-1992 range. Reference: DiGi.GIS.Analytical#22.
        /// <para>Structural only - it reads the fixture and touches no archive and no network, so it runs in every default Short/Medium pass while the draw, verify and benchmark facts are longer.</para>
        /// <para>Short test: runs when DIGI_TEST_MAX_DURATION is Short, Medium (the default) or Long.</para>
        /// </summary>
        [Fact]
        public void BuildingModel_LodSample_Integrity()
        {
            Assembly assembly = Assembly.GetExecutingAssembly();

            JsonObject? sample = LodComparison_SampleJson(assembly);
            Assert.NotNull(sample);

            JsonArray? jsonArray_Records = sample!["Records"] as JsonArray;
            Assert.NotNull(jsonArray_Records);
            Assert.NotEmpty(jsonArray_Records!);

            HashSet<string> keys = [];
            HashSet<string> counties = [];
            int count_Residential = 0;
            int count_NonResidential = 0;

            foreach (JsonNode? jsonNode in jsonArray_Records!)
            {
                JsonObject? record = jsonNode as JsonObject;
                Assert.NotNull(record);

                string? reference = record!["Reference"]?.GetValue<string>();
                string? county = record["County"]?.GetValue<string>();
                string? clazz = record["Class"]?.GetValue<string>();
                Assert.False(string.IsNullOrWhiteSpace(reference));
                Assert.False(string.IsNullOrWhiteSpace(county));
                Assert.True(clazz == "Residential" || clazz == "NonResidential" || clazz == "Unknown", $"Unexpected class '{clazz}'");

                Assert.True(keys.Add(county + "|" + reference), $"Duplicate record ({county}, {reference})");

                counties.Add(county!);

                if (clazz == "Residential")
                {
                    count_Residential++;
                }
                else if (clazz == "NonResidential")
                {
                    count_NonResidential++;
                }

                double easting = record["Easting"]!.GetValue<double>();
                double northing = record["Northing"]!.GetValue<double>();
                Assert.True(easting >= lodComparison_CrsMin && easting <= lodComparison_CrsMax && northing >= lodComparison_CrsMin && northing <= lodComparison_CrsMax, $"Record ({county}, {reference}) sits outside the PL-1992 range");

                JsonObject? sources = record["Sources"] as JsonObject;
                Assert.NotNull(sources);
                foreach (string releaseName in lodComparison_ReleaseNames)
                {
                    Assert.False(string.IsNullOrWhiteSpace(sources![releaseName]?.GetValue<string>()), $"Record ({county}, {reference}) has no source for {releaseName}");
                }

                JsonObject? loD1 = record["LoD1"] as JsonObject;
                Assert.NotNull(loD1);
                foreach (string pairRelease in lodComparison_PairReleases)
                {
                    Assert.True(loD1![pairRelease] as JsonObject != null, $"Record ({county}, {reference}) has no {pairRelease} model");
                }

                Assert.True(record["LoD2"] as JsonObject != null, $"Record ({county}, {reference}) has no LoD2 model");
            }

            foreach (string pairRelease in lodComparison_PairReleases)
            {
                int count = jsonArray_Records.Count(x => (x as JsonObject)?["LoD1"] is JsonObject loD1 && loD1[pairRelease] is JsonObject);
                Assert.True(count >= 200, $"{pairRelease} holds {count.ToString(CultureInfo.InvariantCulture)} pairs, the benchmark requires at least 200");
            }

            Assert.True(counties.Count >= 8, $"The fixture spans {counties.Count.ToString(CultureInfo.InvariantCulture)} counties, the panel requires at least 8");
            Assert.True(count_Residential > 0 && count_NonResidential > 0, $"The fixture classes are residential={count_Residential.ToString(CultureInfo.InvariantCulture)} nonResidential={count_NonResidential.ToString(CultureInfo.InvariantCulture)}; both classes are issue scope");
        }

        /// <summary>
        /// Re-parses every sheet named in the committed sample fixture and asserts the stored scalars still reproduce: <c>MinZ</c>, <c>MaxZ</c>, <c>RoofMinZ</c>, <c>RoofMaxZ</c> within <c>Core.Constants.Tolerance.Distance</c>, <c>RoofArea</c> and <c>Volume</c> within a part-per-million relative tolerance, and the footprint area and centroid within tolerance. Reference: DiGi.GIS.Analytical#22.
        /// <para>Conf and archive guarded like <see cref="BuildingModel_LodSample_Draw"/>: without <c>user files/DiGi.GIS.Analytical_LodComparisonBenchmark.conf</c> the fact returns without asserting anything. It catches a stale fixture after a Geoportal data refresh or a change to a measure helper.</para>
        /// <para>Medium test (classify by measurement): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public void BuildingModel_LodSample_Verify()
        {
            Assembly assembly = Assembly.GetExecutingAssembly();

            Dictionary<string, string>? settings = LodComparison_Settings(assembly);
            if (settings is null)
            {
                return;
            }

            JsonObject? sample = LodComparison_SampleJson(assembly);
            Assert.NotNull(sample);

            JsonArray? jsonArray_Records = sample!["Records"] as JsonArray;
            Assert.NotNull(jsonArray_Records);

            double tolerance = Core.Constants.Tolerance.Distance;

            // Group the (zip, entry, release) sources so each sheet is parsed once.
            Dictionary<string, Dictionary<string, (LOD? LOD, int? Year)>> entries = [];
            foreach (JsonNode? jsonNode in jsonArray_Records!)
            {
                JsonObject? record = jsonNode as JsonObject;
                JsonObject? sources = record?["Sources"] as JsonObject;
                if (record is null || sources is null)
                {
                    continue;
                }

                for (int i = 0; i < lodComparison_ReleaseNames.Length; i++)
                {
                    string? source = sources[lodComparison_ReleaseNames[i]]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(source))
                    {
                        continue;
                    }

                    int index = source!.IndexOf('!');
                    Assert.True(index > 0, $"Malformed source '{source}'");
                    string path_Zip = source.Substring(0, index);
                    string entryName = source.Substring(index + 1);

                    if (!entries.TryGetValue(path_Zip, out Dictionary<string, (LOD? LOD, int? Year)>? entries_Temp))
                    {
                        entries_Temp = [];
                        entries[path_Zip] = entries_Temp;
                    }

                    entries_Temp[entryName] = LodComparison_LodYear(i);
                }
            }

            Dictionary<string, Dictionary<string, Dictionary<string, Building>>> parsed = [];
            foreach (KeyValuePair<string, Dictionary<string, (LOD? LOD, int? Year)>> pair_Zip in entries)
            {
                string path_Zip = Path.Combine(settings["ModeleDirectory"], pair_Zip.Key);
                Assert.True(File.Exists(path_Zip), $"Fixture source archive not found: {path_Zip}");

                using ZipArchive zipArchive = ZipFile.OpenRead(path_Zip);
                Dictionary<string, Dictionary<string, Building>> entries_Temp = [];
                foreach (KeyValuePair<string, (LOD? LOD, int? Year)> pair_Entry in pair_Zip.Value)
                {
                    Dictionary<string, Building>? buildings = LodComparison_Buildings(zipArchive, pair_Entry.Key, pair_Entry.Value.LOD, pair_Entry.Value.Year);
                    Assert.True(buildings != null, $"Fixture source entry no longer parses: {pair_Zip.Key}!{pair_Entry.Key}");
                    entries_Temp[pair_Entry.Key] = buildings!;
                }

                parsed[pair_Zip.Key] = entries_Temp;
            }

            foreach (JsonNode? jsonNode in jsonArray_Records)
            {
                JsonObject? record = jsonNode as JsonObject;
                Assert.NotNull(record);

                string reference = record!["Reference"]!.GetValue<string>();
                string county = record["County"]!.GetValue<string>();

                JsonObject? sources = record["Sources"] as JsonObject;
                JsonObject? loD1 = record["LoD1"] as JsonObject;
                JsonObject? loD2 = record["LoD2"] as JsonObject;
                Assert.NotNull(sources);
                Assert.NotNull(loD1);
                Assert.NotNull(loD2);

                for (int i = 0; i < lodComparison_ReleaseNames.Length; i++)
                {
                    string releaseName = lodComparison_ReleaseNames[i];
                    string source = sources![releaseName]!.GetValue<string>();
                    int index = source.IndexOf('!');
                    string path_Zip = source.Substring(0, index);
                    string entryName = source.Substring(index + 1);

                    Building? building = parsed[path_Zip][entryName].TryGetValue(reference, out Building? building_Temp) ? building_Temp : null;
                    Assert.True(building != null, $"Fixture reference {county}/{reference} no longer found in {source}");

                    JsonObject? stored = i < 4 ? (loD1![releaseName] as JsonObject) : loD2;
                    Assert.NotNull(stored);

                    JsonObject? scalars_Recomputed = LodComparison_Scalars(building!, Core.Constants.Tolerance.Distance);
                    Assert.NotNull(scalars_Recomputed);

                    LodComparison_AssertScalar(stored!, scalars_Recomputed!, "MinZ", tolerance, county, reference, releaseName);
                    LodComparison_AssertScalar(stored!, scalars_Recomputed!, "MaxZ", tolerance, county, reference, releaseName);
                    LodComparison_AssertScalarRelative(stored!, scalars_Recomputed!, "BBoxArea", county, reference, releaseName);
                    LodComparison_AssertScalar(stored!, scalars_Recomputed!, "RoofMinZ", tolerance, county, reference, releaseName);
                    LodComparison_AssertScalar(stored!, scalars_Recomputed!, "RoofMaxZ", tolerance, county, reference, releaseName);
                    LodComparison_AssertScalarRelative(stored!, scalars_Recomputed!, "RoofArea", county, reference, releaseName);
                    LodComparison_AssertScalarRelative(stored!, scalars_Recomputed!, "Volume", county, reference, releaseName);

                    PolygonalFace2D? footprint_Stored = LodComparison_Footprint(stored);
                    PolygonalFace2D? footprint_Recomputed = LodComparison_Footprint(scalars_Recomputed);
                    Assert.True((footprint_Stored is null) == (footprint_Recomputed is null), $"Fixture {releaseName} footprint presence drifted for {county}/{reference}: stored {(footprint_Stored is null ? "null" : "present")}, recomputed {(footprint_Recomputed is null ? "null" : "present")}");
                    if (footprint_Stored != null && footprint_Recomputed != null)
                    {
                        double area_Stored = footprint_Stored.GetArea();
                        double area_Recomputed = footprint_Recomputed.GetArea();
                        Assert.True(Math.Abs(area_Stored - area_Recomputed) <= Math.Max(tolerance, 1e-6 * Math.Abs(area_Recomputed)), $"Fixture {releaseName} footprint area drifted for {county}/{reference}: stored {LodComparison_Invariant(area_Stored)}, recomputed {LodComparison_Invariant(area_Recomputed)}");

                        Point2D? centroid_Stored = footprint_Stored.GetBoundingBox()?.GetCentroid();
                        Point2D? centroid_Recomputed = footprint_Recomputed.GetBoundingBox()?.GetCentroid();
                        Assert.True(centroid_Stored != null && centroid_Recomputed != null);
                        Assert.True(Math.Abs(centroid_Stored!.X - centroid_Recomputed!.X) <= tolerance && Math.Abs(centroid_Stored.Y - centroid_Recomputed.Y) <= tolerance, $"Fixture {releaseName} footprint centroid drifted for {county}/{reference}");
                    }
                }
            }
        }

        /// <summary>
        /// Asserts one stored scalar equals its recomputed value within an absolute tolerance, naming the record and release in the failure message; the presence (null vs value) must match as well.
        /// </summary>
        /// <param name="stored">The stored scalar object.</param>
        /// <param name="recomputed">The recomputed scalar object.</param>
        /// <param name="key">The scalar field name.</param>
        /// <param name="tolerance">The absolute tolerance.</param>
        /// <param name="county">The county, for the failure message.</param>
        /// <param name="reference">The reference, for the failure message.</param>
        /// <param name="releaseName">The release, for the failure message.</param>
        private static void LodComparison_AssertScalar(JsonObject stored, JsonObject recomputed, string key, double tolerance, string county, string reference, string releaseName)
        {
            double? stored_Value = LodComparison_Value(stored, key);
            double? recomputed_Value = LodComparison_Value(recomputed, key);
            Assert.True((stored_Value is null) == (recomputed_Value is null), $"Fixture {releaseName} {key} presence drifted for {county}/{reference}: stored {(stored_Value is null ? "null" : LodComparison_Invariant(stored_Value.Value))}, recomputed {(recomputed_Value is null ? "null" : LodComparison_Invariant(recomputed_Value.Value))}");
            if (stored_Value is null)
            {
                return;
            }

            Assert.True(Math.Abs(stored_Value.Value - recomputed_Value!.Value) <= tolerance, $"Fixture {releaseName} {key} drifted for {county}/{reference}: stored {LodComparison_Invariant(stored_Value.Value)}, recomputed {LodComparison_Invariant(recomputed_Value.Value)}");
        }

        /// <summary>
        /// Asserts one stored scalar equals its recomputed value within a part-per-million relative tolerance (floored at one unit), naming the record and release in the failure message; the presence (null vs value) must match as well.
        /// </summary>
        /// <param name="stored">The stored scalar object.</param>
        /// <param name="recomputed">The recomputed scalar object.</param>
        /// <param name="key">The scalar field name.</param>
        /// <param name="county">The county, for the failure message.</param>
        /// <param name="reference">The reference, for the failure message.</param>
        /// <param name="releaseName">The release, for the failure message.</param>
        private static void LodComparison_AssertScalarRelative(JsonObject stored, JsonObject recomputed, string key, string county, string reference, string releaseName)
        {
            double? stored_Value = LodComparison_Value(stored, key);
            double? recomputed_Value = LodComparison_Value(recomputed, key);
            Assert.True((stored_Value is null) == (recomputed_Value is null), $"Fixture {releaseName} {key} presence drifted for {county}/{reference}: stored {(stored_Value is null ? "null" : LodComparison_Invariant(stored_Value.Value))}, recomputed {(recomputed_Value is null ? "null" : LodComparison_Invariant(recomputed_Value.Value))}");
            if (stored_Value is null)
            {
                return;
            }

            double scale = Math.Max(1.0, Math.Abs(recomputed_Value!.Value));
            Assert.True(Math.Abs(stored_Value.Value - recomputed_Value.Value) <= 1e-6 * scale, $"Fixture {releaseName} {key} drifted for {county}/{reference}: stored {LodComparison_Invariant(stored_Value.Value)}, recomputed {LodComparison_Invariant(recomputed_Value.Value)}");
        }

        /// <summary>
        /// Runs the LoD1 vs LoD2 benchmark over the committed sample fixture and writes the deliverables to <c>user files/reports/</c>: the row-level <c>LoDComparisonBenchmark.tsv</c> for the publications project and the stratum tables of <c>LoDComparison_Summary.md</c>. Reference: DiGi.GIS.Analytical#22.
        /// <para>No conf, no network, no mirror - it reads <c>DiGi.Test/files/LoDComparisonSample.json</c> via <c>Core.xUnit.Query.FilePath</c> and runs anywhere. Per pair (LoD1 release x LoD2 of the same reference) it derives: the three height deltas (LoD1 block height minus LoD2 eaves, ridge and volume-equivalent mean height, all above each model's own base), the roof-area delta and ratio (LoD1 flat roof = footprint), the footprint IoU and area difference from the stored rings, and the base-elevation difference. Every number is InvariantCulture.</para>
        /// <para>A row is excluded from a measure exactly when an input the measure needs is flagged: <c>CrsSuspect</c> excludes everything, <c>NoRoof</c> the roof-based heights and areas, <c>OpenShell</c> and <c>ImplausibleVolume</c> the volume-equivalent height, <c>DegenerateFootprint</c> the overlap and footprint-fed areas, <c>IoUFailed</c> the IoU only; <c>ClassUnknown</c> is informational. Flagged counts are reported per stratum, never silently dropped. Statistics per stratum: n, mean, median, standard deviation, min, p05, p95, max, signed mean (bias) with its 95% confidence interval - descriptives only, no p-values (Struktura_artykulow rule 6).</para>
        /// <para>Short test (classify by measurement): runs when DIGI_TEST_MAX_DURATION is Short, Medium (the default) or Long.</para>
        /// </summary>
        [Fact]
        public void BuildingModel_LodComparisonBenchmark()
        {
            Assembly assembly = Assembly.GetExecutingAssembly();

            JsonObject? sample = LodComparison_SampleJson(assembly);
            Assert.NotNull(sample);

            JsonArray? jsonArray_Records = sample!["Records"] as JsonArray;
            Assert.NotNull(jsonArray_Records);

            // Structural checks first, so a fixture problem is named before any statistic is reported.
            int count_Records = jsonArray_Records!.Count;
            Assert.True(count_Records >= 200, $"The fixture holds {count_Records.ToString(CultureInfo.InvariantCulture)} records, the benchmark requires at least 200");

            Dictionary<string, Dictionary<string, List<double>>> values = [];
            Dictionary<string, Dictionary<string, int>> flags = [];
            Dictionary<string, int> rows = [];
            foreach (string pairRelease in lodComparison_PairReleases)
            {
                values[pairRelease] = [];
                foreach (string measure in lodComparison_Measures)
                {
                    values[pairRelease][measure] = [];
                }

                flags[pairRelease] = [];
                foreach (string flag in lodComparison_Flags)
                {
                    flags[pairRelease][flag] = 0;
                }

                rows[pairRelease] = 0;
            }

            Dictionary<string, List<double>> countyValues = [];
            Dictionary<string, List<double>> classValues = [];

            List<string> tsvLines = ["Reference\tCounty\tClass\tRelease\tBlockHeight\tEaves\tRidge\tVolEqHeight\tDzBlockEaves\tDzBlockRidge\tDzBlockVolEq\tRoofAreaLoD1\tRoofAreaLoD2\tDzRoofArea\tRoofAreaRatio\tFootprintIoU\tDzFootprintArea\tBaseDz\tFlags"];

            foreach (JsonNode? jsonNode in jsonArray_Records)
            {
                JsonObject? record = jsonNode as JsonObject;
                Assert.NotNull(record);

                string reference = record!["Reference"]!.GetValue<string>();
                string county = record["County"]!.GetValue<string>();
                string clazz = record["Class"]!.GetValue<string>();

                JsonObject? loD1 = record["LoD1"] as JsonObject;
                JsonObject? loD2 = record["LoD2"] as JsonObject;
                Assert.NotNull(loD1);
                Assert.NotNull(loD2);

                List<string> flags_Record = [];
                if (clazz == "Unknown")
                {
                    flags_Record.Add("ClassUnknown");
                }

                double easting = record["Easting"]!.GetValue<double>();
                double northing = record["Northing"]!.GetValue<double>();
                bool crsSuspect = easting < lodComparison_CrsMin || easting > lodComparison_CrsMax || northing < lodComparison_CrsMin || northing > lodComparison_CrsMax;
                if (crsSuspect)
                {
                    flags_Record.Add("CrsSuspect");
                }

                double? minZ_LoD2 = LodComparison_Value(loD2, "MinZ");
                double? maxZ_LoD2 = LodComparison_Value(loD2, "MaxZ");
                double? bboxArea_LoD2 = LodComparison_Value(loD2, "BBoxArea");
                double? roofMinZ = LodComparison_Value(loD2, "RoofMinZ");
                double? roofMaxZ = LodComparison_Value(loD2, "RoofMaxZ");
                double? roofArea_LoD2 = LodComparison_Value(loD2, "RoofArea");
                double? volume_LoD2 = LodComparison_Value(loD2, "Volume");
                PolygonalFace2D? footprint_LoD2 = LodComparison_Footprint(loD2);

                if (roofMinZ is null || roofMaxZ is null || roofArea_LoD2 is null)
                {
                    flags_Record.Add("NoRoof");
                }

                if (volume_LoD2 is null || volume_LoD2 <= 0)
                {
                    flags_Record.Add("OpenShell");
                }

                if (footprint_LoD2 is null)
                {
                    flags_Record.Add("DegenerateFootprint");
                }

                double area_LoD2 = 0;
                if (footprint_LoD2 != null)
                {
                    area_LoD2 = footprint_LoD2.GetArea();
                    if (area_LoD2 <= lodComparison_FootprintAreaMin)
                    {
                        flags_Record.Add("DegenerateFootprint");
                        footprint_LoD2 = null;
                    }
                }

                // Volume-equivalent height, guarded: any solid inside its bounding box has volume <= bbox height x
                // bbox area, so volEq <= (MaxZ - MinZ) x BBoxArea / footprint. A shell that passed the closure ladder
                // but carries inverted or overlapping faces (measured on this sample: mean heights of 89867 m and
                // 17332 m) blows through that bound and is flagged ImplausibleVolume instead of poisoning the stratum.
                double? volEq_Record = null;
                if (volume_LoD2 is not null && volume_LoD2 > 0 && area_LoD2 > lodComparison_FootprintAreaMin)
                {
                    double candidate = volume_LoD2.Value / area_LoD2;
                    double? bound = maxZ_LoD2 is null || minZ_LoD2 is null || bboxArea_LoD2 is null ? null : ((maxZ_LoD2.Value - minZ_LoD2.Value) * bboxArea_LoD2.Value) / area_LoD2;
                    if (bound is not null && candidate > bound * 1.001)
                    {
                        flags_Record.Add("ImplausibleVolume");
                    }
                    else
                    {
                        volEq_Record = candidate;
                    }
                }

                foreach (string pairRelease in lodComparison_PairReleases)
                {
                    JsonObject? side = loD1![pairRelease] as JsonObject;
                    Assert.NotNull(side);

                    double? minZ_LoD1 = LodComparison_Value(side, "MinZ");
                    double? maxZ_LoD1 = LodComparison_Value(side, "MaxZ");
                    PolygonalFace2D? footprint_LoD1 = LodComparison_Footprint(side);
                    double? area_LoD1 = null;
                    if (footprint_LoD1 != null)
                    {
                        double area_Temp = footprint_LoD1.GetArea();
                        area_LoD1 = area_Temp > lodComparison_FootprintAreaMin ? area_Temp : null;
                        if (area_LoD1 is null)
                        {
                            footprint_LoD1 = null;
                        }
                    }

                    List<string> flags_Pair = [.. flags_Record];
                    if (footprint_LoD1 is null)
                    {
                        flags_Pair.Add("DegenerateFootprint");
                    }

                    double? baseDz = crsSuspect || minZ_LoD1 is null || minZ_LoD2 is null ? null : minZ_LoD1.Value - minZ_LoD2.Value;

                    bool noRoof = roofMinZ is null || roofMaxZ is null || roofArea_LoD2 is null;
                    bool degFootprint = footprint_LoD1 is null || footprint_LoD2 is null;
                    double? blockHeight = minZ_LoD1 is null || maxZ_LoD1 is null || minZ_LoD2 is null ? null : maxZ_LoD1.Value - minZ_LoD1.Value;
                    double? eaves = noRoof || minZ_LoD2 is null ? null : roofMinZ!.Value - minZ_LoD2.Value;
                    double? ridge = noRoof || minZ_LoD2 is null ? null : roofMaxZ!.Value - minZ_LoD2.Value;
                    double? volEq = volEq_Record;

                    double? dzEaves = blockHeight is null || eaves is null ? null : blockHeight.Value - eaves.Value;
                    double? dzRidge = blockHeight is null || ridge is null ? null : blockHeight.Value - ridge.Value;
                    double? dzVolEq = blockHeight is null || volEq is null ? null : blockHeight.Value - volEq.Value;

                    double? roofArea_LoD1 = area_LoD1;
                    double? roofAreaDz = noRoof || degFootprint ? null : roofArea_LoD2!.Value - roofArea_LoD1!.Value;
                    double? roofRatio = noRoof || degFootprint || roofArea_LoD1 <= 0 ? null : roofArea_LoD2!.Value / roofArea_LoD1!.Value;

                    double? iou = null;
                    double? footprintAreaDz = null;
                    if (!degFootprint)
                    {
                        footprintAreaDz = area_LoD2 - area_LoD1;
                        List<PolygonalFace2D>? intersection = Geometry.Planar.Query.Intersection(footprint_LoD1!, footprint_LoD2!);
                        if (intersection is null)
                        {
                            flags_Pair.Add("IoUFailed");
                        }
                        else
                        {
                            double interArea = 0;
                            foreach (PolygonalFace2D polygonalFace2D in intersection)
                            {
                                interArea += polygonalFace2D.GetArea();
                            }

                            double unionArea = area_LoD1!.Value + area_LoD2 - interArea;
                            if (unionArea > lodComparison_FootprintAreaMin)
                            {
                                iou = interArea / unionArea;
                                Assert.True(iou >= -1e-9 && iou <= 1.0 + 1e-9, $"IoU out of range for {county}/{reference} {pairRelease}: {LodComparison_Invariant(iou.Value)}");
                            }
                        }
                    }

                    rows[pairRelease]++;
                    foreach (string flag in flags_Pair.Distinct())
                    {
                        flags[pairRelease][flag]++;
                    }

                    Add(values[pairRelease], "DzBlockEaves", crsSuspect ? null : dzEaves);
                    Add(values[pairRelease], "DzBlockRidge", crsSuspect ? null : dzRidge);
                    Add(values[pairRelease], "DzBlockVolEq", crsSuspect ? null : dzVolEq);
                    Add(values[pairRelease], "RoofAreaDz", crsSuspect ? null : roofAreaDz);
                    Add(values[pairRelease], "RoofAreaRatio", crsSuspect ? null : roofRatio);
                    Add(values[pairRelease], "FootprintIoU", crsSuspect || iou is null ? null : Math.Min(1.0, Math.Max(0.0, iou.Value)));
                    Add(values[pairRelease], "FootprintAreaDz", crsSuspect ? null : footprintAreaDz);
                    Add(values[pairRelease], "BaseDz", baseDz);

                    if (!crsSuspect)
                    {
                        Add(countyValues, county, baseDz);
                        Add(countyValues, county + "|IoU", iou);
                        Add(countyValues, county + "|RoofRatio", roofRatio);
                        Add(countyValues, county + "|DzVolEq", dzVolEq);
                        Add(classValues, clazz + "|BaseDz", baseDz);
                        Add(classValues, clazz + "|IoU", iou);
                        Add(classValues, clazz + "|RoofRatio", roofRatio);
                        Add(classValues, clazz + "|DzVolEq", dzVolEq);
                    }

                    tsvLines.Add(string.Join('\t',
                        reference,
                        county,
                        clazz,
                        pairRelease,
                        Tsv(blockHeight),
                        Tsv(eaves),
                        Tsv(ridge),
                        Tsv(volEq),
                        Tsv(dzEaves),
                        Tsv(dzRidge),
                        Tsv(dzVolEq),
                        Tsv(roofArea_LoD1),
                        Tsv(noRoof ? null : roofArea_LoD2),
                        Tsv(roofAreaDz),
                        Tsv(roofRatio),
                        Tsv(iou),
                        Tsv(footprintAreaDz),
                        Tsv(baseDz),
                        flags_Pair.Count == 0 ? string.Empty : string.Join(';', flags_Pair.Distinct())));
                }
            }

            Assert.Equal(count_Records * lodComparison_PairReleases.Length, tsvLines.Count - 1);

            string? path_Fixture = Core.xUnit.Query.FilePath(assembly, lodComparison_FixtureName);
            string hash_Fixture = path_Fixture == null || !File.Exists(path_Fixture) ? "unknown" : System.Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path_Fixture))).ToLowerInvariant();

            StringBuilder stringBuilder = new();
            stringBuilder.AppendLine("# LoD1 vs LoD2 on a common sample of buildings - benchmark summary (DiGi.GIS.Analytical#22)");
            stringBuilder.AppendLine();
            stringBuilder.AppendLine(FormattableString.Invariant($"generated_utc={DateTime.UtcNow:yyyy-MM-dd'T'HH:mm:ss'Z'} seed={lodComparison_Seed} fixture_sha256={hash_Fixture}"));
            stringBuilder.AppendLine(FormattableString.Invariant($"records={count_Records} pairs={rows.Values.Sum()}"));
            stringBuilder.AppendLine();
            stringBuilder.AppendLine("Heights are above each model's own base (MinZ); the base-elevation difference is its own measure. LoD1 block height = MaxZ - MinZ of the LoD1 bounding box; eaves/ridge = min/max vertex Z of the LoD2 roof surfaces above the LoD2 base; volume-equivalent mean height = LoD2 volume / LoD2 footprint area (volume only over shells closing on the closing-tolerance ladder). LoD1 flat roof = its footprint; roof ratio = LoD2 roof area / LoD1 footprint. IoU is computed from the stored footprint rings (|A n B| / (|A| + |B| - |A n B|)). A row enters a measure only when the inputs that measure needs are unflagged; flag counts below are per pair stratum. ImplausibleVolume marks a shell whose volume-equivalent height exceeds the bounding-box bound (MaxZ - MinZ) x BBoxArea / footprint - a mesh that closes but carries inverted or overlapping faces - and excludes only the volume-equivalent measures.");
            stringBuilder.AppendLine();
            stringBuilder.AppendLine("p05/p95 are nearest-rank (index ceil(p * n)); the 95% CI is the signed mean +/- 1.96 * s / sqrt(n) with the sample standard deviation.");

            foreach (string pairRelease in lodComparison_PairReleases)
            {
                stringBuilder.AppendLine();
                stringBuilder.AppendLine(CultureInfo.CurrentCulture, $"## {pairRelease} x LoD2 (n = {rows[pairRelease].ToString(CultureInfo.InvariantCulture)} pairs)");
                stringBuilder.AppendLine();
                stringBuilder.AppendLine("| Measure | n | mean | median | SD | min | p05 | p95 | max | bias (signed mean) | CI low | CI high |");
                stringBuilder.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
                foreach (string measure in lodComparison_Measures)
                {
                    (int N, double Mean, double Median, double Deviation, double Min, double P05, double P95, double Max, double Bias, double CiLow, double CiHigh) stats = LodComparison_Stats(values[pairRelease][measure]);
                    stringBuilder.AppendLine(CultureInfo.CurrentCulture, $"| {measure} | {stats.N.ToString(CultureInfo.InvariantCulture)} | {LodComparison_Text(stats.Mean)} | {LodComparison_Text(stats.Median)} | {LodComparison_Text(stats.Deviation)} | {LodComparison_Text(stats.Min)} | {LodComparison_Text(stats.P05)} | {LodComparison_Text(stats.P95)} | {LodComparison_Text(stats.Max)} | {LodComparison_Text(stats.Bias)} | {LodComparison_Text(stats.CiLow)} | {LodComparison_Text(stats.CiHigh)} |");
                }

                stringBuilder.AppendLine();
                stringBuilder.AppendLine("| Flag | rows |");
                stringBuilder.AppendLine("|---|---:|");
                foreach (string flag in lodComparison_Flags)
                {
                    stringBuilder.AppendLine(CultureInfo.CurrentCulture, $"| {flag} | {flags[pairRelease][flag].ToString(CultureInfo.InvariantCulture)} |");
                }
            }

            stringBuilder.AppendLine();
            stringBuilder.AppendLine("## Per county (pooled over releases)");
            stringBuilder.AppendLine();
            stringBuilder.AppendLine("| County | n BaseDz | mean BaseDz | n IoU | mean IoU | n RoofRatio | mean RoofRatio | n DzVolEq | mean DzVolEq |");
            stringBuilder.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|");
            foreach (string county in jsonArray_Records.Select(x => (x as JsonObject)?["County"]?.GetValue<string>()).Where(x => x != null).Select(x => x!).Distinct().OrderBy(x => x, StringComparer.Ordinal))
            {
                stringBuilder.AppendLine(CultureInfo.CurrentCulture, $"| {county} | {Count(countyValues, county!)} | {Mean(countyValues, county!)} | {Count(countyValues, county! + "|IoU")} | {Mean(countyValues, county! + "|IoU")} | {Count(countyValues, county! + "|RoofRatio")} | {Mean(countyValues, county! + "|RoofRatio")} | {Count(countyValues, county! + "|DzVolEq")} | {Mean(countyValues, county! + "|DzVolEq")} |");
            }

            stringBuilder.AppendLine();
            stringBuilder.AppendLine("## Per class (pooled over releases)");
            stringBuilder.AppendLine();
            stringBuilder.AppendLine("| Class | n BaseDz | mean BaseDz | n IoU | mean IoU | n RoofRatio | mean RoofRatio | n DzVolEq | mean DzVolEq |");
            stringBuilder.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|");
            foreach (string clazz in new[] { "Residential", "NonResidential", "Unknown" })
            {
                stringBuilder.AppendLine(CultureInfo.CurrentCulture, $"| {clazz} | {Count(classValues, clazz + "|BaseDz")} | {Mean(classValues, clazz + "|BaseDz")} | {Count(classValues, clazz + "|IoU")} | {Mean(classValues, clazz + "|IoU")} | {Count(classValues, clazz + "|RoofRatio")} | {Mean(classValues, clazz + "|RoofRatio")} | {Count(classValues, clazz + "|DzVolEq")} | {Mean(classValues, clazz + "|DzVolEq")} |");
            }

            stringBuilder.AppendLine();
            stringBuilder.AppendLine("## Footprint IoU distribution (pairs)");
            stringBuilder.AppendLine();
            stringBuilder.Append("| Release | ");
            for (int i = 0; i < lodComparison_IouBinEdges.Length; i++)
            {
                stringBuilder.Append('[').Append(LodComparison_Text(i == 0 ? 0 : lodComparison_IouBinEdges[i - 1])).Append(", ").Append(LodComparison_Text(lodComparison_IouBinEdges[i])).Append(") | ");
            }

            stringBuilder.Append('[').Append(LodComparison_Text(lodComparison_IouBinEdges[^1])).Append(", 1) | =1 |");
            stringBuilder.AppendLine();
            stringBuilder.Append("|---|");
            for (int i = 0; i < lodComparison_IouBinEdges.Length + 2; i++)
            {
                stringBuilder.Append("---:|");
            }

            stringBuilder.AppendLine();
            foreach (string pairRelease in lodComparison_PairReleases)
            {
                stringBuilder.Append("| ").Append(pairRelease).Append(" | ");
                AppendIouBins(stringBuilder, values[pairRelease]["FootprintIoU"]);
                stringBuilder.AppendLine();
            }

            stringBuilder.AppendLine();
            stringBuilder.AppendLine("## Roof-area ratio distribution (LoD2 / LoD1, pairs)");
            stringBuilder.AppendLine();
            stringBuilder.Append("| Release | <1 | ");
            for (int i = 1; i < lodComparison_RatioBinEdges.Length; i++)
            {
                stringBuilder.Append('[').Append(LodComparison_Text(lodComparison_RatioBinEdges[i - 1])).Append(", ").Append(LodComparison_Text(lodComparison_RatioBinEdges[i])).Append(") | ");
            }

            stringBuilder.Append(">= ").Append(LodComparison_Text(lodComparison_RatioBinEdges[^1])).Append(" |");
            stringBuilder.AppendLine();
            stringBuilder.Append("|---|");
            for (int i = 0; i < lodComparison_RatioBinEdges.Length + 1; i++)
            {
                stringBuilder.Append("---:|");
            }

            stringBuilder.AppendLine();
            foreach (string pairRelease in lodComparison_PairReleases)
            {
                stringBuilder.Append("| ").Append(pairRelease).Append(" | ");
                AppendRatioBins(stringBuilder, values[pairRelease]["RoofAreaRatio"]);
                stringBuilder.AppendLine();
            }

            string directory_Reports = Core.xUnit.Query.ReportsDirectory(assembly)!;
            File.WriteAllLines(Path.Combine(directory_Reports, "LoDComparisonBenchmark.tsv"), tsvLines);
            File.WriteAllText(Path.Combine(directory_Reports, "LoDComparison_Summary.md"), stringBuilder.ToString());

            // Bounds pinned after the first measured runs (2026-12-15, Debug, the fact run alone): every stratum's
            // means sat inside these ranges - DzBlockEaves 2.30-2.36, DzBlockRidge -1.70..-1.64, DzBlockVolEq
            // 0.09-0.15 (n = 188 after the ImplausibleVolume guard), RoofAreaRatio 1.24-1.26, FootprintIoU
            // 0.91-0.96, BaseDz 0.04-0.24, ImplausibleVolume 12 rows per stratum. The ranges carry a wide guard
            // band for Geoportal data revisions, tight enough to notice a regression; measure the distribution
            // before tightening them (Coding - Performance.md §3).
            foreach (string pairRelease in lodComparison_PairReleases)
            {
                Assert.NotNull(MeanValue(values[pairRelease], "DzBlockEaves"));
                Assert.InRange(MeanValue(values[pairRelease], "DzBlockEaves")!.Value, 1.5, 3.5);
                Assert.InRange(MeanValue(values[pairRelease], "DzBlockRidge")!.Value, -2.5, -1.0);
                Assert.InRange(MeanValue(values[pairRelease], "DzBlockVolEq")!.Value, -1.0, 1.0);
                Assert.InRange(MeanValue(values[pairRelease], "RoofAreaRatio")!.Value, 0.9, 2.0);
                Assert.InRange(MeanValue(values[pairRelease], "FootprintIoU")!.Value, 0.85, 1.0);
                Assert.InRange(MeanValue(values[pairRelease], "BaseDz")!.Value, -0.1, 0.5);
                Assert.True(flags[pairRelease]["ImplausibleVolume"] <= 25, $"{pairRelease} flagged {flags[pairRelease]["ImplausibleVolume"].ToString(CultureInfo.InvariantCulture)} ImplausibleVolume rows, the pinned bound is 25 (measured 12 on 2026-12-15)");
            }

            static void Add(Dictionary<string, List<double>> dictionary, string key, double? value)
            {
                if (value is null)
                {
                    return;
                }

                if (!dictionary.TryGetValue(key, out List<double>? list))
                {
                    list = [];
                    dictionary[key] = list;
                }

                list.Add(value.Value);
            }

            static string Tsv(double? value) => value is null ? string.Empty : LodComparison_Invariant(value.Value);

            static double? MeanValue(Dictionary<string, List<double>> dictionary, string key) => dictionary.TryGetValue(key, out List<double>? list) && list.Count > 0 ? list.Average() : null;

            static string Count(Dictionary<string, List<double>> dictionary, string key) => dictionary.TryGetValue(key, out List<double>? list) ? list.Count.ToString(CultureInfo.InvariantCulture) : "0";

            static string Mean(Dictionary<string, List<double>> dictionary, string key) => dictionary.TryGetValue(key, out List<double>? list) && list.Count > 0 ? LodComparison_Text(list.Average()) : "-";

            static void AppendIouBins(StringBuilder target, List<double> ious)
            {
                int[] bins = new int[lodComparison_IouBinEdges.Length + 2];
                foreach (double iou_Temp in ious)
                {
                    if (iou_Temp >= 1.0 - 1e-9)
                    {
                        bins[^1]++;
                        continue;
                    }

                    int bin = 0;
                    while (bin < lodComparison_IouBinEdges.Length && iou_Temp >= lodComparison_IouBinEdges[bin])
                    {
                        bin++;
                    }

                    bins[bin]++;
                }

                int total = ious.Count;
                for (int i = 0; i < bins.Length; i++)
                {
                    double share = total == 0 ? 0 : 100.0 * bins[i] / total;
                    target.Append(bins[i].ToString(CultureInfo.InvariantCulture)).Append(" (").Append(share.ToString("0.#", CultureInfo.InvariantCulture)).Append("%) | ");
                }
            }

            static void AppendRatioBins(StringBuilder target, List<double> ratios)
            {
                int[] bins = new int[lodComparison_RatioBinEdges.Length + 1];
                foreach (double ratio_Temp in ratios)
                {
                    if (ratio_Temp < 1.0)
                    {
                        bins[0]++;
                        continue;
                    }

                    int bin = 1;
                    while (bin < lodComparison_RatioBinEdges.Length && ratio_Temp >= lodComparison_RatioBinEdges[bin])
                    {
                        bin++;
                    }

                    if (ratio_Temp >= lodComparison_RatioBinEdges[^1])
                    {
                        bin = bins.Length - 1;
                    }

                    bins[bin]++;
                }

                int total = ratios.Count;
                for (int i = 0; i < bins.Length; i++)
                {
                    double share = total == 0 ? 0 : 100.0 * bins[i] / total;
                    target.Append(bins[i].ToString(CultureInfo.InvariantCulture)).Append(" (").Append(share.ToString("0.#", CultureInfo.InvariantCulture)).Append("%) | ");
                }
            }
        }

        /// <summary>
        /// Checks every measure of the benchmark against hand-computed values on a fixture pair committed to <c>DiGi.Test/files/</c>: one real LoD1 block and one real LoD2 gabled model of the same reference (county 2802, sheet N-34-52-C-b-4-4, reference <c>1F7379DA-3131-9954-E053-CA2BA8C0B928</c>), plus two synthetic rectangles whose IoU is arithmetic by hand. Reference: DiGi.GIS.Analytical#22.
        /// <para>The expected literals are independent of DiGi: shoelace/Newell/divergence arithmetic over the raw GML coordinates, performed outside this repository before the fact was written; the comments on each assertion show the arithmetic.</para>
        /// <para>Short test: runs when DIGI_TEST_MAX_DURATION is Short, Medium (the default) or Long.</para>
        /// </summary>
        [Fact]
        public void BuildingModel_LodMeasures_FixturePair()
        {
            Assembly assembly = Assembly.GetExecutingAssembly();

            string? path_LoD1 = Core.xUnit.Query.FilePath(assembly, "LoDComparison_LoD1Block.gml");
            string? path_LoD2 = Core.xUnit.Query.FilePath(assembly, "LoDComparison_LoD2Gabled.gml");
            Assert.False(string.IsNullOrWhiteSpace(path_LoD1), "LoDComparison_LoD1Block.gml fixture missing");
            Assert.False(string.IsNullOrWhiteSpace(path_LoD2), "LoDComparison_LoD2Gabled.gml fixture missing");

            CityModel? cityModel_LoD1 = CityGML.Create.CityModel(path_LoD1!, LOD.LOD1, 2024);
            CityModel? cityModel_LoD2 = CityGML.Create.CityModel(path_LoD2!, LOD.LOD2, null);
            Assert.NotNull(cityModel_LoD1);
            Assert.NotNull(cityModel_LoD2);

            Building? building_LoD1 = cityModel_LoD1!.Buildings?.SingleOrDefault();
            Building? building_LoD2 = cityModel_LoD2!.Buildings?.SingleOrDefault();
            Assert.NotNull(building_LoD1);
            Assert.NotNull(building_LoD2);

            const string reference = "1F7379DA-3131-9954-E053-CA2BA8C0B928";
            Assert.Equal(reference, CityGML.Query.Reference(building_LoD1));
            Assert.Equal(reference, CityGML.Query.Reference(building_LoD2));

            JsonObject? scalars_LoD1 = LodComparison_Scalars(building_LoD1!, Core.Constants.Tolerance.Distance);
            JsonObject? scalars_LoD2 = LodComparison_Scalars(building_LoD2!, Core.Constants.Tolerance.Distance);
            Assert.NotNull(scalars_LoD1);
            Assert.NotNull(scalars_LoD2);

            // LoD1 block: bottom z = 1.34, top z = 5.025 (the two z levels of the six stored faces) -> block height 5.025 - 1.34 = 3.685.
            double minZ_LoD1 = LodComparison_Value(scalars_LoD1!, "MinZ")!.Value;
            double maxZ_LoD1 = LodComparison_Value(scalars_LoD1!, "MaxZ")!.Value;
            Assert.Equal(1.34, minZ_LoD1, 9);
            Assert.Equal(5.025, maxZ_LoD1, 9);
            double blockHeight = maxZ_LoD1 - minZ_LoD1;
            Assert.Equal(3.685, blockHeight, 9);

            // Footprint: shoelace over the four translated corners (7.08,0.29) (0.76,7.75) (4.87,11.27) (11.18,3.80):
            // |54.6496 - 29.1773 - 107.4926 - 23.6618| / 2 = 52.841064453125. Both sides carry the same four corners.
            PolygonalFace2D? footprint_LoD1 = LodComparison_Footprint(scalars_LoD1);
            PolygonalFace2D? footprint_LoD2 = LodComparison_Footprint(scalars_LoD2);
            Assert.NotNull(footprint_LoD1);
            Assert.NotNull(footprint_LoD2);
            double area_LoD1 = footprint_LoD1!.GetArea();
            double area_LoD2 = footprint_LoD2!.GetArea();
            Assert.Equal(52.841064453125, area_LoD1, 6);
            Assert.Equal(52.841064453125, area_LoD2, 6);

            // LoD2: ground flat at z = 1.16 -> base 1.16; roof vertices span 2.00 (eaves) to 7.99 (ridge):
            // eaves above base 2.00 - 1.16 = 0.84, ridge above base 7.99 - 1.16 = 6.83.
            // The roof quad is not exactly planar (its ridge and eaves edges are not parallel in 3D), so DiGi's
            // plane fit moves its vertices by a residual measured at 3.8e-5 m on this fixture; every roof-derived
            // expectation below therefore carries a 1e-3 guard band instead of decimal-place rounding, while the
            // exactly-planar values (box faces, ground, footprints) keep their exact precision.
            double roofTolerance = 1e-3;

            double minZ_LoD2 = LodComparison_Value(scalars_LoD2!, "MinZ")!.Value;
            Assert.Equal(1.16, minZ_LoD2, 9);
            double roofMinZ = LodComparison_Value(scalars_LoD2!, "RoofMinZ")!.Value;
            double roofMaxZ = LodComparison_Value(scalars_LoD2!, "RoofMaxZ")!.Value;
            double eaves = roofMinZ - minZ_LoD2;
            double ridge = roofMaxZ - minZ_LoD2;
            Assert.True(Math.Abs(roofMinZ - 2.0) <= roofTolerance, $"RoofMinZ {LodComparison_Invariant(roofMinZ)} not within {LodComparison_Invariant(roofTolerance)} of the raw GML 2.0");
            Assert.True(Math.Abs(roofMaxZ - 7.99) <= roofTolerance, $"RoofMaxZ {LodComparison_Invariant(roofMaxZ)} not within {LodComparison_Invariant(roofTolerance)} of the raw GML 7.99");
            Assert.True(Math.Abs(eaves - 0.84) <= roofTolerance, $"eaves {LodComparison_Invariant(eaves)} not within {LodComparison_Invariant(roofTolerance)} of 0.84");
            Assert.True(Math.Abs(ridge - 6.83) <= roofTolerance, $"ridge {LodComparison_Invariant(ridge)} not within {LodComparison_Invariant(roofTolerance)} of 6.83");

            // Roof area: Newell's formula over the two stored quads, 123.98226777636543 in total; roof ratio = 123.98226777636543 / 52.841064453125 = 2.346324190466477.
            double roofArea_LoD2 = LodComparison_Value(scalars_LoD2!, "RoofArea")!.Value;
            Assert.True(Math.Abs(roofArea_LoD2 - 123.98226777636543) <= 1e-3, $"RoofArea {LodComparison_Invariant(roofArea_LoD2)} not within 1e-3 of 123.98226777636543");
            Assert.True(Math.Abs((roofArea_LoD2 / area_LoD1) - 2.346324190466477) <= 1e-3, $"roof ratio {LodComparison_Invariant(roofArea_LoD2 / area_LoD1)} not within 1e-3 of 2.346324190466477");

            // Volume: divergence-theorem sum over the seven stored faces = -207.7869198845001 (inward winding), absolute 207.7869198845001;
            // volume-equivalent mean height = 207.7869198845001 / 52.841064453125 = 3.9323000404132027.
            double volume = LodComparison_Value(scalars_LoD2!, "Volume")!.Value;
            Assert.True(Math.Abs(volume - 207.7869198845001) <= 1e-2, $"Volume {LodComparison_Invariant(volume)} not within 1e-2 of 207.7869198845001");
            double volEq = volume / area_LoD2;
            Assert.True(Math.Abs(volEq - 3.9323000404132027) <= 1e-3, $"volume-equivalent height {LodComparison_Invariant(volEq)} not within 1e-3 of 3.9323000404132027");

            // Base-elevation difference: 1.34 - 1.16 = 0.18.
            double baseDz = minZ_LoD1 - minZ_LoD2;
            Assert.Equal(0.18, baseDz, 9);

            // Height deltas against the LoD1 block: 3.685 - 0.84 = 2.845, 3.685 - 6.83 = -3.145, 3.685 - 3.9323000404132027 = -0.2473000404132027.
            Assert.True(Math.Abs((blockHeight - eaves) - 2.845) <= roofTolerance, $"block-eaves {LodComparison_Invariant(blockHeight - eaves)} not within {LodComparison_Invariant(roofTolerance)} of 2.845");
            Assert.True(Math.Abs((blockHeight - ridge) - -3.145) <= roofTolerance, $"block-ridge {LodComparison_Invariant(blockHeight - ridge)} not within {LodComparison_Invariant(roofTolerance)} of -3.145");
            Assert.True(Math.Abs((blockHeight - volEq) - -0.2473000404132027) <= 1e-3, $"block-volEq {LodComparison_Invariant(blockHeight - volEq)} not within 1e-3 of -0.2473000404132027");

            // The two footprints carry the same four corners, so the IoU is exactly 1.
            List<PolygonalFace2D>? intersection_Real = Geometry.Planar.Query.Intersection(footprint_LoD1, footprint_LoD2);
            Assert.NotNull(intersection_Real);
            double interArea_Real = intersection_Real!.Sum(x => x.GetArea());
            double iou_Real = interArea_Real / (area_LoD1 + area_LoD2 - interArea_Real);
            Assert.Equal(1.0, iou_Real, 9);

            // Structural invariant of the gabled pair: eaves <= volume-equivalent height <= ridge.
            Assert.True(eaves <= volEq && volEq <= ridge, $"invariant broken: eaves {eaves}, volEq {volEq}, ridge {ridge}");

            // Synthetic IoU cases, hand-computed: two 10 x 8 rectangles, the second shifted +2 in x.
            // Identical: 80 / (80 + 80 - 80) = 1. Shifted: intersection 8 x 8 = 64, union 160 - 64 = 96, IoU = 64 / 96 = 0.6666666666666666.
            PolygonalFace2D? rectangle_A = Geometry.Planar.Create.PolygonalFace2D(new Point2D(0, 0), new Point2D(10, 0), new Point2D(10, 8), new Point2D(0, 8));
            PolygonalFace2D? rectangle_B = Geometry.Planar.Create.PolygonalFace2D(new Point2D(2, 0), new Point2D(12, 0), new Point2D(12, 8), new Point2D(2, 8));
            Assert.NotNull(rectangle_A);
            Assert.NotNull(rectangle_B);

            double iou_Identical = Iou(rectangle_A!, rectangle_A!);
            Assert.Equal(1.0, iou_Identical, 9);

            double iou_Shifted = Iou(rectangle_A!, rectangle_B!);
            Assert.Equal(0.6666666666666666, iou_Shifted, 9);

            static double Iou(PolygonalFace2D polygonalFace2D_1, PolygonalFace2D polygonalFace2D_2)
            {
                List<PolygonalFace2D>? intersection = Geometry.Planar.Query.Intersection(polygonalFace2D_1, polygonalFace2D_2);
                Assert.NotNull(intersection);
                double interArea = intersection!.Sum(x => x.GetArea());
                double area_1 = polygonalFace2D_1.GetArea();
                double area_2 = polygonalFace2D_2.GetArea();
                return interArea / (area_1 + area_2 - interArea);
            }
        }

        /// <summary>
        /// Reads <c>user files/DiGi.GIS.Analytical_LodComparisonBenchmark.conf</c> (<c>ModeleDirectory</c>, optional <c>Counties</c>, optional <c>BuildingsPerCounty</c>, optional <c>WebApiUrl</c>) and returns its settings, or null when the file or the directory it names is missing, so the facts using it return without drawing anything.
        /// </summary>
        /// <param name="assembly">The test assembly.</param>
        /// <returns>The settings, or null.</returns>
        private static Dictionary<string, string>? LodComparison_Settings(Assembly assembly)
        {
            string? directory_UserFiles = Core.xUnit.Query.UserFilesDirectory(assembly);
            if (string.IsNullOrWhiteSpace(directory_UserFiles))
            {
                return null;
            }

            string path_Configuration = Path.Combine(directory_UserFiles!, lodComparison_ConfName);
            if (!File.Exists(path_Configuration))
            {
                return null;
            }

            Dictionary<string, string> result = [];
            foreach (string line in File.ReadAllLines(path_Configuration))
            {
                if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
                {
                    continue;
                }

                int index = line.IndexOf('=');
                if (index <= 0)
                {
                    continue;
                }

                result[line.Substring(0, index).Trim()] = line.Substring(index + 1).Trim();
            }

            if (!result.TryGetValue("ModeleDirectory", out string? directory_Modele) || !Directory.Exists(directory_Modele))
            {
                return null;
            }

            return result;
        }

        /// <summary>
        /// Returns the county codes of the <c>Counties</c> setting, or the default panel when the setting is absent, without duplicates.
        /// </summary>
        /// <param name="settings">The settings of <see cref="LodComparison_Settings"/>.</param>
        /// <returns>The county codes.</returns>
        private static List<string> LodComparison_Codes(Dictionary<string, string> settings)
        {
            if (!settings.TryGetValue("Counties", out string? counties) || string.IsNullOrWhiteSpace(counties))
            {
                return [.. lodComparison_Counties];
            }

            return [.. counties!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct()];
        }

        /// <summary>
        /// Returns the <c>BuildingsPerCounty</c> setting, or the default quota when the setting is absent.
        /// </summary>
        /// <param name="settings">The settings of <see cref="LodComparison_Settings"/>.</param>
        /// <returns>The number of common references drawn per county.</returns>
        private static int LodComparison_Quota(Dictionary<string, string> settings)
        {
            if (settings.TryGetValue("BuildingsPerCounty", out string? buildingsPerCounty) && int.TryParse(buildingsPerCounty, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result) && result > 0)
            {
                return result;
            }

            return lodComparison_BuildingsPerCounty;
        }

        /// <summary>
        /// Returns the level of detail and year stamped on the city model of a release index, exactly as deriving them from the archive path would (<c>LOD1\2019</c> is LoD1 2019, <c>LOD2</c> is LoD2 with no year), so the draw and the verify parse the sheets the same way.
        /// </summary>
        /// <param name="releaseIndex">The index into <see cref="lodComparison_ReleasePaths"/>.</param>
        /// <returns>The level of detail and year.</returns>
        private static (LOD? LOD, int? Year) LodComparison_LodYear(int releaseIndex)
        {
            return releaseIndex switch
            {
                0 => (LOD.LOD1, (int?)2019),
                1 => (LOD.LOD1, (int?)2021),
                2 => (LOD.LOD1, (int?)2022),
                3 => (LOD.LOD1, (int?)2024),
                _ => (LOD.LOD2, (int?)null),
            };
        }

        /// <summary>
        /// Reduces a zip entry name to the sheet key used to align the releases: the file name without its folder, lower-cased (LoD2 packages entries under <c>Modele_3D/</c> and writes sheet letters upper-case where LoD1 writes them lower-case).
        /// </summary>
        /// <param name="entryName">The full entry name inside the archive.</param>
        /// <returns>The sheet key.</returns>
        private static string LodComparison_SheetKey(string entryName)
        {
            int index = entryName.LastIndexOf('/');
            string name = index < 0 ? entryName : entryName.Substring(index + 1);
            return name.ToLowerInvariant();
        }

        /// <summary>
        /// Parses one map sheet entry into a reference-to-building map keyed on <c>CityGML.Query.Reference</c> (the same key the database's reference column holds), or null when the entry cannot be parsed.
        /// </summary>
        /// <param name="zipArchive">The open county archive.</param>
        /// <param name="entryName">The full entry name of the sheet.</param>
        /// <param name="lOD">The level of detail stamped on the city model.</param>
        /// <param name="year">The year stamped on the city model.</param>
        /// <returns>The map, or null.</returns>
        private static Dictionary<string, Building>? LodComparison_Buildings(ZipArchive? zipArchive, string? entryName, LOD? lOD, int? year)
        {
            if (zipArchive is null || string.IsNullOrWhiteSpace(entryName))
            {
                return null;
            }

            ZipArchiveEntry? zipArchiveEntry = zipArchive.GetEntry(entryName);
            if (zipArchiveEntry is null)
            {
                return null;
            }

            CityModel? cityModel;
            using (Stream stream = zipArchiveEntry.Open())
            {
                cityModel = CityGML.Create.CityModel(stream, lOD, year);
            }

            IEnumerable<Building>? buildings = cityModel?.Buildings;
            if (buildings is null)
            {
                return null;
            }

            Dictionary<string, Building> result = [];
            foreach (Building building in buildings)
            {
                string? reference = CityGML.Query.Reference(building);
                if (string.IsNullOrWhiteSpace(reference) || result.ContainsKey(reference))
                {
                    continue;
                }

                result[reference] = building;
            }

            return result;
        }

        /// <summary>
        /// Extracts the raw scalars one side of a pair is measured from: bounding-box <c>MinZ</c>/<c>MaxZ</c>, the roof-surface vertex range (<c>RoofMinZ</c>/<c>RoofMaxZ</c>) and summed area (<c>RoofArea</c>, null when the model carries no roof surface), the closed-shell <c>Volume</c> (null when the shell does not close on <see cref="lodComparison_ClosingLadder"/>), and the footprint (<c>Footprint</c>, the projected ground surface, or the largest projected face when there is none, null when nothing projects).
        /// </summary>
        /// <param name="building">The CityGML building.</param>
        /// <param name="tolerance">The projection and closure tolerance.</param>
        /// <returns>The scalars, or null when the building has no bounding box.</returns>
        private static JsonObject? LodComparison_Scalars(Building? building, double tolerance)
        {
            BoundingBox3D? boundingBox3D = CityGML.Query.BoundingBox(building);
            if (boundingBox3D is null)
            {
                return null;
            }

            double? roofMinZ = null;
            double? roofMaxZ = null;
            double? roofArea = null;

            IEnumerable<CityGML.Interfaces.ISurface>? surfaces = building?.Surfaces;
            if (surfaces is not null)
            {
                foreach (CityGML.Interfaces.ISurface surface in surfaces)
                {
                    if (surface is not RoofSurface || surface.Geometry is not PolygonalFace3D polygonalFace3D)
                    {
                        continue;
                    }

                    roofArea = (roofArea ?? 0) + polygonalFace3D.GetArea();

                    List<Triangle3D>? triangle3Ds = polygonalFace3D.Triangulate();
                    if (triangle3Ds is null)
                    {
                        continue;
                    }

                    foreach (Triangle3D triangle3D in triangle3Ds)
                    {
                        List<Point3D>? point3Ds = triangle3D.GetPoints();
                        if (point3Ds is null)
                        {
                            continue;
                        }

                        foreach (Point3D point3D in point3Ds)
                        {
                            if (roofMinZ is null || point3D.Z < roofMinZ)
                            {
                                roofMinZ = point3D.Z;
                            }

                            if (roofMaxZ is null || point3D.Z > roofMaxZ)
                            {
                                roofMaxZ = point3D.Z;
                            }
                        }
                    }
                }
            }

            return new JsonObject
            {
                ["MinZ"] = boundingBox3D.Min.Z,
                ["MaxZ"] = boundingBox3D.Max.Z,
                ["BBoxArea"] = (boundingBox3D.Max.X - boundingBox3D.Min.X) * (boundingBox3D.Max.Y - boundingBox3D.Min.Y),
                ["RoofMinZ"] = roofMinZ,
                ["RoofMaxZ"] = roofMaxZ,
                ["RoofArea"] = roofArea,
                ["Volume"] = LodComparison_Volume(building, tolerance),
                ["Footprint"] = LodComparison_Footprint(building, tolerance)?.ToJsonObject(),
            };
        }

        /// <summary>
        /// Projects the building's footprint onto the world Z plane: the first projected <c>GroundSurface</c> when the model carries typed surfaces (the LoD2 case), otherwise the largest projected face (the untyped LoD1 block, whose top and bottom faces both project to the footprint), or null when nothing projects.
        /// </summary>
        /// <param name="building">The CityGML building.</param>
        /// <param name="tolerance">The projection tolerance.</param>
        /// <returns>The footprint, or null.</returns>
        private static PolygonalFace2D? LodComparison_Footprint(Building? building, double tolerance)
        {
            IEnumerable<CityGML.Interfaces.ISurface>? surfaces = building?.Surfaces;
            if (surfaces is null)
            {
                return null;
            }

            Plane plane = Geometry.Spatial.Constants.Plane.WorldZ;

            foreach (CityGML.Interfaces.ISurface surface in surfaces)
            {
                if (surface is not GroundSurface)
                {
                    continue;
                }

                PolygonalFace3D? polygonalFace3D = Geometry.Spatial.Query.Project<PolygonalFace3D>(plane, surface.Geometry, tolerance);
                if (polygonalFace3D is not null && plane.Convert(polygonalFace3D) is PolygonalFace2D polygonalFace2D)
                {
                    return polygonalFace2D;
                }
            }

            PolygonalFace2D? result = null;
            double area_Max = double.MinValue;
            foreach (CityGML.Interfaces.ISurface surface in surfaces)
            {
                PolygonalFace3D? polygonalFace3D = Geometry.Spatial.Query.Project<PolygonalFace3D>(plane, surface.Geometry, tolerance);
                if (polygonalFace3D is null || plane.Convert(polygonalFace3D) is not PolygonalFace2D polygonalFace2D)
                {
                    continue;
                }

                double area = polygonalFace2D.GetArea();
                if (area > area_Max)
                {
                    area_Max = area;
                    result = polygonalFace2D;
                }
            }

            return result;
        }

        /// <summary>
        /// Reads the footprint stored in a fixture scalar object (the serialized <c>Footprint</c> field), or null when it is absent.
        /// </summary>
        /// <param name="jsonObject">The scalar object.</param>
        /// <returns>The footprint, or null.</returns>
        private static PolygonalFace2D? LodComparison_Footprint(JsonObject? jsonObject)
        {
            if (jsonObject?["Footprint"] is not JsonObject jsonObject_Temp)
            {
                return null;
            }

            return new PolygonalFace2D(jsonObject_Temp);
        }

        /// <summary>
        /// Computes the enclosed volume of the building's shell: the polyhedron must close on <see cref="lodComparison_ClosingLadder"/>, then the mesh volume is taken; null (an <c>OpenShell</c> flag) when it does not close or the volume is not a positive finite number.
        /// </summary>
        /// <param name="building">The CityGML building.</param>
        /// <param name="tolerance">The triangulation tolerance.</param>
        /// <returns>The volume, or null.</returns>
        private static double? LodComparison_Volume(Building? building, double tolerance)
        {
            Polyhedron? polyhedron = CityGML.Query.Polyhedron(building);
            if (polyhedron is null)
            {
                return null;
            }

            double? closing = Geometry.Spatial.Query.ClosingTolerance(polyhedron, lodComparison_ClosingLadder);
            if (closing is null)
            {
                return null;
            }

            Mesh3D? mesh3D = Geometry.Spatial.Create.Mesh3D(polyhedron, closing.Value);
            if (mesh3D is null)
            {
                return null;
            }

            double volume = mesh3D.GetVolume();
            if (double.IsNaN(volume) || double.IsInfinity(volume) || volume <= 0)
            {
                return null;
            }

            return volume;
        }

        /// <summary>
        /// Reads the scalar field of a fixture object as a double, or null when the field is absent or JSON null.
        /// </summary>
        /// <param name="jsonObject">The object, possibly null.</param>
        /// <param name="key">The field name.</param>
        /// <returns>The value, or null.</returns>
        private static double? LodComparison_Value(JsonObject? jsonObject, string key)
        {
            JsonNode? jsonNode = jsonObject?[key];
            if (jsonNode is null)
            {
                return null;
            }

            return jsonNode.GetValue<double>();
        }

        /// <summary>
        /// Resolves each panel county code to its administrative part id(s) through the deployed WebAPI, retrying with a doubling delay; null when the endpoint never answers (the caller fails loudly: the class stratum is issue scope).
        /// </summary>
        /// <param name="httpClient">The HTTP client.</param>
        /// <param name="webApiUrl">The base URL of the deployed WebAPI.</param>
        /// <param name="counties">The county codes to resolve.</param>
        /// <param name="retryCount">The number of attempts.</param>
        /// <param name="retryDelay">The delay before the first retry, doubled per attempt.</param>
        /// <returns>Code to part ids, or null.</returns>
        private static async Task<Dictionary<string, List<int>>?> LodComparison_CountyIdsAsync(HttpClient httpClient, string webApiUrl, IEnumerable<string>? counties, int retryCount, TimeSpan retryDelay)
        {
            if (counties is null)
            {
                return null;
            }

            string url = webApiUrl + "/gis/administrativeareal2d/administrativeareal2Dreferencesbyadministrativearealtype?administrativearealtype=2";
            HashSet<string> wanted = [.. counties];

            TimeSpan delay = retryDelay;
            for (int attempt = 0; attempt < retryCount; attempt++)
            {
                if (attempt > 0)
                {
                    await Task.Delay(delay);
                    delay += delay;
                }

                try
                {
                    using HttpResponseMessage httpResponseMessage = await httpClient.GetAsync(url);
                    if (!httpResponseMessage.IsSuccessStatusCode)
                    {
                        continue;
                    }

                    if (JsonNode.Parse(await httpResponseMessage.Content.ReadAsStringAsync()) is not JsonArray jsonArray)
                    {
                        continue;
                    }

                    Dictionary<string, List<int>> result = [];
                    foreach (JsonNode? jsonNode in jsonArray)
                    {
                        if (jsonNode is not JsonObject jsonObject)
                        {
                            continue;
                        }

                        string? code = jsonObject["Code"] is JsonValue codeValue && codeValue.TryGetValue<string>(out string? code_Temp) ? code_Temp : null;
                        if (code is null || !wanted.Contains(code))
                        {
                            continue;
                        }

                        if (jsonObject["Id"] is not JsonValue idValue || !idValue.TryGetValue<int>(out int id))
                        {
                            continue;
                        }

                        if (!result.TryGetValue(code, out List<int>? ids))
                        {
                            ids = [];
                            result[code] = ids;
                        }

                        if (!ids.Contains(id))
                        {
                            ids.Add(id);
                        }
                    }

                    return result;
                }
                catch (Exception)
                {
                    // Transient - retried below, the caller fails loudly when the attempts run out.
                }
            }

            return null;
        }

        /// <summary>
        /// Reads the <c>building_2d</c> general function of the given references through one read-only <c>gis/Building2D/itemsbyreferences</c> POST scoped to a county part, retrying with a doubling delay; null when the endpoint never answers (the caller fails loudly: the class stratum is issue scope). References the answer does not cover are absent from the result and become <c>Unknown</c>.
        /// </summary>
        /// <param name="httpClient">The HTTP client.</param>
        /// <param name="webApiUrl">The base URL of the deployed WebAPI.</param>
        /// <param name="countyId">The administrative part id.</param>
        /// <param name="references">The drawn references.</param>
        /// <param name="retryCount">The number of attempts.</param>
        /// <param name="retryDelay">The delay before the first retry, doubled per attempt.</param>
        /// <returns>Reference to class name (<c>Residential</c>/<c>NonResidential</c>), or null.</returns>
        private static async Task<Dictionary<string, string>?> LodComparison_ClassifyAsync(HttpClient httpClient, string webApiUrl, int countyId, IEnumerable<string>? references, int retryCount, TimeSpan retryDelay)
        {
            if (references is null)
            {
                return null;
            }

            string url = string.Format(CultureInfo.InvariantCulture, "{0}/gis/Building2D/itemsbyreferences?countyid={1}", webApiUrl, countyId);
            string content = new JsonArray(references.Select(x => (JsonNode?)x).ToArray()).ToJsonString();

            TimeSpan delay = retryDelay;
            for (int attempt = 0; attempt < retryCount; attempt++)
            {
                if (attempt > 0)
                {
                    await Task.Delay(delay);
                    delay += delay;
                }

                try
                {
                    using StringContent stringContent = new(content, Encoding.UTF8, "application/json");
                    using HttpResponseMessage httpResponseMessage = await httpClient.PostAsync(url, stringContent);
                    if (!httpResponseMessage.IsSuccessStatusCode)
                    {
                        continue;
                    }

                    if (JsonNode.Parse(await httpResponseMessage.Content.ReadAsStringAsync()) is not JsonArray jsonArray)
                    {
                        continue;
                    }

                    Dictionary<string, string> result = [];
                    foreach (JsonNode? jsonNode in jsonArray)
                    {
                        if (jsonNode is not JsonObject jsonObject)
                        {
                            continue;
                        }

                        string? reference = jsonObject["Reference"] is JsonValue referenceValue && referenceValue.TryGetValue<string>(out string? reference_Temp) ? reference_Temp : null;
                        if (reference is null || string.IsNullOrWhiteSpace(reference))
                        {
                            continue;
                        }

                        if (result.ContainsKey(reference))
                        {
                            continue;
                        }

                        int? value = null;
                        if (jsonObject["BuildingGeneralFunction"] is JsonValue functionValue)
                        {
                            if (functionValue.TryGetValue<int>(out int function))
                            {
                                value = function;
                            }
                            else if (functionValue.TryGetValue<string>(out string? functionText))
                            {
                                if (int.TryParse(functionText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int functionParsed))
                                {
                                    value = functionParsed;
                                }
                                else if (Enum.TryParse(functionText, false, out BuildingGeneralFunction functionNamed))
                                {
                                    value = (int)functionNamed;
                                }
                            }
                        }

                        result[reference] = value is null ? "Unknown" : (BuildingGeneralFunction)value.Value == BuildingGeneralFunction.residential_buildings ? "Residential" : "NonResidential";
                    }

                    return result;
                }
                catch (Exception)
                {
                    // Transient - retried below, the caller fails loudly when the attempts run out.
                }
            }

            return null;
        }

        /// <summary>
        /// Selects the county's final quota from the seeded candidate pool in draw order: first up to the residential and non-residential targets, then a top-up from the remaining candidates whatever their class (a class short in the pool is counted in the census by the caller).
        /// </summary>
        /// <param name="candidates">The classified pool in draw order.</param>
        /// <param name="quota">The number of records to select.</param>
        /// <param name="residentialTarget">The residential target.</param>
        /// <param name="nonResidentialTarget">The non-residential target.</param>
        /// <returns>The selected records, in draw order.</returns>
        private static List<JsonObject> LodComparison_Select(List<JsonObject> candidates, int quota, int residentialTarget, int nonResidentialTarget)
        {
            List<JsonObject> result = [];
            bool[] taken = new bool[candidates.Count];
            int count_Residential = 0;
            int count_NonResidential = 0;

            for (int i = 0; i < candidates.Count && result.Count < quota; i++)
            {
                string clazz = candidates[i]["Class"]!.GetValue<string>();
                if (clazz == "Residential" && count_Residential < residentialTarget)
                {
                    taken[i] = true;
                    result.Add(candidates[i]);
                    count_Residential++;
                }
                else if (clazz == "NonResidential" && count_NonResidential < nonResidentialTarget)
                {
                    taken[i] = true;
                    result.Add(candidates[i]);
                    count_NonResidential++;
                }
            }

            for (int i = 0; i < candidates.Count && result.Count < quota; i++)
            {
                if (taken[i])
                {
                    continue;
                }

                taken[i] = true;
                result.Add(candidates[i]);
            }

            return result;
        }

        /// <summary>
        /// Shuffles a list in place with the Fisher-Yates algorithm, so the same seed over the same order always gives the same permutation.
        /// </summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="values">The list to shuffle.</param>
        /// <param name="random">The seeded generator.</param>
        private static void LodComparison_Shuffle<T>(List<T> values, Random random)
        {
            for (int i = values.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (values[i], values[j]) = (values[j], values[i]);
            }
        }

        /// <summary>
        /// Reads the committed sample fixture, or null when it has not been committed yet.
        /// </summary>
        /// <param name="assembly">The test assembly.</param>
        /// <returns>The fixture, or null.</returns>
        private static JsonObject? LodComparison_SampleJson(Assembly assembly)
        {
            string? path = Core.xUnit.Query.FilePath(assembly, lodComparison_FixtureName);
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return null;
            }

            return JsonNode.Parse(File.ReadAllText(path))?.AsObject();
        }

        /// <summary>
        /// Compares a freshly drawn sample against the committed fixture and lists the missing, extra and changed records. The diff reports; it never fails, because Geoportal revisions and creator changes legitimately move the sample - a human reviews and recommits.
        /// </summary>
        /// <param name="committed">The committed fixture, or null when none exists yet.</param>
        /// <param name="drawn">The freshly drawn records.</param>
        /// <returns>The report lines.</returns>
        private static List<string> LodComparison_Diff(JsonObject? committed, List<JsonObject> drawn)
        {
            List<string> result = ["# LoDComparison sample diff - drawn " + DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)];

            Dictionary<string, JsonObject> drawn_ByKey = [];
            foreach (JsonObject record in drawn)
            {
                drawn_ByKey[record["County"]!.GetValue<string>() + "|" + record["Reference"]!.GetValue<string>()] = record;
            }

            if (committed is null)
            {
                result.Add("No committed fixture yet - review and copy user files/reports/" + lodComparison_FixtureName + " to DiGi.Test/files/" + lodComparison_FixtureName + ".");
                result.Add($"drawn: {drawn_ByKey.Count.ToString(CultureInfo.InvariantCulture)} records");
                return result;
            }

            Dictionary<string, JsonObject> committed_ByKey = [];
            if (committed["Records"] is JsonArray jsonArray)
            {
                foreach (JsonNode? jsonNode in jsonArray)
                {
                    if (jsonNode is JsonObject record)
                    {
                        committed_ByKey[record["County"]!.GetValue<string>() + "|" + record["Reference"]!.GetValue<string>()] = record;
                    }
                }
            }

            result.Add($"committed: {committed_ByKey.Count.ToString(CultureInfo.InvariantCulture)} records, drawn: {drawn_ByKey.Count.ToString(CultureInfo.InvariantCulture)} records");

            List<string> missing = [.. committed_ByKey.Keys.Except(drawn_ByKey.Keys).Order(StringComparer.Ordinal)];
            List<string> extra = [.. drawn_ByKey.Keys.Except(committed_ByKey.Keys).Order(StringComparer.Ordinal)];
            List<string> changed = [];
            foreach (string key in committed_ByKey.Keys.Intersect(drawn_ByKey.Keys).Order(StringComparer.Ordinal))
            {
                JsonObject before = committed_ByKey[key];
                JsonObject after = drawn_ByKey[key];

                bool sourcesDiffer = false;
                if (before["Sources"] is JsonObject sources_Before && after["Sources"] is JsonObject sources_After)
                {
                    foreach (string releaseName in lodComparison_ReleaseNames)
                    {
                        if (sources_Before[releaseName]?.GetValue<string>() != sources_After[releaseName]?.GetValue<string>())
                        {
                            sourcesDiffer = true;
                            break;
                        }
                    }
                }

                double tolerance = Core.Constants.Tolerance.Distance;
                double? minZ_Before = LodComparison_Value(before["LoD2"] as JsonObject, "MinZ");
                double? minZ_After = LodComparison_Value(after["LoD2"] as JsonObject, "MinZ");
                bool minZDiffer = (minZ_Before is null) != (minZ_After is null) || (minZ_Before is not null && Math.Abs(minZ_Before.Value - minZ_After!.Value) > tolerance);

                if (sourcesDiffer || minZDiffer)
                {
                    changed.Add($"{key} LoD2 MinZ {(minZ_Before is null ? "null" : LodComparison_Invariant(minZ_Before.Value))} -> {(minZ_After is null ? "null" : LodComparison_Invariant(minZ_After.Value))}{(sourcesDiffer ? " sources changed" : string.Empty)}");
                }
            }

            result.Add($"missing from draw (committed only): {missing.Count.ToString(CultureInfo.InvariantCulture)}");
            missing.ForEach(x => result.Add("  " + x));
            result.Add($"extra in draw (not committed): {extra.Count.ToString(CultureInfo.InvariantCulture)}");
            extra.ForEach(x => result.Add("  " + x));
            result.Add($"changed (same key, different source or scalar): {changed.Count.ToString(CultureInfo.InvariantCulture)}");
            changed.ForEach(x => result.Add("  " + x));

            return result;
        }

        /// <summary>
        /// Computes the benchmark statistics of a stratum from its values: count, mean, median, sample standard deviation, min, nearest-rank p05 and p95, max, and the signed mean with its 95% confidence interval.
        /// </summary>
        /// <param name="values">The values of the stratum's unflagged rows.</param>
        /// <returns>The statistics; all zeros when the stratum is empty.</returns>
        private static (int N, double Mean, double Median, double Deviation, double Min, double P05, double P95, double Max, double Bias, double CiLow, double CiHigh) LodComparison_Stats(List<double> values)
        {
            int n = values.Count;
            if (n == 0)
            {
                return (0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
            }

            List<double> sorted = [.. values];
            sorted.Sort();

            double mean = values.Average();
            double sum_Squares = values.Sum(x => (x - mean) * (x - mean));
            double deviation = n > 1 ? Math.Sqrt(sum_Squares / (n - 1)) : 0;
            double halfWidth = 1.96 * deviation / Math.Sqrt(n);

            // Nearest-rank percentile: the value at index ceil(p * n) of the ascending list.
            int index_P05 = Math.Clamp((int)Math.Ceiling(0.05 * n) - 1, 0, n - 1);
            int index_P95 = Math.Clamp((int)Math.Ceiling(0.95 * n) - 1, 0, n - 1);

            return (n, mean, LodComparison_Median(sorted), deviation, sorted[0], sorted[index_P05], sorted[index_P95], sorted[^1], mean, mean - halfWidth, mean + halfWidth);
        }

        /// <summary>
        /// Returns the median of an ascending-sorted list (the mean of the two middle values for even counts).
        /// </summary>
        /// <param name="values_Sorted">The sorted values.</param>
        /// <returns>The median.</returns>
        private static double LodComparison_Median(List<double> values_Sorted)
        {
            int n = values_Sorted.Count;
            if (n == 0)
            {
                return 0;
            }

            return n % 2 == 1 ? values_Sorted[n / 2] : (values_Sorted[(n / 2) - 1] + values_Sorted[n / 2]) / 2.0;
        }

        /// <summary>
        /// Renders a number under the invariant culture, at full round-trip precision (row files).
        /// </summary>
        /// <param name="value">The value.</param>
        /// <returns>The invariant text.</returns>
        private static string LodComparison_Invariant(double value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Renders a number under the invariant culture at three decimals, for the report tables.
        /// </summary>
        /// <param name="value">The value.</param>
        /// <returns>The invariant text.</returns>
        private static string LodComparison_Text(double value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }
}

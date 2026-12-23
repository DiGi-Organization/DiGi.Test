using DiGi.Node.Classes;
using DiGi.Node.DevelopmentServer.Classes;
using DiGi.Node.Enums;
using DiGi.PostgreSQL.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.Node.DevelopmentServer
{
    /// <summary>
    /// The development server for the checks of DiGi Node by hand, and the commands an account and its web page would give it.
    /// </summary>
    public static class Program
    {
        private const string Usage = """
            serve [--address <private IPv4 address>] [--port <port>] [--trial-key "trial-<name>|<public key>"]
                  Runs the server until Ctrl+C. The port and the key are kept for the next start.
            approve <code>         Approves the pairing a trial shows.
            run [<seconds>] [--machine <machine id> | any]
                  Queues a job that waits, 60 seconds by default, and saves a checkpoint every second. Without --machine it
                  goes to the only machine. With "any" another machine can take it over, but a machine takes such a job
                  only 24 hours after it was paired.
            status                 Lists the machines and the last jobs.
            cancel <job id>        Cancels a job.
            remove <machine id>    Removes a machine from the account.

            Every command takes --configuration <path> and --directory <path> for another database file and state folder.
            """;

        /// <summary>
        /// Runs one command.
        /// </summary>
        /// <param name="args">The command and its options.</param>
        /// <returns>0 when it succeeded, 1 when it failed, 2 when it was not understood.</returns>
        public static async Task<int> Main(string[] args)
        {
            List<string> values = [];
            Dictionary<string, string> options = [];
            for (int i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal))
                {
                    values.Add(args[i]);
                }
                else if (++i < args.Length)
                {
                    options[args[i - 1][2..]] = args[i];
                }
            }

            string directory_UserFiles = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "user files"));
            string directory = Path.GetFullPath(options.GetValueOrDefault("directory") ?? Path.Combine(directory_UserFiles, Constants.FileName.Directory));
            string path_Configuration = options.GetValueOrDefault("configuration") ?? Path.Combine(directory_UserFiles, Constants.FileName.Configuration);
            string? value = values.ElementAtOrDefault(1);

            try
            {
                DevelopmentServerState developmentServerState = Create.DevelopmentServerState(directory);
                switch (values.FirstOrDefault())
                {
                    case "serve":
                        developmentServerState.Port = options.TryGetValue("port", out string? port) ? int.Parse(port, CultureInfo.InvariantCulture) : developmentServerState.Port;
                        developmentServerState.TrialKey = options.GetValueOrDefault("trial-key") ?? developmentServerState.TrialKey;
                        return await ServeAsync(developmentServerState, directory, path_Configuration, options.GetValueOrDefault("address"));

                    case "approve" when value is not null:
                        NodeIdResult nodeIdResult = new(await Query.SendAsync(developmentServerState, HttpMethod.Post, "node/user/pairings/approve", Core.Convert.ToSystem_String(new NodePairingApproveRequest(value, null, null))));
                        Console.WriteLine($"Paired as {nodeIdResult.NodeId:D}.");
                        return 0;

                    case "run":
                        return await RunAsync(developmentServerState, value is null ? 60 : int.Parse(value, CultureInfo.InvariantCulture), options.GetValueOrDefault("machine"));

                    case "status":
                        return await StatusAsync(developmentServerState);

                    case "cancel" when Guid.TryParse(value, out Guid jobId):
                        await Query.SendAsync(developmentServerState, HttpMethod.Post, $"node/user/jobs/{jobId:D}/cancel", "{}");
                        Console.WriteLine("The job is being cancelled.");
                        return 0;

                    case "remove" when Guid.TryParse(value, out Guid nodeId):
                        await Query.SendAsync(developmentServerState, HttpMethod.Delete, $"node/user/nodes?id={nodeId:D}");
                        Console.WriteLine("The machine is removed.");
                        return 0;

                    default:
                        Console.Error.WriteLine(Usage);
                        return 2;
                }
            }
            catch (Exception exception) when (exception is ArgumentException or FormatException or IOException or HttpRequestException or InvalidOperationException or Npgsql.NpgsqlException)
            {
                Console.Error.WriteLine(exception.Message);
                return 1;
            }
        }

        private static async Task<int> ServeAsync(DevelopmentServerState developmentServerState, string directory, string path_Configuration, string? address)
        {
            if (!File.Exists(path_Configuration) || DiGi.PostgreSQL.Create.PostgreSQLConfigurationFile(path_Configuration) is not PostgreSQLConfigurationFile postgreSQLConfigurationFile || DiGi.PostgreSQL.Create.ConnectionData(postgreSQLConfigurationFile) is not ConnectionData connectionData)
            {
                Console.Error.WriteLine($"There is no usable {path_Configuration}.");
                return 1;
            }

            await using WebApplication webApplication = await Create.WebApplicationAsync(developmentServerState, connectionData, directory, address);
            developmentServerState.Save(directory);
            await webApplication.StartAsync();
            Console.WriteLine($"Listening on {string.Join(" and ", webApplication.Urls)}. Ctrl+C ends the server.");
            await webApplication.WaitForShutdownAsync();
            return 0;
        }

        private static async Task<int> RunAsync(DevelopmentServerState developmentServerState, int seconds, string? machine)
        {
            Guid? nodeId = null;
            if (machine is null)
            {
                NodeOverviewsResult nodeOverviewsResult = new(await Query.SendAsync(developmentServerState, HttpMethod.Get, "node/user/nodes"));
                if (nodeOverviewsResult.NodeOverviews is not [NodeOverview nodeOverview])
                {
                    Console.Error.WriteLine("There is not exactly one machine. Name one with --machine; status lists them.");
                    return 1;
                }

                nodeId = nodeOverview.Node?.Id;
            }
            else if (machine != "any")
            {
                nodeId = Guid.Parse(machine);
            }

            NodePackagesResult nodePackagesResult = new(await Query.SendAsync(developmentServerState, HttpMethod.Get, "node/user/packages"));
            NodePackage? nodePackage = nodePackagesResult.NodePackages?.Where(x => x.Manifest?.Name == Constants.Default.PackageName && x.DisabledAt is null).MaxBy(x => x.CreatedAt);
            if (nodePackage is null)
            {
                Console.Error.WriteLine($"There is no {Constants.Default.PackageName}. Upload it with UploadNodePackage.ps1.");
                return 1;
            }

            JsonObject jsonObject = new() { ["values"] = new JsonArray(1, 2), ["steps"] = seconds, ["stepMilliseconds"] = 1000 };
            NodeJobCreateRequest nodeJobCreateRequest = new(nodePackage.Id, nodeId is null ? NodeJobTarget.OwnNodes : NodeJobTarget.Node, nodeId, jsonObject.ToJsonString(), Guid.NewGuid());
            NodeJob nodeJob = new(await Query.SendAsync(developmentServerState, HttpMethod.Post, "node/user/jobs", Core.Convert.ToSystem_String(nodeJobCreateRequest)));
            Console.WriteLine($"Queued {nodeJob.Id:D}.");
            return 0;
        }

        private static async Task<int> StatusAsync(DevelopmentServerState developmentServerState)
        {
            NodeOverviewsResult nodeOverviewsResult = new(await Query.SendAsync(developmentServerState, HttpMethod.Get, "node/user/nodes"));
            foreach (NodeOverview nodeOverview in nodeOverviewsResult.NodeOverviews ?? [])
            {
                Console.WriteLine($"machine {nodeOverview.Node?.Id:D}  {nodeOverview.Node?.MachineName}  {nodeOverview.Status}");
            }

            NodeJobsResult nodeJobsResult = new(await Query.SendAsync(developmentServerState, HttpMethod.Get, "node/user/jobs?take=10"));
            foreach (NodeJob nodeJob in nodeJobsResult.NodeJobs ?? [])
            {
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"job {nodeJob.Id:D}  {nodeJob.Status} {(nodeJob.Reason == NodeJobReason.Undefined ? null : nodeJob.Reason)}  {nodeJob.ProgressCurrent}/{nodeJob.ProgressTotal}  attempts {nodeJob.Attempts}  on {nodeJob.ClaimedNodeId}  {nodeJob.CreatedAt?.ToLocalTime():HH:mm:ss}-{nodeJob.FinishedAt?.ToLocalTime():HH:mm:ss}  {nodeJob.ResultJson}{nodeJob.ErrorMessage}"));
            }

            return 0;
        }
    }
}

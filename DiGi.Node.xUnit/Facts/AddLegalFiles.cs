using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Proves that <c>AddLegalFiles.ps1</c>, which both pack scripts call, refuses a missing agreement or notice, a draft, open text in square brackets, a file that is not committed, an agreement without a version and a library the notices do not name with its version, takes final ones, and lets a trial pass (DiGi.Node#52).
        /// </summary>
        [MediumFact]
        public async Task AddLegalFiles_RefusesWhatIsNotFinal()
        {
            const string eula = "# Agreement\n\nVersion 1.0, 1 January 2027\n\nSee [the notices](NOTICE.md).\n";
            const string notice = "# Notices\n\n| Component | Version |\n|---|---|\n| Runtime (`Sample.Runtime`) | 10.0 |\n| Sample | 4.2.0 |\n\n`DiGi.Sample` is ours.\n\n```\nCopyright [yyyy] [name of copyright owner]\n```\n";
            const string dependencies = "DiGi.Program/1.0.0:project runtimepack.Sample.Runtime/10.0.16:runtimepack Sample/4.2.0:package DiGi.Sample/0.8.8.0:reference";

            string directory = Path.Combine(Path.GetTempPath(), $"digi-legal-{Guid.NewGuid():N}");
            try
            {
                // Each case has a repository of its own, so they run at the same time.
                await Task.WhenAll(
                    AssertAsync("final", eula, notice, true, false, 0),
                    AssertAsync("noagreement", null, notice, true, false, 2),
                    AssertAsync("nonotice", eula, null, true, false, 2),
                    AssertAsync("draft", "> DRAFT of today\n" + eula, notice, true, false, 2),
                    AssertAsync("brackets", eula + "The law of [Poland] applies.\n", notice, true, false, 2),
                    AssertAsync("noticebrackets", eula, notice + "Version [open]\n", true, false, 2),
                    AssertAsync("uncommitted", eula, notice, false, false, 2),
                    AssertAsync("trial", "> DRAFT of today\n" + eula, null, false, true, 0),
                    AssertAsync("noversion", "# Agreement\n", notice, true, false, 2),
                    AssertAsync("named", eula, notice, true, false, 0, dependencies),
                    AssertAsync("otherversion", eula, notice, true, false, 2, dependencies.Replace("4.2.0", "4.3.0", StringComparison.Ordinal), "Sample 4.3.0"),
                    AssertAsync("unnamed", eula, notice, true, false, 2, dependencies + " Sample.Sinks.File/7.0.0:package", "Sample.Sinks.File 7.0.0"),
                    AssertAsync("unnamedours", eula, notice, true, false, 2, dependencies + " DiGi.Sample.More/0.8.8.0:reference", "DiGi.Sample.More"));
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    // Git marks its objects as read-only.
                    foreach (string path in Directory.GetFiles(directory, "*", SearchOption.AllDirectories))
                    {
                        File.SetAttributes(path, FileAttributes.Normal);
                    }

                    Directory.Delete(directory, true);
                }
            }

            async Task AssertAsync(string name, string? text_Eula, string? text_Notice, bool isCommitted, bool isTrial, int exitCode, string? text_Dependencies = null, string? message = null)
            {
                string directory_Repository = Path.Combine(directory, name);
                string directory_Destination = Path.Combine(directory, $"{name}-out");
                Directory.CreateDirectory(directory_Repository);
                string path_Eula = Path.Combine(directory_Repository, "EULA.md");
                string path_Notice = Path.Combine(directory_Repository, "NOTICE.md");
                if (text_Eula is not null)
                {
                    await File.WriteAllTextAsync(path_Eula, text_Eula);
                }

                if (text_Notice is not null)
                {
                    await File.WriteAllTextAsync(path_Notice, text_Notice);
                }

                if (text_Dependencies is not null)
                {
                    Directory.CreateDirectory(directory_Destination);
                    JsonObject jsonObject = new();
                    foreach (string[] parts in text_Dependencies.Split(' ').Select(x => x.Split(':')))
                    {
                        jsonObject[parts[0]] = new JsonObject() { ["type"] = parts[1] };
                    }

                    await File.WriteAllTextAsync(Path.Combine(directory_Destination, "DiGi.Program.deps.json"), new JsonObject() { ["libraries"] = jsonObject }.ToJsonString());
                }

                if (isCommitted)
                {
                    Assert.Equal(0, (await RunAsync("git", "-C", directory_Repository, "init", "-q")).ExitCode);
                    Assert.Equal(0, (await RunAsync("git", "-C", directory_Repository, "add", ".")).ExitCode);
                    Assert.Equal(0, (await RunAsync("git", "-C", directory_Repository, "-c", "user.name=xunit", "-c", "user.email=xunit@example.com", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "xunit")).ExitCode);
                }

                string[] arguments = ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", AddLegalFilesScript(), "-Repository", directory_Repository, "-EulaPath", path_Eula, "-Destination", directory_Destination];
                (int exitCode_Script, string output) = await RunAsync("powershell", isTrial ? [.. arguments, "-Trial"] : arguments);
                Assert.True(exitCode == exitCode_Script, $"{name}: exit code {exitCode_Script}{Environment.NewLine}{output}");
                Assert.Contains(message ?? string.Empty, output, StringComparison.Ordinal);
                Assert.Equal(exitCode == 0 && text_Eula is not null, File.Exists(Path.Combine(directory_Destination, "EULA.md")));
                Assert.Equal(exitCode == 0 && text_Notice is not null, File.Exists(Path.Combine(directory_Destination, "NOTICE.md")));
            }

            static async Task<(int ExitCode, string Output)> RunAsync(string fileName, params string[] arguments)
            {
                ProcessStartInfo processStartInfo = new(fileName, arguments) { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
                using Process? process = Process.Start(processStartInfo);
                Assert.NotNull(process);
                Task<string> task_Output = process.StandardOutput.ReadToEndAsync();
                Task<string> task_Error = process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();
                return (process.ExitCode, await task_Output + await task_Error);
            }
        }

        /// <summary>
        /// Proves that both pack scripts call the check before they build and again to copy the files, so neither a release nor a package can leave without them.
        /// </summary>
        /// <param name="fileName">The file name of the pack script.</param>
        [Theory]
        [InlineData("PackNode.ps1")]
        [InlineData("PublishNodePackage.ps1")]
        public void AddLegalFiles_IsCalledByPackScripts(string fileName)
        {
            string text = File.ReadAllText(Path.Combine(Path.GetDirectoryName(AddLegalFilesScript())!, fileName));
            int index_Check = text.IndexOf("AddLegalFiles.ps1\"", StringComparison.Ordinal);
            int index_Copy = text.LastIndexOf("AddLegalFiles.ps1\"", StringComparison.Ordinal);
            int index_Build = text.IndexOf(fileName == "PackNode.ps1" ? "PublishNode.ps1\"" : "& dotnet publish", StringComparison.Ordinal);
            Assert.True(index_Check > 0 && index_Check < index_Build && index_Build < index_Copy, $"{fileName}: {index_Check}, {index_Build}, {index_Copy}");
            Assert.Contains("-Destination", text[index_Copy..text.IndexOf('\n', index_Copy)], StringComparison.Ordinal);
        }

        private static string AddLegalFilesScript()
        {
            string? directory_Files = Core.xUnit.Query.FilesDirectory(Assembly.GetExecutingAssembly());
            Assert.False(string.IsNullOrWhiteSpace(directory_Files));
            string path = Path.GetFullPath(Path.Combine(directory_Files, "..", "..", "DiGi.Node", "Scripts", "AddLegalFiles.ps1"));
            Assert.True(File.Exists(path), path);
            return path;
        }
    }
}

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        // Never regenerate this from the code: a difference means that packages already signed no longer verify.
        private const string GoldenManifest = """{"Capabilities":["gis.read"],"EntryPoint":{"Assembly":"a.dll","Type":"A.Step","_type":"DiGi.Node.Classes.PackageEntryPoint,DiGi.Node"},"Execution":{"Checkpoints":false,"Deterministic":true,"Idempotent":true,"MaxAttempts":5,"_type":"DiGi.Node.Classes.PackageExecution,DiGi.Node"},"Files":[{"Path":"lib/a.dll","Sha256":"e020bdf568793dee747a220086c5e53c8b3af5abd959383a31297f303577efe6","Size":8,"_type":"DiGi.Node.Classes.PackageFile,DiGi.Node"}],"Frameworks":["Microsoft.NETCore.App"],"Kind":1,"Limits":{"MemoryMiB":4096,"OutputMiB":16,"WallClockMinutes":720,"_type":"DiGi.Node.Classes.PackageLimits,DiGi.Node"},"Name":"digi.test","ParametersJson":"{\"title\":\"Zażółć\\n<&+>\"}\u000a","Requirements":{"Minimum":{"FreeDiskGiB":2,"LogicalProcessors":2,"MemoryMiB":4096,"_type":"DiGi.Node.Classes.MachineRequirement,DiGi.Node"},"_type":"DiGi.Node.Classes.PackageRequirements,DiGi.Node"},"Resources":{"MinThreads":2,"PreferredThreads":0,"Processes":1,"_type":"DiGi.Node.Classes.PackageResources,DiGi.Node"},"RuntimeApi":1,"Sandbox":2,"TargetFramework":"net10.0","Trust":1,"Version":"1.0.0","_type":"DiGi.Node.Classes.PackageManifest,DiGi.Node"}""";
    }
}
